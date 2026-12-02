# 06 — Wizard Nodes: система нод для чита

> Planning artifact. Production-код не меняется до утверждения фазы.
> Формат планов — по образцу `03.2-cheat-client`.
> Снимок репозитория: `release/final-build`, HEAD `d3be9c7`.

**Goal:** игрок открывает новую вкладку «Ноды», собирает граф из палитры (клавиша → логика → действие чита),
сохраняет его на профиль и нажимает «Применить» — запущенный клиент исполняет граф каждый кадр: ESP, глаз,
аим, слип-вок и чат управляются клавишами, тиком и выбранной целью. Пока граф не применён, ни один
существующий чит не меняет поведения.

**Почему это отдельный продукт:** вкладка «Граф» (`docs/spec-graph.md`) — это визуализация хабов, серверов,
профилей и сессий: пассивная картинка, физика, никакого исполнения. «Ноды» — редактор dataflow-графов и
runtime в процессе игры. Общие у них только canvas-приёмы, не модель данных и не смысл.

## Что это не (non-goals)

1. Не переделка вкладки «Граф» и не её API (`/v1/graph` не трогаем).
2. Не редактор внутри игры: UI живёт только в лаунчере, в игре — исполнение.
3. Не скриптовый движок: никакого Roslyn, C#-выражений и eval. Только типизированные ноды.
4. Не циклы и не state machine: граф — DAG; цикл — ошибка валидации.
5. Не авто-применение графа при старте окна (ручное «Применить» в v1; см. Q-1).
6. Не библиотека шаблонов и не общие на все профили графы (позже; Q-3).
7. Не отдельная `Wizard.Cheats.Nodes.dll` в этой фазе (D-01).
8. Не чтение PE-метаданных ради описания нод (D-03).
9. Не новые NuGet-пакеты, не новая версия MonoMod, не изменения HWID/proxy/pentest.
10. Не entity-запросы сверх выбранной цели; свои ноды третьи стороны добавляют сами.

## Требования фазы

| ID | Требование |
|----|------------|
| NODE-01 | Контракты нод в `Wizard.PluginApi`: типизированные порты (bool/int/float/string/entity), `NodeValue`, `NodeDescriptor`, `INodeProvider`, реестр провайдеров. Аддитивно, без правок `IWizardPlugin`. |
| NODE-02 | Engine-free `Wizard.NodeGraph`: модель, JSON-схема с версией, валидация (id, типы портов, обязательные входы, циклы, лимиты), топологическая компиляция, мемоизированная оценка за тик, сериализация и миграция. Без Robust/Content. |
| NODE-03 | Хранилище графов на профиль: `%LOCALAPPDATA%\WizardLauncher\graphs\<profileId>\*.json`, атомарная запись, `.bak`, активный граф, защита путей. |
| NODE-04 | Каталог нод из sidecar `*.nodes.json` рядом с DLL: UI-метаданные без загрузки DLL в процесс лаунчера; проверка схемы, дублей, sha256 и дрейфа провайдера. |
| NODE-05 | API `/v1/nodes*`: каталог, список/чтение/сохранение/удаление, активный граф, validate, apply, status, clear, open-folder; токен как у остальных `/v1`. |
| NODE-06 | Расширение pipe-протокола: `graph.apply`, `graph.get`, `graph.clear`; статус в снимке (graphId, version, errors, nodes, eval ms); обратная совместимость; один pipe на окно. |
| NODE-07 | Runtime в игре внутри `Wizard.Cheats.Melee`: переиспользование hook первого кадра, реестр провайдеров, тик на game thread, изоляция исключений по узлу, лимиты, атомарное применение. |
| NODE-08 | Первый набор нод: триггеры (key held/down, tick, target selected), логика (and/or/not, compare, gate), значения (bool/int/float/string, clamp), cheat-ноды Melee (ESP on/off/details/range, eye layer, aim assist, silent aim, auto slipwalk, melee arm, chat say). |
| NODE-09 | Вкладка «Ноды»: палитра по категориям, canvas с pan/zoom, drag узлов, связи порт→порт, выделение/удаление, инспектор параметров, Save/Apply/Validate, undo/redo, статус runtime. Vanilla JS + canvas, `DESIGN.md`. |
| NODE-10 | Статика: `nodes.js`/`nodes.css` в белом списке `LauncherServer.WriteFileAsync`, в `RequiredWebAssets` и `/v1/health`, защита от traversal. |
| NODE-11 | SDK и документация: как объявить ноду, зарегистрировать провайдера, подписать sidecar, проверить, лимиты, рабочий пример провайдера. |
| NODE-12 | Тесты: engine-free xUnit (модель/валидация/оценка/лимиты/миграция), Launcher.Core (стор/API/sidecar), runtime с фейковым провайдером и фейковым контекстом, ручной live-acceptance. |

> ID `NODE-01…NODE-12` объявлены здесь, а не в `.planning/REQUIREMENTS.md`: ROADMAP этой фазы ещё не содержит, и по условию задачи его не правят. Каждый ID обязан встречаться в `requirements` хотя бы одного плана — проверка ниже.

## Архитектура

### Слои

```
┌───────────────────────────────────────────── лаунчер (Wizard.Launcher.App / wwwroot) ─┐
│ index.html + nodes.js + nodes.css                                                      │
│   палитра ← GET /v1/nodes/catalog        канвас/инспектор/undo                         │
└───────────────────────────────┬────────────────────────────────────────────────────────┘
                                │ HTTP /v1/nodes*  (X-Wizard-Token, localhost)
┌───────────────────────────────▼────────────────────────────────────────────────────────┐
│ Wizard.Launcher.Core                                                                    │
│   LauncherServer.Nodes.cs   NodeGraphStore        NodeSidecarCatalog                     │
│   CheatPipe (клиент)        валидация через Wizard.NodeGraph                            │
└───────────────────────────────┬────────────────────────────────────────────────────────┘
                                │ named pipe  WizardCheat-<profile:N>-<pid>
┌───────────────────────────────▼────────────────────────────────────────────────────────┐
│ процесс игры: Wizard.Cheats.Melee                                                       │
│   NodeHost (тик на первом кадре, регистрация провайдеров)                               │
│   провайдеры: builtin (values/logic) · triggers · cheat sinks                           │
└───────────────────────────────┬────────────────────────────────────────────────────────┘
                                │
┌───────────────────────────────▼────────────────────────────────────────────────────────┐
│ Wizard.NodeGraph — engine-free: GraphDocument / GraphValidator / GraphCompiler /        │
│ GraphRuntime / GraphHost / Builtin providers                                            │
└───────────────────────────────┬────────────────────────────────────────────────────────┘
                                │ типы
┌───────────────────────────────▼────────────────────────────────────────────────────────┐
│ Wizard.PluginApi.Nodes — NodeValue / NodeDescriptor / INodeProvider / реестр            │
└────────────────────────────────────────────────────────────────────────────────────────┘
```

`Wizard.NodeGraph` ссылается **только** на `Wizard.PluginApi`. `Wizard.Cheats.Melee` ссылается на оба
(`Private=false`), а ALC чита не делает свою копию `Wizard.NodeGraph` — как и `Wizard.PluginApi`, она
приходит из Default-контекста (иначе типы провайдеров и оценщика разъедутся).

### Поток «Применить»

1. UI: `POST /v1/nodes/apply` `{profileId, processId?, graphId}`.
2. Core читает сырой JSON из `NodeGraphStore` (сырой — чтобы игра валидировала ровно то, что на диске).
3. Core валидирует документ по sidecar-каталогу (быстрая проверка, без DLL).
4. Core отправляет `graph.apply` по pipe; тело — одна строка JSON ≤ 512 КБ.
5. Игра: `GraphHost.Apply` компилирует граф по **своему** реестру провайдеров.
   Успех → `Interlocked.Exchange` указателя на новый runtime; провал → старый граф остаётся.
6. Ответ — статус: `graphId`, `version`, `active`, `nodes`, `evalMs`, `errors[]`, `providers[]`.
7. Core сравнивает `providers[]` со sidecar → `drift[]` в ответе UI («sidecar устарел»).

### Поток «Тик»

1. `Melee.OnFrame` → `MeleeHost.OnFrame` → после проверки `IsFirstTimePredicted` вызывается `NodeHost.Tick(dt)`.
2. Runtime берёт текущий `CompiledGraph`, очищает мемоизацию, идёт по sink-узлам в топологическом порядке.
3. Вход каждого sink тянет свой источник рекурсивно; результат узла кэшируется на тик — узел считается один раз.
4. Исключение узла ловится: узел отдаёт значение по умолчанию, ошибка попадает в статус один раз.
5. После тика runtime публикует иммутабельный `GraphStatus`; pipe-поток читает его без блокировок.

## Решения

### D-01. Хост — внутри `Wizard.Cheats.Melee`, оценщик — в `Wizard.NodeGraph`

`Melee` уже владеет ровно одним hook первого кадра (`OverlayManager.FrameUpdate`), одним pipe-сервером и
одним порядком загрузки — второй хост пришлось бы с ним согласовывать. Отдельная `Wizard.Cheats.Nodes.dll`
означала бы второй пин, второй hook и гонку «кто первый». Отдельный процесс недоступен: нужен движок.

Границы: `Wizard.NodeGraph` не знает про Robust/Content; `Melee` — тонкий адаптер (IoC, ввод, ESP, чат).
Когда появится второй first-party чит с нодами, `NodeHost` переезжает в `Wizard.Cheats.Nodes.dll`
без изменения `Wizard.NodeGraph` и контрактов.

Отвергнуто: отдельная DLL сейчас; ImGui-редактор в игре; отдельный процесс.

### D-02. Контракты — в `Wizard.PluginApi.Nodes`, аддитивно

`Wizard.PluginApi` — уже единственная сборка, которую ALC отдаёт из Default-контекста. Вторая контрактная
сборка = второй риск «двух `IWizardPlugin`». Поэтому `NodeValue`, `NodeDescriptor`, `INodeProvider`,
`NodeProviderRegistry` и DTO sidecar живут там же.

- `NodeValue` — `readonly record struct` с тегом `NodeValueKind { Bool, Int, Float, String, Entity }`.
- `Entity` — `EntityRef(int Id)` (0 = invalid), а не `EntityUid`: контракт не тянет Robust.
- `IWizardPlugin` и `IPluginContext` не меняются; старые читы собираются без правок.
- Регистрация — статический реестр: один экземпляр типа на процесс гарантирован политикой ALC.

### D-03. Метаданные нод — sidecar `*.nodes.json`, не PE

Лаунчер не грузит cheat DLL: каталог читает JSON рядом с файлом (`<dll-имя>.nodes.json`, по аналогии с
`<dll-имя>.cheat.json`). Sidecar несёт `schema`, `providerId`, `providerVersion`, `assembly`,
`assemblySha256`, `nodes[]` (порты, параметры, категории, sink-флаг).

Авторитет при apply — игра: провайдер, реально зарегистрированный в процессе. Расхождение sidecar ↔
провайдер возвращается как `drift[]`, а не молча игнорируется. PE-метаданные отвергнуты: типы в них есть,
портов/параметров/категорий — нет, а грузить DLL ради них запрещено.

### D-04. Pull-оценка от sink-узлов раз в тик, мемоизация, DAG

Каждый тик оцениваются только sink-узлы; их входы рекурсивно тянут источники; результат узла мемоизируется
на тик. Циклы запрещены валидацией, порядок обхода = топологическая сортировка, посчитанная один раз при
apply. Событийная шина отвергнута: очередь, латентность и недетерминизм без выгоды для 256 узлов.

### D-05. Графы — на профиль, файлы — только GUID

`%LOCALAPPDATA%\WizardLauncher\graphs\<profileId:N>\<graphId:N>.json` + `index.json` с активным id.
Атомарная запись (уникальный `.tmp` → `File.Move(..., true)`) и `.bak` предыдущей версии. Имя графа живёт
внутри JSON и в путь не попадает → traversal невозможен по построению. Шаблоны и общие графы — позже.

### D-06. Pipe: аддитивные `graph.apply|get|clear`, статус в снимке

Один запрос = одна команда (как сейчас). Тело графа — одна строка ≤ 512 КБ. `Snapshot` получает
необязательное поле `graph`; `System.Text.Json` игнорирует неизвестные поля, поэтому старый лаунчер и
старый сервер совместимы в обе стороны. Компиляция — на pipe-потоке, подмена указателя — `Interlocked`,
тик — на game thread. Невалидный граф не трогает текущий.

### D-07. Регистрация провайдеров — общий реестр в PluginApi, порядок = порядок загрузки

Все читы грузятся до `Main`; `Melee.Load` регистрирует builtin-, trigger- и sink-провайдеров **до** установки
hook первого кадра, поэтому к первому тику реестр полон. Дубликат provider id или типа ноды: первый
побеждает, второй пишется в лог, загрузка не падает. Third-party регистрируется в своём `IWizardPlugin.Load`
(или `Bootstrap.Attach`); sidecar обязателен только для UI-каталога, не для исполнения.

### D-08. Владение game thread и атомарность

Мутирует runtime только тик (game thread, `IsFirstTimePredicted`). Apply/Status приходят с pipe-потока,
поэтому runtime публикует иммутабельный `GraphStatus` после каждого тика, а смена графа — один
`Interlocked.Exchange`. Смена графа сбрасывает состояние узлов; старое состояние не переиспользуется.
Ошибка компиляции не меняет указатель.

### D-09. UI — отдельные `nodes.js`/`nodes.css`, canvas без библиотек

Данные — только через `/v1/nodes*`; `localStorage` не источник правды. Undo/redo — снимки документа (view
не входит), 100 шагов, drag коалесится в один шаг. Статика отдаётся по белому списку: `nodes.js` и
`nodes.css` добавляются в карту `WriteFileAsync`, в `RequiredWebAssets` и, значит, в `/v1/health`.
Canvas-приёмы (DPR ≤ 2, зум к курсору, hit-test, rAF только при dirty) берутся из `docs/research-graph.md`;
модель данных — своя.

### D-10. Тесты и приёмка

- Engine-free xUnit на модель/валидацию/компиляцию/оценку/лимиты/миграцию; `Wizard.NodeGraph` ссылается
  только на `Wizard.PluginApi`, поэтому тестируется без движка.
- Runtime-тесты — фейковый провайдер + фейковый `INodeHost`, без IoC.
- Launcher.Core — стор и sidecar на temp-каталогах, API через `LauncherHost` с временным `DataDirectory`,
  pipe — через настоящий `NamedPipeServerStream` в тесте.
- Live acceptance — ручной прогон по `docs/nodes-live-acceptance.md` на локальном сервере.

## Набор нод v1

Провайдер `wizard.builtin` (в `Wizard.NodeGraph`, регистрируется хостом): категории `value`, `logic`.
Провайдер `wizard.melee` (в `Wizard.Cheats.Melee`): категории `trigger`, `cheat`.

| Тип | Кат. | Входы | Выходы | Параметры | Sink |
|---|---|---|---|---|---|
| `trigger.tick` | trigger | — | `pulse` bool, `count` int | — | нет |
| `trigger.key.held` | trigger | — | `held` bool | `key` string ("F6") | нет |
| `trigger.key.down` | trigger | — | `pressed` bool (фронт) | `key` string | нет |
| `trigger.target` | trigger | — | `selected` bool, `target` entity | — | нет |
| `value.bool` | value | — | `out` bool | `value` bool | нет |
| `value.int` | value | — | `out` int | `value` int | нет |
| `value.float` | value | — | `out` float | `value` float | нет |
| `value.string` | value | — | `out` string | `value` string | нет |
| `value.clamp` | value | `in` float | `out` float | `min`, `max` float | нет |
| `logic.and` | logic | `a`,`b` bool | `out` bool | — | нет |
| `logic.or` | logic | `a`,`b` bool | `out` bool | — | нет |
| `logic.not` | logic | `a` bool | `out` bool | — | нет |
| `logic.compare` | logic | `a`,`b` float | `out` bool | `op` enum eq/ne/lt/le/gt/ge | нет |
| `logic.gate` | logic | `value` float, `open` bool | `out` float | — | нет |
| `cheat.esp.enabled` | cheat | `on` bool | — | — | да |
| `cheat.esp.details` | cheat | `details` bool | — | — | да |
| `cheat.esp.range` | cheat | `range` float | — | — | да |
| `cheat.eye.layer` | cheat | `layer` int | — | — | да |
| `cheat.aim.assist` | cheat | `on` bool | — | — | да |
| `cheat.silent.aim` | cheat | `on` bool | — | — | да |
| `cheat.auto.slipwalk` | cheat | `on` bool | — | — | да |
| `cheat.melee.arm` | cheat | `on` bool | — | — | да |
| `cheat.chat.say` | cheat | `send` bool | — | `text` string (≤200) | да |

Правила приведения типов: `int → float` разрешено; обратное и любые другие пары — ошибка валидации.
`cheat.esp.range` пишет `EyeVision.RangeOverride` (новое nullable-поле; `null` = прежнее поведение по слою).
`cheat.melee.arm` повторяет тумблер «Melee» лаунчера (`MeleeHost.SetArmed`), а не гейтит авто-атаку — так
честнее с текущим кодом (см. Q-4). `cheat.chat.say` срабатывает по фронту `send`, не чаще 1 раза в 500 мс,
вырезает CR/LF и управляющие символы.

## JSON-схема графа (schema 1)

```json
{
  "schema": 1,
  "id": "0f0d2c1e-8a3b-4c5d-9e6f-708192a3b4c5",
  "name": "ESP по F6",
  "version": 3,
  "updatedAt": "2026-11-14T12:00:00+00:00",
  "nodes": [
    { "id": "n1", "type": "trigger.key.down", "x": 80, "y": 120,
      "params": { "key": { "kind": "string", "value": "F6" } } },
    { "id": "n2", "type": "cheat.esp.enabled", "x": 420, "y": 120, "params": {} }
  ],
  "links": [
    { "id": "l1", "from": "n1", "fromPort": "pressed", "to": "n2", "toPort": "on" }
  ],
  "view": { "x": 0, "y": 0, "zoom": 1 }
}
```

Лимиты (`GraphLimits`): 256 узлов, 512 связей, 256 КБ файл, 64 символа имя, 48 символов id узла,
512 символов строковое значение, 8192 оценки за тик, 512 глубина рекурсии. Схема новее 1 → ошибка
`graph_too_new`; отсутствующая схема → считается 1 с предупреждением.

## Карта файлов

| Путь | Статус | Ответственность |
|---|---|---|
| `src/Wizard.PluginApi/Nodes/NodeValue.cs` | new | значение, вид, `EntityRef`, коэрции, JSON-конвертер |
| `src/Wizard.PluginApi/Nodes/NodeDescriptor.cs` | new | порт, параметр, дескриптор, валидация конструкции |
| `src/Wizard.PluginApi/Nodes/INodeProvider.cs` | new | `INodeProvider`, `NodeInvocation`, `INodeState`, `INodeHost` |
| `src/Wizard.PluginApi/Nodes/NodeProviderRegistry.cs` | new | статический реестр, дубли, снимок |
| `src/Wizard.PluginApi/Nodes/NodeManifest.cs` | new | DTO sidecar `*.nodes.json` ↔ дескрипторы |
| `src/Wizard.NodeGraph/` | new | проект: документ, JSON, лимиты, валидатор, компилятор, runtime, host, builtin |
| `src/Wizard.Launcher.Core/NodeGraphStore.cs` | new | профильные графы, атомарная запись, `.bak`, index |
| `src/Wizard.Launcher.Core/NodeSidecarCatalog.cs` | new | скан `*.nodes.json`, проблемы, дрейф |
| `src/Wizard.Launcher.Core/StaticFiles.cs` | new | единая карта имя→MIME для отдачи статики и health |
| `src/Wizard.Launcher.Core/LauncherServer.Nodes.cs` | new | partial: маршруты и обработчики `/v1/nodes*` |
| `src/Wizard.Launcher.Core/LauncherServer.cs` | edit | реестр маршрутов + карта статики |
| `src/Wizard.Launcher.Core/CheatPipe.cs` | edit | ops графа, `GraphStatus`, лимит строки |
| `src/Wizard.Launcher.Core/CheatLoader.cs` | edit | `Wizard.NodeGraph` из Default в ALC чита |
| `src/Wizard.Cheats.Melee/NodeHost.cs` | new | тик, регистрация, apply/status, fail-open |
| `src/Wizard.Cheats.Melee/Nodes/*.cs` | new | контекст, триггеры, cheat-sinks |
| `src/Wizard.Cheats.Melee/Melee.cs` | edit | регистрация провайдеров в `Load` |
| `src/Wizard.Cheats.Melee/MeleeHost.cs` | edit | вызов `NodeHost.Tick` |
| `src/Wizard.Cheats.Melee/CheatPipeServer.cs` | edit | `graph.*` ops, лимит строки |
| `src/Wizard.Cheats.Melee/EyeVision.cs` | edit | `RangeOverride` |
| `src/Wizard.Cheats.Melee/Wizard.Cheats.Melee.dll.nodes.json` | new | sidecar первого набора |
| `src/Wizard.Launcher.App/wwwroot/nodes.js` | new | палитра, канвас, инспектор, undo, API |
| `src/Wizard.Launcher.App/wwwroot/nodes.css` | new | стили вкладки по `DESIGN.md` |
| `src/Wizard.Launcher.App/wwwroot/index.html` | edit | подключение `nodes.js`/`nodes.css` |
| `src/Wizard.Launcher.App/wwwroot/app.js` | edit | пункт «Ноды», `renderNodes`, teardown |
| `tools/cheats/build-melee.ps1` | edit | копировать `*.nodes.json` рядом с DLL |
| `samples/NodesSample/` | new | пример стороннего провайдера + sidecar |
| `Wizard.Launcher.slnx` | edit | `Wizard.NodeGraph`, `samples/NodesSample` |
| `tests/Wizard.Launcher.Tests/Node*.cs` | new | контракты, граф, runtime, стор, sidecar, pipe, API, статика |
| `docs/nodes-sdk.md` | new | SDK для сторонних авторов |
| `docs/nodes-live-acceptance.md` | new | ручной прогон |
| `docs/plugin-api.md` | edit | короткая секция про ноды |

## Стадии

| Стадия | План | Что появляется |
|---|---|---|
| N0 Контракты | `06-01-PLAN.md` | `Wizard.PluginApi.Nodes`, реестр, sidecar-DTO, тесты контрактов |
| N1 Модель графа | `06-02-PLAN.md` | `Wizard.NodeGraph`: документ, schema 1, миграция, валидатор, компилятор |
| N2 Оценка | `06-03-PLAN.md` | runtime с мемоизацией и лимитами, `GraphHost`, builtin value/logic, тесты |
| N3 Хранилище | `06-04-PLAN.md` | профильный стор с `.bak`, sidecar-каталог с дрейфом, тесты |
| N4 API и pipe | `06-05-PLAN.md` | `/v1/nodes*`, `graph.*` в pipe, apply/status/clear, тесты |
| N5 Runtime в игре | `06-06-PLAN.md` | `NodeHost` в Melee, триггеры, cheat-sinks, sidecar, сборка |
| N6 UI и SDK | `06-07-PLAN.md`, `06-08-PLAN.md` | вкладка «Ноды», статика, SDK-документ, пример, live-acceptance |

## Критерии приёмки

1. `dotnet build Wizard.Launcher.slnx` — 0 ошибок; `dotnet test` — зелёный, включая все новые файлы тестов.
2. `src/Wizard.NodeGraph/Wizard.NodeGraph.csproj` не содержит ссылок на `Robust.*`/`Content.*`.
3. Граф с циклом, неизвестным типом, неподключённым обязательным входом или >256 узлами отклоняется с
   читаемым кодом ошибки и **не** заменяет работающий граф.
4. Сохранение → перезапуск лаунчера → чтение возвращает тот же документ; `.bak` содержит предыдущую версию;
   битый файл показывается как `broken`, а не роняет список.
5. Каталог нод строится по одним `*.nodes.json`: папка без DLL даёт запись с проблемой `assembly_missing`,
   но не ошибку и не загрузку DLL.
6. Apply через настоящий pipe возвращает статус; `/v1/nodes/status` отдаёт `graphId`, `version`, `nodes`,
   `evalMs`, `errors[]`.
7. В игре: граф «key.down F6 → cheat.esp.enabled» включает ESP; без применённого графа поведение всех
   существующих читов идентично текущему (F6/F7/F8, MMB, аим работают как раньше).
8. Вкладка «Ноды»: палитра из каталога, drag/связи/удаление, undo/redo, Save/Validate/Apply, статус;
   только токены `DESIGN.md`; `GET /nodes.js` и `/nodes.css` отдают 200, `GET /../app.js` — 404.
9. Пример `samples/NodesSample` собирается, его sidecar парсится тестом, ноды видны в каталоге после
   копирования DLL+sidecar в папку читов.
10. `docs/nodes-sdk.md` описывает объявление ноды, регистрацию, sidecar, проверку и лимиты с рабочим примером.
11. Live-acceptance пройден на локальном сервере, evidence в `docs/vault/nodes-live.md`.

## Риски

| Риск | Влияние | Смягчение |
|---|---|---|
| Pipe читает одну строку и один коннект на команду | большой граф + медленный ответ → таймаут UI | лимит 512 КБ, таймаут 2000 мс для `graph.*`, повтор из UI |
| Тик Melee уже занят (ESP/аим/ранги) | просадка кадра | бюджет 8192 оценки и замер `evalMs` в статусе; при перерасходе — предупреждение, не блокировка |
| Sinks дерутся с хоткеями F6/F7/F8 и авто-армом | «мигающее» состояние | применение только по изменению значения; last-writer-wins; хоткеи не отключаются |
| Дубликат `Wizard.NodeGraph` в ALC чита | `is`/`as` между типами провайдера и оценщика ломается | `CheatLoader` отдаёт `Wizard.NodeGraph` из Default, как `PluginApi` |
| Sidecar расходится с DLL | UI показывает ноды, которых нет в игре | `drift[]` в ответе apply + предупреждение в Validate |
| Named pipe доступен любому процессу того же пользователя | локальная инъекция команд графа | принято: секретов в графе нет, имя содержит profileId+pid; ACL — Q-6 |
| Чат-спам из графа | мут/бан на сервере | фронт + лимит 500 мс + обрезка 200 символов и управляющих символов |
| Седьмая вкладка в шапке | `DESIGN.md` описывает пять | отметить в PR: «Патчер» уже сделал шестую; «Ноды» — седьмая |
| `MeleeHost.OnFrame` рано выходит без HUD | ноды не тикают при сбое оверлеев | `NodeHost.Tick` вызывается до проверки `_hud is null` |

## Открытые вопросы

- **Q-1.** Авто-применение активного графа при старте окна (чтение `graphs/<profile>/index.json` из игры)?
  В v1 — нет; добавит файловое чтение и второй путь применения.
- **Q-2.** Шаблоны графов, копирование/вставка узлов, duplicate (Ctrl+D)?
- **Q-3.** Общие графы на несколько профилей и импорт/экспорт `.json`?
- **Q-4.** Должен ли `cheat.melee.arm` реально гейтить авто-атаку (нужно поле-гейт в `MeleeHost`)?
  В v1 повторяет существующий тумблер.
- **Q-5.** Какие ещё entity-порты нужны третьим сторонам (HP, дистанция, имя) и кто их считает?
- **Q-6.** Ужесточить ACL named pipe (текущий пользователь-only уже так, но можно SID-ограничить).
- **Q-7.** Когда выносить `NodeHost` в `Wizard.Cheats.Nodes.dll` — при втором хосте нод.

## Тесты

| Файл | Что доказывает |
|---|---|
| `NodeContractTests.cs` | `NodeValue`/конвертер, дескрипторы, реестр, manifest roundtrip |
| `NodeGraphJsonTests.cs` | schema 1, лимиты файла, миграция, `graph_too_new` |
| `NodeGraphValidationTests.cs` | id, типы портов, обязательные входы, дубли, циклы, лимиты |
| `NodeGraphCompileTests.cs` | топологический порядок, sink-список, детерминизм |
| `NodeRuntimeTests.cs` | мемоизация, изоляция исключений, бюджет, глубина, статус, атомарная подмена |
| `NodeBuiltinTests.cs` | clamp, compare (все op), gate, значения |
| `NodeGraphStoreTests.cs` | атомарность, `.bak`, битый файл, активный граф, изоляция профилей |
| `NodeSidecarTests.cs` | манифест, битый JSON, сирота, sha256, дубли provider id |
| `NodePipeProtocolTests.cs` | JSON команд/снимка с графом, лимит строки, обратная совместимость |
| `NodeApiTests.cs` | CRUD, validate, apply/status/clear через фейковый pipe |
| `NodeMeleeSidecarTests.cs` | sidecar Melee перечисляет весь набор v1 и парсится |
| `StaticFilesTests.cs` | белый список, MIME, traversal |
