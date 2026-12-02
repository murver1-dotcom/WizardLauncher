<!-- layer: doc | responsibility: Russian technical docs for the Wizard Launcher -->
# Wizard Launcher — техническая документация (русский)

Версия: **1.3.5**. Платформа: **Windows**, **.NET 10** (`net10.0-windows` для приложения и тестов).

Связанные файлы: [launcher-en.md](launcher-en.md) · [patcher-ru.md](patcher-ru.md) · [plugin-api.md](plugin-api.md) · [README](../README.md)

---

## 1. Что это

Wizard Launcher — кастомный лаунчер **Space Station 14 (SS14)**:

- хост WinForms с встроенным UI на **WebView2** (`wwwroot/`)
- локальный HTTP API для профилей, сессий, хабов, локальных серверов и Патчера
- на профиль: **HWID**, токен авторизации, **egress** (direct / SOCKS5 / VPN-туннели)
- встроенный **Патчер**: хуки и опциональные DLL читов/плагинов **до** `Main` игры

Официальный аккаунт-сервис SS14 не заменяется — лаунчер оркестрирует запуск клиента.

---

## 2. Архитектура

```
┌─────────────────────────────────────────────────────────┐
│  Wizard.Launcher.App (WinForms + WebView2)              │
│  Program.cs → MainForm → wwwroot (app.js / CSS / HTML)  │
└──────────────────────────┬──────────────────────────────┘
                           │ HTTP + X-Wizard-Token
┌──────────────────────────▼──────────────────────────────┐
│  Wizard.Launcher.Core                                   │
│  LauncherHost / LauncherServer / ProfileStore / Sessions│
│  LaunchPlan / LoaderHost / HwidPatch / CheatLoader      │
│  Egress (VpnLink, sing-box, UdpRelay) / ContentCache    │
└─────────────┬───────────────────────────┬───────────────┘
              │                           │
┌─────────────▼───────────┐   ┌───────────▼───────────────┐
│  Wizard.PluginApi       │   │  Процесс клиента          │
│  контракт IWizardPlugin │   │  --loader → Robust.Client │
└─────────────────────────┘   └───────────────────────────┘
```

### Режимы процесса

| Режим | Вход | Назначение |
|-------|------|------------|
| Обычный UI | `WizardLauncher.exe` | `LauncherHost` + WebView2 на локальном origin API |
| Только API | `--api-only` | Тот же хост; base URL и токен в stdout (без UI) |
| Loader | `--loader …` | Дочерний путь: движок/контент, стадия Патчера, вызов `Main` |

Второй запуск UI фокусирует уже работающий хост (single-instance).

---

## 3. Основные модули

| Проект / область | Путь | Ответственность |
|------------------|------|-----------------|
| Хост приложения | `src/Wizard.Launcher.App` | WinForms, WebView2, UI, точка входа |
| Ядро | `src/Wizard.Launcher.Core` | API, профили, запуск, патчер, egress, контент |
| Plugin API | `src/Wizard.PluginApi` | `IWizardPlugin` / `IPluginContext` |
| First-party чит | `src/Wizard.Cheats.Melee` (+ `.Logic`) | Melee / ESP / Aim / Slip → `%LOCALAPPDATA%\WizardLauncher\cheats\` |
| Примеры | `samples/*` | HelloPlugin, WizardLabel, foreign entry |
| Тесты | `tests/Wizard.Launcher.Tests` | xUnit, Windows TFM |
| Публикация | `tools/publish/` | Portable zip + сканер секретов |

### Блоки ядра (по смыслу)

- **LauncherHost / LauncherServer** — loopback HTTP API, заголовок `X-Wizard-Token`
- **ProfileStore** — шифрованные профили (`profiles.enc`)
- **Sessions** — окна игры и жизненный цикл egress (при смерти туннеля окно закрывается)
- **LaunchPlan** — окружение процесса (`WIZARD_HWID`, `WIZARD_PATCH`, прокси-переменные)
- **LoaderHost** — загрузка `Robust.Client`, HWID-патч + читы/плагины, затем `Main`
- **ContentCache / ForeignLauncherCache / LocalServerHost** — движок, контент, локальные паки
- **AppVersion / SelfUpdate** — версия и опциональная проверка релизов GitHub

---

## 4. Как проходит запуск

1. UI или API выбирает **профиль** и **адрес сервера**.
2. При необходимости — **preflight egress**; мёртвый прокси/VPN → отказ, без тихого fallback на direct.
3. Готовятся движок и контент (скачивание или локальный пак / `client.zip` привязан к слушающему паку).
4. `LaunchPlan.Build` выставляет env процесса.
5. Клиент стартует с `--loader`. Внутри:
   - загрузка сборки клиента
   - **HwidPatch** (MonoMod.RuntimeDetour) при `WIZARD_PATCH=1`
   - **CheatLoader** / плагины (только закреплённые читы)
   - вызов `Main`
6. Маркер статуса и `patcher.log` фиксируют хуки и целостность читов (секреты маскируются).

Fail-closed по HWID: неполный патч → выход процесса / ошибка сессии; нельзя оставлять окно на реальном HWID машины.

---

## 5. Сборка

### Требования

- Windows 10/11
- SDK [.NET 10](https://dotnet.microsoft.com/download)
- Runtime WebView2

### Сборка и запуск

```powershell
dotnet build Wizard.Launcher.slnx -c Release
dotnet run --project src/Wizard.Launcher.App -c Release
```

Дымовой API-режим:

```powershell
dotnet run --project src/Wizard.Launcher.App -c Release -- --api-only
```

### Тесты

```powershell
dotnet test Wizard.Launcher.slnx -c Release
```

### Portable (владелец)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/publish.ps1 -Version 1.3.2
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/secrets-scan.ps1
```

См. [release.md](release.md), [README-portable.md](README-portable.md).

---

## 6. Конфигурация и данные

| Путь | Назначение |
|------|------------|
| `%LOCALAPPDATA%\WizardLauncher\` | Корень данных |
| `profiles.enc` (+ `.bak`) | Профили |
| `cheats\` | DLL читов + `.cheat.json`; пины в `patcher.json` |
| `plugins\<id>\` | Плагины + `plugin.json` |
| `logs\` | логи лаунчера / патчера / клиента |
| `wwwroot\` рядом с exe | UI |

### Важные переменные окружения

| Переменная | Роль |
|------------|------|
| `WIZARD_HWID` | HWID профиля (64 hex) |
| `WIZARD_PATCH` | `1` / `0` — стадия HWID-патча |
| `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` / `NO_PROXY` | прокси при egress |
| `WIZARD_GITHUB_TOKEN` / `GITHUB_TOKEN` | опционально для приватных релизов |
| `WIZARD_LOCAL_SERVER_PACKS` | опционально `id=path;…` |

Не коммитить живые токены, дампы профилей и `.env` с секретами.

---

## 7. Зависимости (обзор)

| Зависимость | Где | Заметки |
|-------------|-----|---------|
| .NET 10 / WinForms | App | хост |
| WebView2 | App | UI |
| MonoMod.RuntimeDetour | Core | хуки (не класть `0Harmony` рядом с клиентом) |
| Sqlite / SQLitePCLRaw | Core | кэш/контент |
| NSec / ProtectedData | Core | крипто / защита данных |
| SharpZstd | Core | сжатие |
| Robust / SS14 client | снаружи | из установки движка или локального пака |

Версии пакетов — в `.csproj`; версия продукта — в `Directory.Build.props`.

---

## 8. Безопасность

- Токен API внедряется в WebView2 при создании документа; главный фрейм не уходит с origin лаунчера.
- В логах — маскирование токенов; в документации не размещать живые секреты.
- Коллабораторы: fork → draft PR; merge и релизы — только у владельца.

---

## 9. Дальше читать

| Тема | Документ |
|------|----------|
| Howto патчер / HWID / VPN | [howto-patcher-hwid-vpn.md](howto-patcher-hwid-vpn.md) |
| Техдок патчера | [patcher-ru.md](patcher-ru.md) |
| Контракт плагинов | [plugin-api.md](plugin-api.md) |
| Аккаунты / API | [spec-accounts.md](spec-accounts.md) |
