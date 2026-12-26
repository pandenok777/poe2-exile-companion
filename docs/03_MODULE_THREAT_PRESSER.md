# 03. Модуль «Помощник» (`threat` — интеграция `F:\poe2_threat_presser`)

---

## 1. Цель модуля
Бесшовно перенести всю проверенную и рабочую логику из `F:\poe2_threat_presser\publish_new` в единое приложение, сохранив 100% прежнего поведения, добавив удобный современный дашборд, обновлённый клик-сквозной HUD и безопасную синхронизацию с Прайс-чекером.

---

## 2. Переносимые компоненты (1-в-1 из `F:\poe2_threat_presser`)

| Исходный файл | Новое место в проекте | Изменения / улучшения |
|---|---|---|
| `Offsets.cs` | `Modules/Threat/Offsets.cs` | Совместимость со старым `offsets.json` + поддержка массива `ProcessNames` (`PathOfExileSteam`, `PathOfExile`). |
| `GameMemory.cs` | `Modules/Threat/GameMemory.cs` | Перенос `OpenProcess`, `ReadProcessMemory`, `VirtualQueryEx`, сигнатурного сканера `GameStatesPattern` и `IsProcessAlive()`. Добавлено авто-переподключение при перезапуске PoE 2. |
| `ThreatScanner.cs` | `Modules/Threat/ThreatScanner.cs` | Перенос `Scan()` (обход `StdMap` сущностей, фильтр `IgnoredPathTokens`, расчёт дистанции `10 grid units = 1 м`) и `ReadPlayerVitals()` (HP/Mana current/unreserved/total/%). |
| `KeyPresser.cs` | `Modules/Threat/KeyPresser.cs` | Перенос `SendInput` (ScanCodes), поддержка нескольких клавиш (`HpKeys`, `ManaKeys`), режима удержания (`HoldThreatKey` + keep-alive) и `ReleaseAll()` при паузе/выходе. |
| `OverlayTooltipForm.cs` | `UI/HudOverlayForm.cs` | Клик-сквозная плашка (`StartPosition = Manual`, `WS_EX_NOACTIVATE \| WS_EX_TRANSPARENT \| WS_EX_TOOLWINDOW \| WS_EX_TOPMOST`), оформление берётся из активной `hudTheme` (см. `06_DESIGN_THEMES_AND_ICONS.md`). **Авто-позиционирование под любое разрешение экрана** (по умолчанию — ровно над фласками, справа от синего обода сферы ХП: `X = bounds.Left + round(H * 0.214)`, `Y = bounds.Bottom - round(H * 0.143) - hudHeight`, где `bounds = Screen.FromHandle(poe2Hwnd).Bounds`). **Показывается только когда окно PoE 2 в фокусе** (при Alt+Tab автоматически скрывается за ~0.1 с, кроме режима ручного перетаскивания). Поддерживает ручное перетаскивание («Двигать HUD» → сохраняет `hudAutoPosition = false`, `hudX`, `hudY`) и кнопку возврата **«Авто (над фласками)»**. |

---

## 3. Автоимпорт существующих настроек пользователя
При первом запуске `ExileCompanion.exe`:
1. Проверяется наличие `F:\poe2_threat_presser\publish_new\config.json` и `offsets.json`.
2. Если файлы найдены, их значения автоматически импортируются в `data/user_config.json → modules.threat` и `data/offsets.json` (с сохранением твоих текущих порогов: `HP < 90% → [1]`, `Mana < 55% → [2]`, `Threat 3 м → [W]`, хоткей `Ctrl+Q`).
3. На вкладке «База и Конфиг» остаётся кнопка **«Импортировать config/offsets из папки»** для ручного переноса в любой момент.

---

## 4. Интеграция с другими модулями и безопасность
* **Пауза во время Прайс-чекера:** при получении события `PriceOverlayOpenedEvent(true)` (если включён `pauseThreatWhileOpen: true`) модуль временно приостанавливает нажатия клавиш, отпускает удерживаемую клавишу и показывает на HUD жёлтый статус **`ПАУЗА (прайс-чекер)`**. При **любом** закрытии оверлея (кнопка `×`, `Esc` или клик обратно в игру через `PriceOverlayWindow.OnHidden`) публикуется `PriceOverlayOpenedEvent(false)` и работа Помощника мгновенно возобновляется.
* **Режим `--test`:** запуск `ExileCompanion.exe --test` повторяет диагностику из `Program.cs` (`test_scan.txt` с `AreaLevel`, `Entities`, `Threats`, `HP`, `MP` и статусом `GameMemory`), а также доступен кнопкой **«🧪 Тест чтения памяти»** прямо в UI.
* **Отображение на экране модуля:**
  * Верхний блок живой телеметрии (обновляется `4 раза/сек`, только когда открыта вкладка): плавные полоски `HP %` / `MP %`, индикатор статуса подключения к `PID`, счётчик врагов в радиусе, крупная кнопка **`ВКЛ / ВЫКЛ [Ctrl+Q]`**.
  * Ниже 3 аккуратные карточки настроек: **Здоровье (HP)** · **Мана (MP)** · **Сканер угроз (Threat)** + компактный блок позиции и прозрачности HUD.
  * Все изменения сохраняются мгновенно в `user_config.json` и сразу применяются к живым таймерам без перезапуска.
