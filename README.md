<!-- layer: doc | responsibility: project readme -->
# 🧙 Wizard Launcher

> **Кастомный лаунчер Space Station 14 (SS14)** 🚀
> Хост на C# / .NET + WinForms, внутри живёт веб-морда в `wwwroot/` 🌐
> И да, это **ларп**. Но ларп **рабочий** 😎🫡

**Альфа-репозиторий (1.5.0).** Инвайты персональные, репо приватный 🔒. Портативные сборки публикует владелец в GitHub Releases 📦.

---

## 🎯 Что он умеет (честно, без вранья)

### 🌐 Серверы и хабы
1. **Хабы и серверы в одном месте** — поиск и фильтрация по хабам, всё крутится в `wwwroot/app.js` 🔍
2. **Избранное и сессии** — любимые серверы сохраняются, сессии запоминаются ⭐
3. **Контент-кэш** — качает и кэширует ресурсы, не качает одно и то же дважды 📥💾

### 👥 Мультиаккаунт
4. **Параллельные окна** — несколько аккаунтов одновременно 🪟🪟
5. **Профили** — у каждого профиля свой HWID, токен и выход в сеть (SOCKS5 / VPN-ссылка / напрямую) 🪪🌐
6. **Egress-префлайт** — проверяет, что выход реально работает, прежде чем запускать 🧪

### 🔧 Патчер (главная фишка)
7. **Грузит читы и HWID-хуки ДО `Main` игры** ⚡
   - встроенный контракт плагинов (`IWizardPlugin`, см. `docs/plugin-api.md`) 🔌
   - legacy-инжектор (MarseyLoader-стиль): чужие DLL с `[HarmonyPatch]` получают `PatchAll`, статические `Bootstrap` / `EntryPoint` вызываются, модули в стиле `GameClient` (Cypher и пр.) идут через движковый путь `InitMod` 🧬
   - **любой DLL** кинул в `cheats/` и выбрал в меню — поехал 🚗
8. **HWID-патч** — подмена железа на уровне клиента 🪛
9. **Пины целостности информационные** — любой DLL, положенный в папку и выбранный в меню, запускается (предупреждение, не стена) ⚠️

### 🎮 Читы (Wizard.Cheats.Melee и друзья)
10. **ESP-оверлеи** — подсветка игроков, антагов, стамины, визоров 👁️
11. **Аим / таргетинг** — наведение, слоты целей, фидбек попаданий 🎯
12. **Боевые хелперы** — melee-атаки, фейсинг, martial arts, anti-AFK, slip-walk 🥊
13. **InfoHUD / Naki HUD** — инфа на экране, якоря, границы 📊
14. **Радар / сканер** — отдельные хосты Wizard.RadarHost / Wizard.ScannerHost 📡

### 🧩 UI и архитектура
15. **Модульный UI** — блоки отдельные модули (`init` / `render` / `destroy`), форки могут менять куски 🧱
16. **Музыкальная библиотека** — свой плеер для музла 🎵
17. **Локальный сервер-хост** — поднять свой сервер прямо из лаунчера 🏠
18. **Автообновление** — self-update 🔄
19. **VPN-ссылка / SingBox** — запуск туннеля из лаунчера 🛡️

### 🛡️ Приватка и безопасность
20. **Маскировка секретов** в логах 🔒
21. **Одиночный инстанс** — не запускается дважды 🚫
22. **Логи патчера** в `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log` 📝

---

## 🚀 Быстрый старт (для разрабов)

Нужен .NET 10+ и Windows (тесты под `net10.0-windows`) 🪟

```powershell
dotnet build src/Wizard.Launcher.App
dotnet run --project src/Wizard.Launcher.App
dotnet test
```

---

## 🤝 Как предлагать изменения

Разрешено: смотреть код, клонить, собирать, тестить локально, качать релизы, открывать **issues** и **draft PR из форка** ✅

Запрещено: пуш в upstream, merge, создание/правка релизов и тегов, изменение прод-артефактов ❌

1. Получить **Read** на репо (персональный инвайт) 📨
2. Форк → ветка на форке → **draft PR** (или issue) 🌿
3. Владелец ревьюит и мержит. Без его подписи ничего не мержится 🖊️

Не удаляй debug-инструменты в `tools/poc/` без явной замены в PR 🛠️

---

## 🔌 Плагины

Плагины грузятся в клиент до `Main`. Установка: `%LOCALAPPDATA%\WizardLauncher\plugins\<id>\` (`plugin.json` + DLL, реализующая `IWizardPlugin`). Образец: `samples/HelloPlugin` 📂. API: [`docs/plugin-api.md`](docs/plugin-api.md). Лог: `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log` 📝.

---

## 📦 Портативный zip (только владелец)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/publish.ps1 -Version 1.5.0
```

Чеклист: [`docs/release.md`](docs/release.md). Перед шипом всегда `tools/publish/secrets-scan.ps1` 🔐.

---

# Wizard Launcher (EN)

Custom launcher for Space Station 14 (SS14). C# / .NET WinForms host with an embedded web UI (`wwwroot/`).

**Alpha repo (1.5.0).** Personal invites, private repo. Portable builds published as GitHub Releases by the owner.

## Quick start

```powershell
dotnet build src/Wizard.Launcher.App
dotnet run --project src/Wizard.Launcher.App
dotnet test
```

## Plugins

Load before `Main`. Install under `%LOCALAPPDATA%\WizardLauncher\plugins\<id>\` (`plugin.json` + DLL implementing `IWizardPlugin`). Sample: `samples/HelloPlugin`. Log: `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log`.

---

> 🧙 **Wizard Launcher** — ларп, но рабочий. Не врём, не приукрашиваем, просто делаем 🫡✨
> *"И пиздец тебе, пиздец — давай посмотрим в глаза правде"* 👁️👁️ (Baby Melo, не я придумал 😅)