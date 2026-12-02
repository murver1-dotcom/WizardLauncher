<!-- layer: doc | responsibility: deploy notes for the hub-top multi-server facade -->
# hub-top

> Пошаговый гайд «для человека и его нейронки»: `docs/hub-top-howto.md`.

Набор HTTP-фасадов, которые выдают себя за SS14-серверы и рекламируются в `hub.spacestation14.com`.
Игры здесь нет: зайти нельзя, при коннекте будет ошибка соединения. Подробно — `docs/vault/hub-top-server.md`.

## Почему работает

Хаб при `POST /api/servers/advertise` сам дёргает `GET /status` и `GET /info?can_skip_build=1` и сохраняет тела
как есть. Проверяются непустой `name` и валидность JSON в `/info`. Дополнительно JSONPath-правило режет
`players > 600` и `soft_max_players > 1000`.

Поэтому тело `/status` несёт **два** ключа на поле:

```json
"players": 600,            // видит правило хаба (jsonb, регистрозависимо)
"Players": 1488,           // читает лаунчер (case-insensitive, последнее совпадение)
"soft_max_players": 1000,
"Soft_Max_Players": 1488
```

Лаунчер дополнительно сам перезапрашивает `/status` напрямую, поэтому в списке показывает 1488/1488.

## Серверы

Список — `servers.list`, по строке на сервер: `порт язык регион`. Сейчас 12 портов `1212–1223`
(ru, en, es, de, fr, pl, pt, tr, uk, it, nl, cs). Имя = `[ЯЗЫК] <BASE_NAME>`, теги `lang:<язык>`,
`region:<регион>`, `rp:med`.

Добавить сервер = добавить строку в `servers.list` и переустановить. Каждый сервер — отдельный TCP-порт,
отдельная запись в хабе и один `POST` в минуту.

## Установка

```bash
apt-get update && apt-get install -y nginx curl jq ufw
scp -r tools/hub-top root@<ip>:/root/
ssh root@<ip> 'bash /root/hub-top/install.sh <ip>'
```

`install.sh` генерирует nginx-конфиг (`listen` на каждый порт, `root` по `$server_port`), раскладывает
`/srv/hub-top/servers/<port>/{status.template.json,info.json}`, пишет `/etc/hub-top.servers` и
`/etc/hub-top.env` (`HUB_IP`), ставит таймеры.

## Правки

- Описание и ссылки: `/srv/hub-top/servers/<port>/info.json` (одинаковые), затем
  `systemctl start hub-pulse.service`. Reload nginx не нужен.
- Игроки, имя, теги: `/srv/hub-top/servers/<port>/status.template.json`, подхватывается следующим пульсом.
- Порт/язык: `servers.list` + переустановка.

## Диагностика

| Симптом | Причина |
|---|---|
| `advertise FAILED rc=22` | 401 — сработало правило (`players > 600` / `soft_max > 1000`) или бан адреса; 422 — хаб не достал `/status` |
| `advertise FAILED rc=28` | таймаут до хаба |
| `403` на `/status` | у `status.json` нет `0644` |
| запись пропала из хаба | пульс не отрабатывал >3 минут |
| nginx слушает не все порты | `systemctl restart nginx`, затем `ss -ltn` |

Лог: `tail -f /var/log/hub-pulse.log`, `journalctl -u hub-pulse -n 50`.
Проверка всех портов: `/usr/local/bin/healthcheck.sh`.

## Откат

```bash
systemctl disable --now hub-pulse.timer hub-health.timer
rm -f /etc/nginx/sites-enabled/hub-top && nginx -t && systemctl reload nginx
```
