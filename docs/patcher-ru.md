<!-- layer: doc | responsibility: Russian technical docs for the Patcher -->
# Патчер — техническая документация (русский)

Контекст: лаунчер **1.3.5**. Рядом: [patcher-en.md](patcher-en.md) · [launcher-ru.md](launcher-ru.md) · [plugin-api.md](plugin-api.md) · [howto-patcher-hwid-vpn.md](howto-patcher-hwid-vpn.md)

> Старый черновик про отдельный проект `Wizard.Patcher` и Harmony: [spec-patcher.md](spec-patcher.md) — **устарел**. Сейчас — **MonoMod.RuntimeDetour** в `Wizard.Launcher.Core` (`HwidPatch`, `LoaderHost`, `CheatLoader`). Robust убивает процесс при загрузке сборки с именем `0Harmony`.

---

## 1. Что такое Патчер

**Патчер** — функция лаунчера, которая **внутри процесса клиента** и **до** `Main`:

1. Ставит хуки **подмены HWID** профиля
2. Грузит **закреплённые (pin) DLL читов** и/или **плагины** (`IWizardPlugin` или разрешённый foreign entry)
3. Отдаёт статус в UI и `patcher.log`

Отдельного EXE патчера нет. Управление: вкладка «Патчер» в веб-UI + HTTP `/v1/patcher/*`. Работа — в дочернем процессе `--loader`.

---

## 2. Что патчится / что грузится

### 2.1 HWID

| Цель (Robust) | Методы | Результат |
|---------------|--------|-----------|
| `BasicHWId` | `GetLegacy`, `GetModern` | legacy → игра; modern → auth (`0x00` + 32 байта) |
| `DummyHWId` (и родственные) | те же | тот же spoof |

- Источник: env `WIZARD_HWID` (64 hex из профиля)
- Реализация: `HwidPatch` + **MonoMod.RuntimeDetour**
- Неполный набор хуков → **fail-closed**
- Выключение стадии: `WIZARD_PATCH=0`

### 2.2 Читы (каталог DLL)

| Что | Где |
|-----|-----|
| DLL + sidecar | `%LOCALAPPDATA%\WizardLauncher\cheats\*.dll` и `*.dll.cheat.json` |
| Пины / master | `%LOCALAPPDATA%\WizardLauncher\patcher.json` |

Цепочка: список в UI → pin SHA-256 → при запуске `CheatLoader` сравнивает хеш. **Pin — только подсказка**: файл без пина и файл с изменившимся хешем загружаются так же, как закреплённый; отличие пишется в `patcher.log` и чип состояния в UI.

First-party: **Wizard.Cheats.Melee** (Melee + ESP + Aim + Slip) — `tools/cheats/build-melee.ps1`, затем при желании **перепин** во вкладке Патчер.

### 2.2.1 Пакеты (папки)

Папка в `cheats\` становится читом только после явного `cheat.json` (кнопка «Добавить папку как чит» во вкладке Патчер). Автообнаружение папок без манифеста запрещено: иначе executable бы чужой код без согласия.

`cheat.json`: `id`, `name`, `entry` (главный DLL), `kind` (`managed` / `gameclient` / `harmony`), `trusted`, `minEngine`.

- Поддерживаются три стандарта: `IWizardPlugin`, Harmony/`ModuleInitializer`, `GameClient`/`InitMod`.
- Для `GameClient` используется `Assembly.LoadFrom(entry)`: он сам ищет зависимости рядом с главным DLL. Дополнительный резолвер ищет `lib\` и нативные DLL в `runtimes\win-x64\native\`.
- Модуль считается загруженным только после успешного `InitMod`. Пока он в очереди, маркер показывает «в очереди, не загружен».
- **Гейт стороннего кода:** пакет без `trusted: true` и без имени `Wizard.*` / `wizard-*` загружается только при включённом флаге профиля `AllowThirdParty` (`WIZARD_ALLOW_THIRD_PARTY=1`). Это исполняет чужой код — используйте только в изолированной VM с одноразовым аккаунтом.

### 2.3 Плагины

| Что | Где |
|-----|-----|
| Дерево | `%LOCALAPPDATA%\WizardLauncher\plugins\<id>\` + `plugin.json` |
| Включение | поле профиля `plugins` |

Контракт: [plugin-api.md](plugin-api.md).

---

## 3. Как работает (последовательность)

```
LaunchPlan (env: WIZARD_HWID, WIZARD_PATCH, …)
    → старт клиента с --loader
        → загрузка Robust.Client
        → HwidPatch.Apply (…)          # если WIZARD_PATCH=1
        → CheatLoader / plugins
        → маркер статуса патча
        → вызов Main игры
```

### Ключевые типы

| Тип | Файл | Роль |
|-----|------|------|
| `LoaderHost` | `LoaderHost.cs` | вход loader; стадии патча |
| `HwidPatch` | `HwidPatch.cs` | детуры HWID |
| `CheatLoader` | `CheatLoader.cs` | загрузка читов |
| `CheatCatalog` | `CheatCatalog.cs` | сканирование + пины |
| `PluginLoader` | `PluginLoader.cs` | манифесты плагинов |
| `LaunchPlan` | `LaunchPlan.cs` | env |
| маршруты API | `LauncherServer.cs` | `/v1/patcher/*` |
| UI | `wwwroot/app.js` | вкладка Патчер |

Лог: `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log`.

---

## 4. HTTP API (поверхность Патчера)

Авторизация: `X-Wizard-Token`.

| Метод | Путь | Назначение |
|-------|------|------------|
| GET | `/v1/patcher/dlls` | список читов, selection, enabled, master |
| pin / select / master | соответствующие handlers | пины и главный выключатель |
| open-folder | | открыть папку `cheats` |

Точные тела запросов — в `LauncherServer` и UI `app.js`.

---

## 5. Сборка и запуск

### 5.1 Лаунчер

```powershell
dotnet build Wizard.Launcher.slnx -c Release
dotnet run --project src/Wizard.Launcher.App -c Release
```

Вкладка **Патчер** → master ON → pin нужного чита → запуск сессии.

Проверка API:

```powershell
dotnet run --project src/Wizard.Launcher.App -c Release -- --api-only
# GET /v1/patcher/dlls с токеном из stdout
```

### 5.2 Сборка Melee (с AIM)

Нужен каталог сборки **Content.Client** (Goob/SS14) для ссылок компиляции:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/cheats/build-melee.ps1
```

Опционально:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/cheats/build-melee.ps1 `
  -ClientBin "<путь>\bin\Content.Client" `
  -Configuration Release
```

Копируется в `%LOCALAPPDATA%\WizardLauncher\cheats\`. После сборки — **перепин** (хеш изменился).

### 5.3 Свой плагин / чит

1. `net10.0` classlib + `Wizard.PluginApi`
2. `IWizardPlugin` или foreign entry
3. Положить в `plugins\` или `cheats\`
4. Pin (читы) или `plugins` у профиля
5. В `Load` не ждать IoC — отложить хук на первый кадр

Сэмплы: `samples/HelloPlugin`, `WizardLabel`, `ForeignInitCheat`.

### 5.4 Тесты

```powershell
dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~Patcher|FullyQualifiedName~CheatLoader|FullyQualifiedName~CheatPipe|FullyQualifiedName~Plugin"
```

---

## 6. Рекомендации

- Для чистого UI держите **одну** боевую DLL в `cheats\` (остальное — вне папки).
- После каждой пересборки — **перепин**.
- Не класть `0Harmony.dll` рядом с клиентом.
- Не логировать HWID, токены API, пароли прокси.

---

## 7. Диагностика

| Симптом | Вероятная причина |
|---------|-------------------|
| 0 DLL в Патчере | пустая папка `cheats\` |
| `не закреплён` в UI | нет pin — файл всё равно грузится |
| «изменён» в UI | хеш отличается от эталона — файл всё равно грузится |
| «сторонний пакет пропущен» в `patcher.log` | включите `Разрешить сторонние DLL` только в VM |
| окно падает на HWID | неполные хуки / другой движок |
| патч «выкл» | `WIZARD_PATCH=0` / master off |
