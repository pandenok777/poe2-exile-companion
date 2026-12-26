# 02. Патч-независимые данные, проверенные API и JSON-схемы

> **Главный принцип:** ни один патч или новая лига *Path of Exile 2* (1.0, 1.1, 1.2…) не требует перекомпиляции программы. Все списки лиг, валют, уников, баз, модов, иконок, категорий и оффсетов памяти загружаются из внешних JSON-файлов в `data/` и обновляются в 1 клик.

---

## 1. Проверенные живые API (все подтверждены HTTP 200 JSON)

| Задача | URL | Примечание |
|---|---|---|
| Активные лиги (официально) | `GET https://www.pathofexile.com/api/trade2/data/leagues` | Возвращает `result[].id` (`realm == "poe2"`) |
| Активные лиги (`poe.ninja`) | `GET https://poe.ninja/poe2/api/data/index-state` | `economyLeagues[]`, `buildLeagues[]` |
| Активные лиги + курсы (`poe2scout`) | `GET https://api.poe2scout.com/poe2/Leagues` | Поля `Value`, `IsCurrent`, `DivinePrice` (в ex), `ChaosDivinePrice` (в c) |
| Цены валюты / рун / ядер / оменов / идолов (`poe.ninja`) | `GET https://poe.ninja/poe2/api/economy/exchange/current/overview?league={league}&type={category}` | 13 проверенных категорий: `Currency`, `Fragments`, `Abyss`, `UncutGems`, `LineageSupportGems`, `Essences`, `SoulCores`, `Idols`, `Runes`, `Ritual`, `Expedition`, `Delirium`, `Breach` |
| Цены уников + **`IsChanceable`** + иконки (`poe2scout`) | `GET https://api.poe2scout.com/poe2/Leagues/{league}/Uniques/ByCategory?category={cat}&perPage=250` | 7 проверенных категорий: `armour`, `weapon`, `accessory`, `jewel`, `flask`, `sanctum`, `map` (~510+ уников). **Важно:** использовать именно `api.poe2scout.com`, т.к. `poe2scout.com/api/...` отдаёт HTML! |
| Каталог предметов и уников EN / RU | `GET https://www.pathofexile.com/api/trade2/data/items` и `https://ru.pathofexile.com/api/trade2/data/items` | Строит полный словарь `EN ↔ RU` всех баз, валют и уников любого нового патча |
| Словарь модов и `stat_id` EN / RU | `GET https://www.pathofexile.com/api/trade2/data/stats` и `https://ru.pathofexile.com/api/trade2/data/stats` | Строит `RU-строка мода → stat_id` и `stat_id → RU-название` |
| Живой поиск Trade2 (Прайс-чекер) | `POST https://www.pathofexile.com/api/trade2/search/poe2/{league}` + `GET .../fetch/{ids}?query={qid}&realm=poe2` | Строго `status: "securable"`, с обязательным `RateLimitGuard` (см. `05_MODULE_PRICE_CHECKER.md`) |

**Обязательный заголовок для всех запросов:** `User-Agent: ExileCompanion/1.0 (desktop-poe2-assistant)` + `Accept: application/json`.

---

## 2. Как работает динамическая адаптация под новый патч (`app_schema.json`)

Файл `data/app_schema.json` описывает мета-структуру категорий, API-источников и отображаемых секций UI. При выходе патча 1.1+ с новой лиговой механикой (например, новой категорией камней или новой валютой):
1. Пользователь нажимает **«🔄 Обновить базу»** (или обновляется автоматически при старте, если кэшу > 6 часов).
2. `EconomySyncService`:
   * Подтягивает список новых лиг и предлагает переключиться, если появилась новая challenge-лига.
   * Обновляет `trade2_items_en/ru.json` и `trade2_stats_en/ru.json` — все новые базы, уники и моды мгновенно появляются в поиске баз фильтра и в парсере Прайс-чекера.
   * Скачивает цены всех категорий из `app_schema.json → ninjaCategories[]` и `scoutUniqueCategories[]`.
   * Автоматически пересчитывает список шанс-баз по флагу `IsChanceable == true` из `api.poe2scout.com`.
   * Если в `trade2_items_en.json` появились новые классы/группы предметов, которых нет в `app_schema.json`, они автоматически добавляются в секцию «Новые предметы патча» в UI (и защищаются правилом «Не скрывать неизвестное» в `.filter`).
3. **Офлайн-устойчивость:** если любой из сайтов временно недоступен, используются предыдущие файлы в `data/`, а в шапке появляется жёлтый бейдж с датой кэша (программа полностью работоспособна без интернета).

---

## 3. Точные JSON-схемы конфигов

### 3.1. `data/app_schema.json`
```json
{
  "schemaVersion": 1,
  "ninjaCategories": [
    { "id": "Currency", "ruName": "Валюта", "filterClass": "Stackable Currency" },
    { "id": "Runes", "ruName": "Руны", "filterClass": "Socketable" },
    { "id": "SoulCores", "ruName": "Ядра душ", "filterClass": "Socketable" },
    { "id": "Idols", "ruName": "Идолы", "filterClass": "Socketable" },
    { "id": "Essences", "ruName": "Сущности", "filterClass": "Stackable Currency" },
    { "id": "Ritual", "ruName": "Омены (Ритуал)", "filterClass": "Omen" },
    { "id": "Fragments", "ruName": "Фрагменты и Ключи", "filterClass": "Map Fragments" },
    { "id": "UncutGems", "ruName": "Необработанные камни", "filterClass": "Uncut" },
    { "id": "LineageSupportGems", "ruName": "Родословные камни", "filterClass": "Support Gems" },
    { "id": "Delirium", "ruName": "Делириум", "filterClass": "Stackable Currency" },
    { "id": "Breach", "ruName": "Разлом", "filterClass": "Stackable Currency" },
    { "id": "Abyss", "ruName": "Бездна", "filterClass": "Stackable Currency" },
    { "id": "Expedition", "ruName": "Экспедиция", "filterClass": "Stackable Currency" }
  ],
  "scoutUniqueCategories": ["armour", "weapon", "accessory", "jewel", "flask", "sanctum", "map"],
  "protectedBaseTypes": [
    "Mirror of Kalandra",
    "Hinekora's Lock",
    "Divine Orb",
    "Perfect Jeweller's Orb",
    "Fracturing Orb"
  ]
}
```

### 3.2. `data/user_config.json` (версионированный, изолированный по модулям)
```json
{
  "schemaVersion": 1,
  "general": {
    "league": "Conquerors of Wraeclast",
    "ownAccountName": "ZloyENOT777#0089",
    "poe2Folder": "%USERPROFILE%\\Documents\\My Games\\Path of Exile 2",
    "minimizeToTray": true,
    "startWithWindows": false,
    "autoSyncIntervalHours": 6
  },
  "appearance": {
    "mainTheme": "obsidian-brass",
    "popupSkin": "obsidian-brass",
    "hudTheme": "obsidian-brass",
    "sidebarExpanded": false,
    "windowWidth": 1220,
    "windowHeight": 760
  },
  "enabledModules": {
    "threat": true,
    "autofilter": true,
    "pricechecker": true
  },
  "modules": {
    "threat": {
      "threatEnabled": false, "scanIntervalMs": 500, "pressKey": "w", "pressIntervalMs": 333,
      "threatRadiusMeters": 3, "holdThreatKey": false, "threatHoldDurationSeconds": 2,
      "hpEnabled": true, "hpCheckIntervalMs": 1000, "hpThresholdPercent": 90, "hpKeys": "1", "hpPressIntervalMs": 150,
      "manaEnabled": true, "manaCheckIntervalMs": 1500, "manaThresholdPercent": 55, "manaKeys": "2", "manaPressIntervalMs": 150,
      "toggleHotkey": "Q", "toggleModifiers": 2, "onlyWhenGameActive": true,
      "hudX": 18, "hudY": 150, "hudOpacity": 0.92
    },
    "autofilter": {
      "activeProfile": "t15_strict",
      "activeFilterStyle": "obsidian_brass",
      "outputFileName": "ExileCompanion.filter",
      "soundMode": "random",
      "selectedSoundThemes": ["dota2", "warcraft3", "diablo2", "ru_memes", "casino"],
      "tierSounds": {},
      "soundVolume": 220,
      "fontScaleOffset": 0,
      "keepUnknownNewPatchItems": true
    },
    "pricechecker": {
      "hotkey": "D", "modifiers": 2,
      "openBrowserHotkey": "D", "openBrowserModifiers": 3,
      "fastSaleDiscountPercent": 15,
      "statMinMultiplier": 0.88,
      "autoHideOnMouseLeave": true,
      "pauseThreatWhileOpen": true,
      "excludeOwnAccount": true
    }
  }
}
```

### 3.3. `styles/<id>.json` (визуальный стиль лутфильтра PoE 2)
```json
{
  "id": "obsidian_brass",
  "name": "Обсидиан и Латунь",
  "isBuiltIn": true,
  "tiers": {
    "S+": { "fontSize": 45, "text": [180, 20, 20, 255], "border": [212, 168, 83, 255], "bg": [250, 245, 235, 255], "beam": "Red", "beamTemp": false, "icon": { "size": 0, "color": "Red", "shape": "Star" } },
    "S":  { "fontSize": 42, "text": [255, 232, 163, 255], "border": [212, 168, 83, 255], "bg": [92, 22, 22, 245], "beam": "Yellow", "beamTemp": false, "icon": { "size": 0, "color": "Yellow", "shape": "Star" } },
    "A":  { "fontSize": 38, "text": [234, 228, 215, 255], "border": [212, 168, 83, 235], "bg": [24, 28, 36, 240], "beam": "Orange", "beamTemp": false, "icon": { "size": 1, "color": "Yellow", "shape": "Circle" } },
    "B":  { "fontSize": 34, "text": [220, 215, 200, 255], "border": [110, 96, 72, 220], "bg": [16, 18, 22, 225], "beam": "White", "beamTemp": true, "icon": { "size": 2, "color": "White", "shape": "Circle" } },
    "C":  { "fontSize": 28, "text": [175, 168, 155, 235], "border": [70, 64, 54, 180], "bg": [12, 14, 18, 190], "beam": null, "beamTemp": false, "icon": null }
  }
}
```

### 3.4. `data/offsets.json` (обновляемые оффсеты памяти)
Полностью обратно совместим с `F:\poe2_threat_presser\publish_new\offsets.json`, с единственным расширением:
* Поле `ProcessNames: ["PathOfExileSteam", "PathOfExile"]` (если в импортированном файле только строка `ProcessName`, она автоматически подхватывается как первый элемент списка).
* Поля `_build`, `_updatedAt` для отображения в UI на вкладке «База и Конфиг».
