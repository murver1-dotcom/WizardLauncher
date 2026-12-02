<!-- layer: doc | responsibility: host documentation -->
# Wizard.ScannerHost

Full server-side SS14 scanner for WizardLauncher: account login/import, proxy egress, one selectable scan DLL, unified text log.

Log lines in one file (`scan.txt`):

- `[http]` / `[status]` / `[info]` вЂ” host poll of game `/status` + `/info`
- `[ecs]` / `[entity]` вЂ” in-game ECS/PVS from `Wizard.Cheats.Scan` (entity id, name, ckey, job, antag, mobState, SSD, coordinates, вЂ¦)
- `[host]` вЂ” start/stop notes

Deploy: unpack `dist/ScannerHost-win-x64` on a Windows box, fill `config/proxies.txt` + `config/accounts.txt`, run the exe. On first start the bundled scan DLL is copied into `%LOCALAPPDATA%\WizardLauncher\cheats\`.

## Layout

| Path | Role |
|------|------|
| `Wizard.ScannerHost.exe` | UI or `--headless` |
| `cheats/Wizard.Cheats.Scan.dll` (+ `.cheat.json`) | Bundled scan DLL (auto-installed) |
| `config/scannerhost.json` | Target server(s), intervals, cheat id |
| `config/proxies.txt` | SOCKS/VPN lines (seeded from example) |
| `config/accounts.txt` | `user pass` lines for **Import accounts.txt** |
| `bots/scan-ghost.scenario.json` | Join в†’ wait в†’ ghost |
| `%LOCALAPPDATA%\WizardScannerHost\logs\scan.txt` | Unified log |
| `%LOCALAPPDATA%\WizardLauncher\cheats\` | Runtime cheat catalog |

## Run

1. Edit `config/scannerhost.json` (server address).
2. Put proxies in `config/proxies.txt`; accounts in `config/accounts.txt`.
3. Start `Wizard.ScannerHost.exe` в†’ **Import accounts.txt** or **Add+Login** в†’ pick Scan DLL в†’ **Start scan**.
4. **Open log** (or open the path shown in the UI).

Headless HTTP poller: `Wizard.ScannerHost.exe --headless`  
With a session: `Wizard.ScannerHost.exe --headless --profile {guid}`

## Build

```bat
dotnet build src\Wizard.Cheats.Scan\Wizard.Cheats.Scan.csproj -c Release
dotnet publish src\Wizard.ScannerHost\Wizard.ScannerHost.csproj -c Release -r win-x64 --self-contained true -o dist\ScannerHost-win-x64
mkdir dist\ScannerHost-win-x64\cheats
copy /Y src\Wizard.Cheats.Scan\bin\Release\net10.0\Wizard.Cheats.Scan.dll dist\ScannerHost-win-x64\cheats\
copy /Y src\Wizard.Cheats.Scan\Wizard.Cheats.Scan.dll.cheat.json dist\ScannerHost-win-x64\cheats\
```
