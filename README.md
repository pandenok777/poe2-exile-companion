<div align="center">

# 🐱 PoE 2 Exile Companion

**Универсальный помощник для Path of Exile 2 (RU & EN): Умный Прайс-чекер, AutoFilter с 32 звуковыми темами и Авто-фласки / Сканер угроз**

[![Latest Release](https://img.shields.io/github/v/release/pandenok777/poe2-exile-companion?style=for-the-badge&color=d4a853)](https://github.com/pandenok777/poe2-exile-companion/releases/latest)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20Windows-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/)
[![WebView2](https://img.shields.io/badge/UI-WebView2%20Tactical%20Graphite-1f2937?style=for-the-badge)](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
[![License](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=for-the-badge)](https://github.com/pandenok777/poe2-exile-companion/releases/latest)

[⬇ Скачать последнюю версию (Windows x64)](https://github.com/pandenok777/poe2-exile-companion/releases/latest) · [📖 Документация](./docs/00_INDEX.md)

</div>

---

## ✨ Возможности

### 💰 1. Умный Прайс-чекер (`Alt+D` / `Ctrl+D` · `Alt+W` для PoE2DB)
- **Точный парсинг RU & EN (`Ctrl+Alt+C`):** автоматически очищает диапазоны тиров `71(65-74)%`, считает среднее `(X+Y)/2` для диапазонов `от 23 до 37`, распознаёт домены `explicit`, `implicit`, `skill`, `fractured`, `desecrated`, `rune` и многострочные моды.
- **Умный учёт гнёзд (`total_augment_sockets`):** автоматически включает фильтр по гнёздам для дорогих баз (1+ на скипетрах, 2+ на 1H/фокусах/броне-слотах, 3+ на нагрудниках/2H).
- **Mod Analytics (v5.0):**
  - Мгновенные бейджи ценности модов: `ТОП`, `РУНА`, `НИЗ`, `нет в Trade2`.
  - Кнопка **`📊 Анализ`** — Leave-One-Out мультизапрос, показывающий вклад каждого мода в цену (`+4.5 div` / `-1.5 div`).
- **Анти-прайсфиксер и гистограмма:** максимум 1 лот на аккаунт продавца, отсечение демпинг-выбросов, топ-6 лотов и гистограмма цен видны **сразу без скролла**.
- **Мгновенный кэш валюты и стаков:** `poe.ninja` + `poe2scout` (0 запросов к Trade2) с расчётом цены за 1 шт и за весь стак (`Стак ×14: 14 div`).
- **Советник по Сфере удачи (`Orb of Chance`):** на белых базах мгновенно показывает все возможные уники и их цены.
- **Проверка опасных модов карт (Waystones)** и **Плитки Предтеч (Precursor Tablets)** с учётом `Uses remaining`.

<p align="center">
  <img src="./docs/screenshots/pricechecker_popup.png" alt="Прайс-чекер в действии" width="380" />
</p>

---

### 🎵 2. AutoFilter + 32 звуковые темы (305 нормализованных `.mp3`)
- Автоматическая генерация `.filter` для PoE 2 по живым ценам лиги (`poe.ninja` + `poe2scout` — 511 уников, 284 шанс-базы).
- **32 готовые звуковые темы** (мемы, кино, игры, озвучка, аниме, классика) + режимы «Одна тема» / «Микс» / «Рандом» и предпрослушивание прямо в программе.
- Валидация всех `BaseType` по официальному словарю `trade2_items_en.json` — фильтр гарантированно загружается без ошибок после патчей.

---

### 🛡️ 3. Помощник (Авто-фласки HP/MP + Сканер угроз + HUD над фласками)
- Автоматическое прожатие фласок здоровья и маны по порогам (`HP < 90%`, `MP < 55%`) и сканер угроз в заданном радиусе.
- **Умный HUD-оверлей:** сам определяет разрешение монитора PoE 2 (`1080p`, `1440p`, `3440×1440`, `4K`) и встаёт ровно **над фласками и справа от сферы HP**.
- Автоматически скрывается при Alt+Tab (виден только поверх окна PoE 2) и ставится на паузу при открытии прайс-чекера.

<p align="center">
  <img src="./docs/screenshots/hud_overlay.png" alt="HUD Помощника над фласками" width="640" />
</p>

---

### 🔄 4. Встроенное автообновление (GitHub Releases)
- Программа сама проверяет наличие новых версий на GitHub.
- Обновление в 1 клик кнопкой **«Обновить»** в шапке — скачивает свежую сборку, сохраняет все твои настройки (`user_config.json`) и звуки (`sounds/`), и сама перезапускается.

---

## ⌨️ Горячие клавиши (по умолчанию)

| Комбинация | Действие |
|---|---|
| `Ctrl+Q` | Включить / выключить Помощника (авто-фласки и угрозы) |
| `Ctrl+D` / `Alt+D` | Открыть Прайс-чекер по предмету под курсором (настраивается) |
| `Alt+W` | Открыть предмет или базу на **PoE2DB / Wiki** |
| `Esc` | Закрыть оверлей Прайс-чекера |

---

## 🚀 Установка и запуск

1. Скачай **`ExileCompanion-v2.3.0-win-x64.zip`** из раздела [Releases](https://github.com/pandenok777/poe2-exile-companion/releases/latest).
2. Распакуй в любую папку (например, `C:\Games\ExileCompanion`).
3. Убедись, что установлен [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
4. Запусти **`ExileCompanion.exe`** (для модуля «Помощник» требуются права Администратора).
5. Нажми **«Обновить базу»** в правом верхнем углу для синхронизации цен текущей лиги.

---

## 🧩 Темы и модульная архитектура
- Все темы оформления (`Tactical Graphite`, `Obsidian Brass` и др.) лежат в `wwwroot/themes/` и меняются без пересборки EXE.
- Новые модули подключаются через интерфейс `ICompanionModule` — см. [01_ARCHITECTURE_AND_MODULES.md](./docs/01_ARCHITECTURE_AND_MODULES.md).
