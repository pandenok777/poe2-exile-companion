# 01. Архитектура ядра, система модулей и IPC-протокол

---

## 1. Общая архитектура и стек

* **Платформа:** `net8.0-windows` (`win-x64`), C# 12, `UseWindowsForms = true` (системный трей, Win32 `WndProc`, `RegisterHotKey`, клик-сквозной HUD, хостинг `WebView2`).
* **UI-движок:** **Microsoft.Web.WebView2** (использует системный Edge WebView2 Runtime в Windows 10/11 — лёгкий EXE без тяжёлого Electron).
* **Внешний `wwwroot/` (Hot-Swappable UI):** все файлы фронтенда (HTML, CSS, JS, темы, скины поп-апов, SVG-иконки, шрифты) лежат **в открытой папке `wwwroot/` рядом с EXE**, а не вшиты ресурсами внутрь бинарника. Любое изменение дизайна главного окна или поп-апа Прайс-чекера применяется **без перекомпиляции C#** (достаточно поправить CSS/шаблон или переключить скин в настройках).
* **Масштабирование:** `ApplicationHighDpiMode = PerMonitorV2` (идеальная чёткость на `3440×1440` Ultrawide, 4K и мультимониторах).

### 1.1. Структура дистрибутива

```text
ExileCompanion/
├── ExileCompanion.exe
├── assets/
│   └── icons/                         # app.ico + динамические иконки трея (tray_*.ico)
├── wwwroot/
│   ├── index.html                     # Каркас главного окна (shell + динамический слот модулей)
│   ├── pricecheck.html                # Каркас оверлея Прайс-чекера (загружает выбранный скин)
│   ├── fonts/                         # Локальные .woff2 (Philosopher, Manrope, JetBrains Mono)
│   ├── icons/sprite.svg               # Единый векторный SVG-спрайт всех UI-иконок
│   ├── themes/                        # Горячо заменяемые темы UI и скины поп-апа / HUD
│   │   ├── obsidian-brass/            # Тема по умолчанию («Обсидиан и старинная латунь»)
│   │   │   ├── theme.json             # Метаданные темы, шрифты, цвета HUD
│   │   │   ├── main.css               # Токены и оформление главного окна
│   │   │   └── popup.css              # Скин поп-апа Прайс-чекера
│   │   ├── frost-glass/               # Альтернативный скин (холодное матовое стекло)
│   │   └── compact-hud/               # Ультра-компактный скин поп-апа для быстрых проверок
│   ├── core/                          # Ядро фронтенда: ipc.js, router.js, theme-loader.js, audio.js
│   └── modules/                       # Изолированные UI-модули (подгружаются автоматически!)
│       ├── threat/                    # view.html + module.js + module.css
│       ├── autofilter/                # view.html + module.js + module.css
│       ├── pricechecker/              # view.html + module.js + module.css
│       └── settings/                  # view.html + module.js + module.css
├── data/                              # Патч-независимые данные и конфиги (см. 02_DATA_AND_PATCH_PROOF.md)
├── styles/                            # Визуальные стили лутфильтра PoE 2 (*.json)
├── profiles/                          # Профили фильтрации (*.json)
├── sounds/                            # 16 звуковых тем (77 .mp3) + manifest.json + custom/
└── backups/                           # Авто-бэкапы .filter и конфигов
```

---

## 2. Расширяемая модульная система (`ICompanionModule`)

Чтобы любую новую идею (например: *трекер фарма и диванов в час*, *монитор висперов из `Client.txt`*, *менеджер тайника/торговых лотов*, *таймер Сехем*, *билд-шпаргалка*) можно было добавить быстро и **без рефакторинга всей программы**, всё приложение строится вокруг контракта модулей.

### 2.1. Интерфейс модуля в C# (`Core/Modules/ICompanionModule.cs`)

```csharp
public interface ICompanionModule : IDisposable
{
    string Id { get; }                  // Уникальный ID, напр. "threat", "autofilter", "pricechecker"
    string DisplayName { get; }         // Отображаемое название в левом доке (RU)
    string IconId { get; }              // ID иконки в wwwroot/icons/sprite.svg
    int NavOrder { get; }               // Порядок в левом доке (10, 20, 30...; 900 = Настройки)
    bool RequiresAdmin { get; }         // Требуются ли права администратора (для баннера предупреждения)
    bool EnabledByDefault { get; }      // Включён ли по умолчанию

    // Инициализация с общим контекстом ядра (конфиг, экономика, хоткеи, IPC-шина, логгер)
    Task InitializeAsync(ModuleContext ctx, CancellationToken ct);

    // Регистрация собственных IPC-команд с префиксом "{Id}.*"
    void RegisterIpcHandlers(IIpcRegistry ipc);

    // Регистрация собственных глобальных хоткеев (при наличии)
    void RegisterHotkeys(IHotkeyRegistry hotkeys);

    // Опциональные пункты в контекстном меню системного трея
    IReadOnlyList<TrayMenuAction> GetTrayActions();

    // Возврат статуса для индикатора в левом доке (idle / active / warning / error)
    ModuleStatusSnapshot GetStatus();
}
```

### 2.2. Общий контекст ядра (`ModuleContext`)
Каждый модуль получает доступ только к стабильным общим сервисам ядра (никаких жёстких зависимостей модуль-на-модуль!):
* `IConfigStore` — чтение/запись **своей изолированной секции** `modules[moduleId]` в `user_config.json` (если модуль удалён/выключен, чужие настройки не ломаются).
* `IEconomyProvider` — готовый доступ к `league_prices.json`, курсам `Divine / Chaos / Exalted`, словарям `EN ↔ RU` (`trade2_items`, `trade2_stats`) и событию `OnEconomyUpdated`.
* `IEventBus` — слабосвязанная шина событий (например, `PriceOverlayOpenedEvent` → модуль `threat` сам временно ставит нажатия на паузу; `GameFocusChangedEvent`; `ThemeChangedEvent`).
* `IUiPushChannel` — отправка push-сообщений во фронтенд (`{ event: "<moduleId>.<event>", data: ... }`).
* `ILogger` — единый кольцевой логгер (`data/logs/companion.log`).

### 2.3. Автоподключение фронтенд-части модуля
1. При старте `index.html` вызывает `app.init` и получает массив `modules[]` (отсортированный по `NavOrder`, с `id`, `displayName`, `iconId`, `enabled`, `requiresAdmin`).
2. **Левый вертикальный док генерируется полностью динамически** из этого массива (в `index.html` НЕТ жёстко зашитых кнопок вкладок!).
3. При клике по пункту дока `router.js` лениво подгружает:
   * `wwwroot/modules/<id>/module.css` (один раз),
   * `wwwroot/modules/<id>/view.html`,
   * `wwwroot/modules/<id>/module.js` (экспортирует `mount(container, api)` и `unmount()`).
4. На вкладке **«Настройки → Модули»** пользователь может включать/выключать любой модуль тумблером (скрывается из дока и освобождает его хоткеи/таймеры).

### 2.4. Как добавить новый модуль в будущем (4 простых шага)
1. Создать класс `Modules/<NewName>/<NewName>Module.cs`, реализующий `ICompanionModule`.
2. Зарегистрировать его одной строкой в `ModuleRegistry.RegisterBuiltIn(...)` (или положить DLL в `plugins/` — предусмотрена точка расширения под внешние сборки).
3. Создать папку `wwwroot/modules/<id>/` с `view.html`, `module.js`, `module.css` (используя CSS-переменные текущей темы `--bg`, `--surface`, `--accent` — новый модуль **автоматически** унаследует любую выбранную тему!).
4. Добавить иконку в `wwwroot/icons/sprite.svg`. Всё — модуль сам появится в доке, трее, настройках и конфиге!

---

## 3. Протокол обмена WebView2 ↔ C# (JSON-RPC IPC)

### 3.1. Формат сообщений
* **UI → C# (Запрос):** `{ "id": "req-42", "action": "<scope>.<command>", "payload": { ... } }`
* **C# → UI (Ответ):** `{ "id": "req-42", "ok": true, "data": { ... }, "error": null }` (при ошибке: `"ok": false, "error": { "code": "...", "message": "..." }`).
* **C# → UI (Push-событие):** `{ "event": "<scope>.<name>", "data": { ... } }`.

### 3.2. Реестр базовых команд ядра и модулей

| Namespace | Команды (UI → C#) | Push-события (C# → UI) |
|---|---|---|
| `app.*` | `app.init`, `app.windowAction` (`min`/`max`/`close`/`tray`), `app.setTheme`, `app.setPopupSkin`, `app.setHudTheme`, `app.listThemes`, `app.reloadUi`, `app.toggleModule`, `app.restartAsAdmin`, `app.openFolder` | `app.themeChanged`, `app.gameFocusChanged`, `app.toast` |
| `data.*` | `data.syncAll`, `data.getStatus`, `data.setLeague`, `data.getOffsets`, `data.saveOffsets`, `data.importOffsetsFile`, `data.searchBaseTypes` | `data.syncProgress`, `data.economyUpdated` |
| `threat.*` | `threat.getConfig`, `threat.saveConfig`, `threat.toggle`, `threat.testScan`, `threat.importLegacy` | `threat.vitalsTick`, `threat.stateChanged` |
| `autofilter.*` | `autofilter.getConfig`, `autofilter.saveConfig`, `autofilter.listProfiles`, `autofilter.saveProfile`, `autofilter.deleteProfile`, `autofilter.listStyles`, `autofilter.saveStyle`, `autofilter.deleteStyle`, `autofilter.exportStyle`, `autofilter.importStyle`, `autofilter.listSounds`, `autofilter.shuffleSounds`, `autofilter.compileAndDeploy` | `autofilter.deployResult` |
| `pricecheck.*` | `pricecheck.getConfig`, `pricecheck.saveConfig`, `pricecheck.getHistory`, `pricecheck.clearHistory`, `pricecheck.recheck`, `pricecheck.openTradeUrl`, `pricecheck.setPinned`, `pricecheck.closeOverlay`, `pricecheck.previewSample` | `pricecheck.loading`, `pricecheck.result`, `pricecheck.error`, `pricecheck.rateLimitTick` |

---

## 4. Глобальные хоткеи, системный трей и права доступа

* **Единый `HotkeyManager`:** использует Win32 `RegisterHotKey` на скрытом message-only окне + таблицу виртуальных кодов `VK_*` (не зависит от раскладки EN/RU!). При конфликте с другим приложением выводит аккуратное уведомление и позволяет переназначить хоткей в UI без перезапуска.
* **Системный трей (`TrayManager`):**
  * Клик ЛКМ / двойной клик — показать/свернуть главное окно.
  * Меню ПКМ: статус игры и курса лиги, **Вкл/Выкл Помощник**, **Обновить цены и пересобрать фильтр**, **Переключить скин поп-апа**, пункты от подключённых модулей (`GetTrayActions()`), **Выход** (с обязательным `ReleaseAllKeys()` и `UnregisterAll()`).
  * Иконка трея динамически меняется в зависимости от состояния (см. `06_DESIGN_THEMES_AND_ICONS.md`).
* **Безопасность и Graceful Degradation:**
  * При запуске без прав администратора ядро НЕ падает: выставляет флаг `isAdmin = false`, отключает только `GameMemory.Attach()`, а `AutoFilter`, `PriceChecker` и любые будущие не-memory модули работают штатно.
  * При необработанном исключении `AppDomain.UnhandledException` гарантированно отпускает все зажатые клавиши (`KeyPresser.ReleaseAll()`) и пишет трассировку в `data/logs/crash.log`.

---

## 9. Публикация на GitHub и встроенный Self-Updater

* **Репозиторий и релизы:** проект публикуется на GitHub с релизами (`GitHub Releases`, тег `vX.Y.Z`). К каждому релизу прикладываются два архива:
  1. `ExileCompanion-vX.Y.Z-update.zip` (~1–2 МБ: `ExileCompanion.exe`, `ExileCompanion.dll`, `wwwroot/`, без `data/user_config.json` и `sounds/`) — для быстрого автообновления.
  2. `ExileCompanion-vX.Y.Z-full-win-x64.zip` — полная сборка со звуками для новых пользователей (чтобы делиться ссылкой).
* **Механизм проверки и установки обновлений по кнопке (и тихая проверка при старте):**
  1. Запрос `GET https://api.github.com/repos/<owner>/<repo>/releases/latest` (без токена, публичный API).
  2. Сравнение `tag_name` с текущей версией сборки (`AssemblyInformationalVersion`).
  3. При наличии новой версии в шапке и настройках появляется кнопка **«Обновить до vX.Y.Z»** + список изменений (`body`).
  4. По нажатию: скачивание `update.zip` во временную папку → запуск `updater.cmd` (ждёт 1.5 с завершения PID, распаковывает поверх с сохранением `data/user_config.json`, `sounds/`, `profiles/`, `styles/`, удаляет кеш `ExileCompanion.exe.WebView2` и запускает свежий `ExileCompanion.exe`) → текущее приложение само закрывается (`Application.Exit()`).

