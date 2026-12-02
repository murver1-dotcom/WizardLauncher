<!-- layer: doc | responsibility: host documentation -->
# Wizard.RadarHost вЂ” scanner + radar

Windows ops tool for Space Station 14: poll a configured game server (`/status` + `/info`), launch a real client with cheats as a ghost radar, merge the data, and post a Discord digest.

**v1 test target:** MiniStation вЂ” `ss14://ss14.ministation.ru:1214`

This is **not** the player Wizard Launcher UI. It is a separate exe that reuses launcher Core (auth, profiles, VPN/proxy, sessions).

## What it does

| Piece | Behavior |
|-------|----------|
| Scanner | Polls enabled servers in `config/radarhost.json` every N seconds |
| Accounts | Login form (wizard auth). One account per server in v1 |
| Egress | Direct IP, SOCKS5, or VPN share link (vless/vmess/вЂ¦) |
| Radar | Starts SS14 client + **`Wizard.Cheats.Radar`** DLL в†’ `ghost` в†’ POSTs entities to local API |
| Discord | Optional webhook: server status + entity list |

Local API (default `http://127.0.0.1:8792`): `/health`, `/servers`, `/radar`, `POST /radar/ingest` (Bearer token).

Radar ingest is a **separate cheat DLL** (`wizard-radar`). It is **not** bundled into Melee.

## Requirements

- Windows 10/11 (PC or Windows VPS)
- `Wizard.Cheats.Radar.dll` (+ `.cheat.json`) in `%LOCALAPPDATA%\WizardLauncher\cheats\` (auto-copied from the Release zip `cheats\` folder on start)
- .NET 10 **or** use the self-contained Release zip (no SDK install)

## Quick start (Release zip)

1. Download the latest **Release** asset `Wizard.RadarHost-win-x64.zip`
2. Unzip to any folder
3. Edit `config\radarhost.json` вЂ” set `discord_webhook_url` if you want Discord
4. Run `Wizard.RadarHost.exe`
5. **Add+Login** account в†’ set egress в†’ select profile в†’ **Start radar**

Headless:

```bat
Wizard.RadarHost.exe --headless --profile {profile-guid}
```

## Dev run

```bat
dotnet run --project src/Wizard.RadarHost
```

Data/logs: `%LOCALAPPDATA%\WizardRadarHost\`

## Config

See [`config/radarhost.json`](config/radarhost.json). MiniStation is pre-filled; add more `servers[]` later.

## Privacy / ops notes

- Radar needs a real game client on Windows (not Linux-only VPS).
- Bind stays on loopback by default; put a reverse proxy + TLS if you expose the API.
- Do not commit real Discord webhooks or bot tokens.
