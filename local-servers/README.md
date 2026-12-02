<!-- layer: doc | responsibility: drop Content.Server builds here for local play -->
# local-servers

Портативные сборки `Content.Server` / `Robust.Server`. Лаунчер читает `local-servers\<имя>\` рядом с exe (иначе `%LOCALAPPDATA%\WizardLauncher\servers`).

## Обязательно в релизе

`tools/publish/publish.ps1` **не соберёт zip**, пока нет обоих билдов:

| Папка | Что |
|-------|-----|
| **`gub-corvax-ru`** | Corvax Gub — локальный RU тест-сервер (melee / мультиакк) |
| **`wizards-vanilla`** | Ванильный Space Wizards (upstream EN); fallback-источник: `wizard-en` |

Откуда берётся (первый живой каталог с exe):

1. `local-servers/<id>/` в репо  
2. `artifacts/local-servers/<id>/`  
3. `artifacts/oss-1.2-beta/local-servers/<id>/` (для ванили также `wizard-en`)  
4. Env: `WIZARD_GUB_SERVER_DIR` / `WIZARD_VANILLA_SERVER_DIR`  

Внутри папки нужен `Content.Server.exe` или `Robust.Server.exe` (либо mini-repo: `bin/Content.Server/…`).

Dev-сборки из `bin/Content.Server` **обязаны** иметь рядом:

```
local-servers/<id>/
  bin/Content.Server/   # exe + dll
  bin/Content.Client/   # Robust.Client для join (local-dev)
  RobustToolbox/Resources/
  Resources/            # контент форка
  client.zip            # опционально, но без него join на :8000 не скачает клиент
```

`publish.ps1` сам нормализует плоский `bin` в этот layout. **GitHub zip по умолчанию slim (~300 MB):**

| Что | В Latest zip | Как получить full |
|-----|--------------|-------------------|
| `bin/Content.Server` + `RobustToolbox/Resources` | да | — |
| Content `Resources/` (сотни MB–GB) | нет → `Resources.MISSING.md` | скопируй из форка или `WIZARD_INCLUDE_LARGE_RESOURCES=1` |
| `client.zip` (>50 MB) | нет → `JOIN-NEEDS-CLIENT.md` | положи `client.zip` в пак или `WIZARD_INCLUDE_LARGE_CLIENT_ZIP=1` |

Источники Resources при нормализации: `WizardLauncher-reference\Goob-Station` / `space-station-14` (или `WIZARD_GUB_CONTENT_ROOT` / `WIZARD_VANILLA_CONTENT_ROOT`).

**gub-corvax-ru join:** без `client.zip` сервер может подняться (если есть Resources), но клиент из лаунчера не скачает контент — это ожидаемо для slim Latest, не баг молчаливого skip.

## Свои сборки

Положи другую portable-папку рядом (`local-servers\<имя>\`) — она тоже появится в Настройки → Сборка.
