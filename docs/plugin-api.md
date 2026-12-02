<!-- layer: doc | responsibility: third-party plugin/cheat authoring contract -->
# Plugin API — спека для сторонних авторов

Актуальный контракт: сборка `Wizard.PluginApi` → [`IWizardPlugin`](../src/Wizard.PluginApi/IWizardPlugin.cs) / `IPluginContext`.  
Устаревший черновик с Harmony/`Initialize`: [`spec-patcher.md`](spec-patcher.md) — не используй.

Два пути доставки в окно клиента:

| Путь | Папка | Включение | Pin |
|------|--------|-----------|-----|
| **Плагин** | `%LOCALAPPDATA%\WizardLauncher\plugins\<id>\` + `plugin.json` | список `plugins` у профиля | нет |
| **Чит** | `%LOCALAPPDATA%\WizardLauncher\cheats\*.dll` (+ sidecar `.cheat.json`) | Патчер → pin SHA-256 → inject | да |

Оба грузятся через `CheatLoader` **после** `Robust.Client`, **до** `Main`. Исключение в `Load` не роняет игру — пишется в `patcher.log`.

## Lifecycle

```
discover → AssemblyLoadContext → точка входа → Load(context) → …игра… → Shutdown()
```

1. Лаунчер читает манифест / каталог читов.
2. DLL грузится в изолированный ALC (контракт `Wizard.PluginApi` и MonoMod — из default context).
3. Точка входа (порядок поиска):
   - тип с `IWizardPlugin` + ctor без параметров → `Load` / позже `Shutdown`;
   - статический `Bootstrap.Attach` / `Load` / `Init`… с `IPluginContext`;
   - `[ModuleInitializer]` (чужие DLL);
   - `GameClient` / `EntryPoint` → очередь `InitMod` после модулей контента.
4. `Shutdown` вызывается при выходе процесса лаунчера/окна (`CheatLoader.ShutdownAll`).

### `plugin.json` (плагины)

```json
{
  "id": "wiz-hello",
  "name": "Hello",
  "version": "1.0.0",
  "description": "sample",
  "entry": "HelloPlugin.dll",
  "entryType": "HelloPlugin.Hello"
}
```

`id` должен совпадать с `IWizardPlugin.Id`.

## `IWizardPlugin`

| Член | Смысл |
|------|--------|
| `Id` | Стабильный id (= `plugin.json` / каталог) |
| `Name` | Имя в UI |
| `Version` | Строка версии (default `0.0.0`) |
| `Load(IPluginContext)` | Один раз на окно; сюда — регистрация хуков (часто отложенно на первый frame) |
| `Shutdown()` | Снять хуки; default no-op |

## `IPluginContext` — что можно / нельзя

**Можно**

- `Log(string)` → `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log`
- `ProfileId`, `ProfileName` — какой аккаунт открыл окно
- `ClientAssembly` — `Robust.Client` для рефлексии / MonoMod
- `AddContentMount(zipPath)` — zip ресурсов плагина **перед** контентом сервера

**Нельзя ожидать**

- IoC / `EntityManager` внутри `Load` — клиент ещё не поднял контейнер. Ставь MonoMod на первый `OverlayManager.FrameUpdate` (см. `samples/WizardLabel`, `Wizard.Cheats.Melee`)
- токены auth, HWID, VPN-конфиги, пароли — в контекст **не** передаются
- свой бандл MonoMod в DLL — в процессе уже один; ALC отдаёт MonoMod* из default context
- второй экземпляр `Wizard.PluginApi` в ALC — cast к `IWizardPlugin` сломается

## Ограничения и fail-open

- Ошибка одного плагина/чита не должна валить окно.
- Читы без pin (после master ON) не инжектятся.
- Не-.NET / битый PE логируются и пропускаются.
- Не пиши секреты в `Log`.

## Checklist автора

1. `net10.0` classlib, `ProjectReference` на `Wizard.PluginApi` (или скопированный контракт той же версии).
2. Реализовать `IWizardPlugin` **или** задокументированный foreign entry (Bootstrap / ModuleInitializer / GameClient).
3. Плагин: папка + `plugin.json`. Чит: DLL в `cheats\` + pin в Патчере.
4. В `Load` только регистрация отложенного хука; работа с миром — после IoC.
5. Прогнать на локалке (`local-servers`) одним гостевым профилем.

## Samples

| Sample | Зачем |
|--------|--------|
| [`samples/HelloPlugin`](../samples/HelloPlugin) | Минимальный `IWizardPlugin` |
| [`samples/WizardLabel`](../samples/WizardLabel) | Overlay + MonoMod после первого frame |
| [`samples/ForeignInitCheat`](../samples/ForeignInitCheat) | Foreign Bootstrap / ModuleInitializer |
| `src/Wizard.Cheats.Melee` | Боевой first-party чит (Melee + ESP + Eyes) |

Сборка Melee: `tools/cheats/build-melee.ps1` → `%LOCALAPPDATA%\WizardLauncher\cheats\`.
