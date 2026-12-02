# Пром для новой сессии (скопировать целиком)

Ниже — готовый пром. Он самодостаточен: в другой сессии не нужно помнить этот диалог.

---

```text
Ты исполняешь УЖЕ ВЫБРАННЫЙ вариант A — единый патчер для читов Wizard Launcher.
Решение пересматривать не надо. Варианты B (переписать MilliDL) и C (скопировать MusyaLoader)
отвергнуты; причины описаны в анализе. Работаем строго по плану.

Проект: C:\WizardLauncher (Windows, C#/.NET 10, WinForms + веб-UI).

ПРОЧТИ СНАЧАЛА (в этом порядке):
1. C:\WizardLauncher\.planning\cheat-loader-unified\ANALYSIS.md
   — корневая причина, доказательства с путями/строками, три варианта и почему выбран A,
   статическая оценка угроз CypherClient и Kaban.cc, ограничения C1–C9.
2. C:\WizardLauncher\.planning\cheat-loader-unified\PLAN.md
   — ультимативный план: 6 задач, файлы, сигнатуры, куски кода, тесты, команды, Review Focus.
3. C:\WizardLauncher\AGENTS.md — правила репозитория (Graphify перед grep, коммит после каждого
   рабочего шага, systematic-debugging для багов, verification-before-completion перед «готово»).
4. C:\WizardLauncher\DESIGN.md — ТОЛЬКО для Task 5 (UI), использовать токены, не хардкодить цвета.

ЧТО ДЕЛАТЬ:
- Выполни задачи 1→6 строго по порядку. Внутри каждой задачи — TDD: сначала failing test,
  потом минимальный код, потом зелёный тест, потом коммит. Не объединяй задачи в один коммит.
- Перед каждым изменением кода перечитай соответствующий файл целиком. Если код расходится
  с планом, не «подгоняй» код под текст — поправь план и запиши расхождение в раздел
  «Implementation deltas» файла ANALYSIS.md, затем продолжи.
- После каждой задачи запускай её тесты и `dotnet build Wizard.Launcher.slnx -c Release`.
  В конце — весь `.NET`-набор, UI-тест и проверка, что в src/tests нет путей к Desktop.

КРИТИЧЕСКИЕ МОМЕНТЫ ПОСЛЕДНЕГО ДИАЛОГА (НЕ ПОТЕРЯЙ):
- C0: для GameClient-маршрута ОБЯЗАТЕЛЬНО оставить `Assembly.LoadFrom(entry)`. В .NET он сам
  регистрирует `AppDomain.AssemblyResolve` и ищет зависимости в папке entry — это и есть
  «поддержка папки» у Муси (`Subverse.cs:73`). НЕ заменяй на `LoadFromAssemblyPath`.
  CheatPackageResolver — только fallback для `lib\`, `runtimes\win-x64\native\` и нативных DLL.
- Настоящий базовый тип: `Robust.Shared.ContentPack.GameClient` (RobustToolbox/.../GameClient.cs:1-8),
  НЕ `Robust.Client.GameClient`. Проверка namespace в IsGameClientModule и fixture — с этим именем.
- Gate на сторонние DLL действует для ВСЕХ стандартов, в общем цикле CheatLoader.LoadFiles,
  а не только для GameClient. Первые Wizard.* пакеты проходят по имени/id.
- Папка становится пакетом только при наличии cheat.json. Авто-детект папки без манифеста
  запрещён (исполнил бы чужой код без согласия).
- Маркер пишется дважды: до Main (честный Cheats + Queued) и повторно из postfix TryLoadModules
  через callback onInstalled, когда InitMod реально выполнился. Queued>0 и Cheats==0 — отдельный
  UI-статус.
- Полный контракт Marsey (`MarseyPatch`/`SubverterPatch`, Entry с 0/1/2 аргументами, pipe
  MarseyConf) — вне объёма. Harmony-стандарт = `[HarmonyPatch]` + PatchAll + Bootstrap.*/ModuleInitializer.
- Фикстуры — свои stub-сборки. Никакого реального движка и никаких DLL с Desktop в тестах.

ЖЁСТКИЕ ЗАПРЕТЫ:
- НЕ запускать, не инжектить, не загружать, не регистрировать и не копировать в cheats\ файлы
  C:\Users\1\Desktop\чужие читы\CypherClient (1).dll и C:\Users\1\Desktop\чужие читы\Kaban.cc full\*.
- НЕ делать нативный инжектор, CreateRemoteThread, hostfxr, DOTNET_STARTUP_HOOKS.
- НЕ копировать исходники MusyaLoader (AGPL-3.0) в src/. Только идеи.
- НЕ трогать HWID-патч,fail-closed exit code 5 и существующие тесты, если они не related к задаче.

ОЖИДАЕМЫЙ РЕЗУЛЬТАТ:
1. Патчер грузит: (а) одиночный самодостаточный DLL как сейчас, (б) папку с cheat.json и
   главным DLL + зависимостями, включая EntryPoint : GameClient через InitMod.
2. Статус честный: заqueued, но не установленный модуль НЕ считается загруженным.
3. Сторонний пакет без AllowThirdParty пропускается с внятной строкой в patcher.log.
4. MilliDL (Wizard.Cheats.Melee) работает как раньше — никаких изменений её контракта.
5. Все тесты зелёные, сборка чистая, коммиты сделаны.

Если что-то непонятно — задай ОДИН конкретный вопрос до начала работы, а не после.
```

---

Ссылки для быстрого открытия:

- План: `.planning/cheat-loader-unified/PLAN.md`
- Анализ и варианты: `.planning/cheat-loader-unified/ANALYSIS.md`
- Пром: `.planning/cheat-loader-unified/HANDOFF-PROMPT.md`
