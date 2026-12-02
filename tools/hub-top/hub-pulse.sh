#!/usr/bin/env bash
# layer: deploy | responsibility: hub heartbeat + round clock for every server
set -uo pipefail

[ -f /etc/hub-top.env ] && . /etc/hub-top.env
: "${HUB_IP:?HUB_IP is not set in /etc/hub-top.env}"

LOG=/var/log/hub-pulse.log
NOW="$(date -u +%Y-%m-%dT%H:%M:%S.%7NZ)"
START="$(date -u -d '45 minutes ago' +%Y-%m-%dT%H:%M:%S.0000000Z)"
fail=0

while read -r port lang region; do
  [ -n "${port:-}" ] || continue
  dir="/srv/hub-top/servers/$port"
  [ -f "$dir/status.template.json" ] || continue

  tmp="$(mktemp)"
  sed "s/__ROUND_START__/${START}/" "$dir/status.template.json" > "$tmp"
  chmod 0644 "$tmp"
  mv "$tmp" "$dir/status.json"

  if curl -fsS --max-time 10 \
    -X POST "https://hub.spacestation14.com/api/servers/advertise" \
    -H "Content-Type: application/json" \
    --data "{\"address\":\"ss14://${HUB_IP}:${port}/\"}" \
    -o /dev/null; then
    echo "$NOW $port advertise ok" >> "$LOG"
  else
    rc=$?
    echo "$NOW $port advertise FAILED rc=$rc" >> "$LOG"
    fail=1
  fi
done < /etc/hub-top.servers

exit "$fail"
