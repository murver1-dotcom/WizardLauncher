#!/usr/bin/env bash
# layer: deploy | responsibility: facade self-check for every server
set -uo pipefail
[ -f /etc/hub-top.env ] && . /etc/hub-top.env
: "${HUB_IP:?}"

list="$(curl -fsS --max-time 10 https://hub.spacestation14.com/api/servers)"
fail=0

while read -r port lang region; do
  [ -n "${port:-}" ] || continue
  # Hub rule sees lowercase keys (players <= 600, soft_max_players <= 1000);
  # the launcher parses case-insensitively and takes the last match (1488).
  if ! curl -fsS --max-time 5 "http://127.0.0.1:${port}/status" \
    | jq -e '.players <= 600 and .soft_max_players <= 1000 and .Players == 1488 and .Soft_Max_Players == 1488 and (.name | length > 0)' >/dev/null; then
    echo "$port status BAD"; fail=1
  fi
  if ! curl -fsS --max-time 5 "http://127.0.0.1:${port}/info?can_skip_build=1" | jq -e '.auth.mode' >/dev/null; then
    echo "$port info BAD"; fail=1
  fi
  if ! echo "$list" | jq -e --arg a "ss14://${HUB_IP}:${port}/" 'any(.address == $a)' >/dev/null; then
    echo "$port not in hub"; fail=1
  fi
done < /etc/hub-top.servers

[ "$fail" -eq 0 ] && echo "$(date -u +%FT%TZ) health ok"
exit "$fail"
