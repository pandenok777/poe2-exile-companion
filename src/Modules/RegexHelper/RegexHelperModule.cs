using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Modules.RegexHelper;

public sealed record RegexTokenDef(string Id, string Group, string Label, string RuPattern, string EnPattern, string Tip);

public sealed class RegexHelperModule : ICompanionModule
{
    public string Id => "regexhelper";
    public string DisplayName => "Regex-конструктор";
    public string IconId => "regex";
    public int NavOrder => 35;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;

    // 100% проверенные подстроки по официальному RU/EN словарю ru.pathofexile.com/api/trade2/data/stats
    private static readonly RegexTokenDef[] Catalog =
    {
        // === КАМНИ ПУТИ: ОПАСНЫЕ МОДЫ (ИСКЛЮЧИТЬ через !) ===
        new("ws_less_rec",     "ws_bad",  "Меньше скорости восстановления",  "скорость восстановления.*меньше", "less recovery rate",    "Скорость восстановления здоровья и энергощита игроков меньше."),
        new("ws_max_res",      "ws_bad",  "Снижение макс. сопротивлений",    "максимум сопротивлений",          "maximum player res",    "-#% максимум сопротивлений игроков."),
        new("ws_pen",          "ws_bad",  "Пробивание сопротивлений",        "пробивают",                       "penetrates",            "Монстры пробивают стихийные сопротивления."),
        new("ws_temp_chains",  "ws_bad",  "Путы времени (Temporal Chains)",  "путами времени",                  "temporal chains",       "Игроки/область прокляты Путами времени."),
        new("ws_ele_weak",     "ws_bad",  "Уязвимость к стихиям / Слабость", "уязвимостью к стихиям|слабостью", "elemental weakness|enfeeble", "Проклятия Уязвимость к стихиям или Слабость."),
        new("ws_extra_chaos",  "ws_bad",  "Доп. урон хаосом",                "дополнительного урона хаосом",    "extra.*chaos",          "Монстры наносят доп. урон хаосом."),
        new("ws_extra_ele",    "ws_bad",  "Доп. стихийный урон",             "дополнительного урона от",        "extra damage as",       "Монстры наносят доп. урон огнём/холодом/молнией."),
        new("ws_crit",         "ws_bad",  "Крит монстров",                   "шанса критического",              "critical strike",       "Монстры имеют повышение шанса критического удара."),
        new("ws_ground",       "ws_bad",  "Опасная земля (огонь/лёд/шок)",   "участки.*земли",                  "patches of.*ground",    "Участки подожжённой, замёрзшей, заряженной или вытягивающей ману земли."),
        new("ws_less_def",     "ws_bad",  "Меньше брони / уклонения / щита", "меньше брони",                    "less armour",           "На #% меньше брони, уклонения и энергетического щита."),
        new("ws_ailment",      "ws_bad",  "Отравление / кровотечение",       "могут наложить",                  "chance to poison|bleed","Монстры могут наложить отравление или кровотечение при ударе."),

        // === КАМНИ ПУТИ: ВЫГОДНЫЕ МОДЫ (ИСКАТЬ) ===
        new("ws_rarity",       "ws_good", "Редкость находимых предметов",    "редкости находимых|редкость",     "item rarity|rarity of items", "Увеличение редкости находимых на карте предметов."),
        new("ws_pack",         "ws_good", "Размер групп монстров",           "размер групп",                    "pack size",             "Больше монстров в каждой пачке."),
        new("ws_rares",        "ws_good", "Редкие монстры",                  "редких монстров",                 "rare monsters",         "Увеличение количества редких монстров на карте."),
        new("ws_magic",        "ws_good", "Волшебные монстры",               "волшебных монстров",              "magic monsters",        "Увеличение количества волшебных монстров на карте."),
        new("ws_gold",         "ws_good", "Больше золота",                   "золота",                          "gold found",            "Повышенный дроп золота."),
        new("ws_quant",        "ws_good", "Количество предметов",            "количества находимых|количество", "item quantity|quantity of items", "Увеличивает количество выпадающего лута."),
        new("ws_corrupted",    "ws_good", "Осквернённые (Corrupted)",        "осквернено",                      "corrupted",             "Только осквернённые путевые камни."),
        new("ws_delirium",     "ws_good", "С Делириумом (промазанные)",      "делириум",                        "delirious",             "Путевые камни с нанесённым Делириумом."),

        // === ПЛИТКИ ПРЕДТЕЧ (PRECURSOR TABLETS) ===
        new("tb_quant",        "tablet",  "Количество предметов",            "количества находимых|количество", "quantity of items",     "Топовый мод плитки на количество дропа."),
        new("tb_rarity",       "tablet",  "Редкость предметов",              "редкости находимых|редкость",     "rarity of items",       "Редкость предметов на картах."),
        new("tb_pack",         "tablet",  "Размер групп",                    "размер групп",                    "pack size",             "Увеличивает плотность монстров."),
        new("tb_rares",        "tablet",  "Редкие монстры",                  "редких монстров",                 "rare monsters",         "Доп. редкие монстры на картах."),
        new("tb_add_mod",      "tablet",  "+Случайное свойство",             "случайное свойство",              "additional random",     "Карта имеет дополнительное случайное свойство."),
        new("tb_ritual",       "tablet",  "Ритуал / Алтари",                 "ритуал|алтар",                    "ritual",                "Плитки с бонусами Ритуала."),
        new("tb_breach",       "tablet",  "Разлом (Breach)",                 "разлом",                          "breach",                "Плитки на Разломы и осколки."),
        new("tb_delirium",     "tablet",  "Делириум",                        "делириум",                        "delirium",              "Плитки Делириума и симулякров."),
        new("tb_expedition",   "tablet",  "Экспедиция",                      "экспедиц",                        "expedition",            "Плитки Экспедиции и журналов."),
        new("tb_boss",         "tablet",  "Боссы карты",                     "босс",                            "map boss",              "Усиление наград с боссов карт."),

        // === ВЕНДОРЫ И ПРОКАЧКА (VENDOR / STASH) ===
        new("vn_ms",           "vendor",  "Скорость передвижения (ботинки)", "скорости передвижен",             "movement speed",        "Ищет ботинки с MS у торговцев в актах."),
        new("vn_skills",       "vendor",  "+к уровню умений",                "к уровню всех",                   "to level of all",       "Жезлы, посохи, амулеты, шлемы с +к уровню умений."),
        new("vn_res",          "vendor",  "Сопротивления стихиям/хаосу",     "сопротивлен",                     "resi",                  "Любая экипировка с резистами."),
        new("vn_life",         "vendor",  "+к максимуму здоровья",           "максимуму здоров",                "maximum life",          "Вещи со здоровьем."),
        new("vn_es",           "vendor",  "Энергетический щит",              "энергетического щита",            "energy shield",         "Вещи с энергощитом."),
        new("vn_spirit",       "vendor",  "Дух (Spirit)",                    "к духу|дух:",                     "to spirit",             "Нагрудники, амулеты и скипетры с Духом."),
        new("vn_rarity",       "vendor",  "Редкость находимых предметов",    "редкости находимых",              "rarity of items found", "IIR на кольцах, амулетах, шлемах."),
        new("vn_sockets",      "vendor",  "С гнёздами (под разбор/крафт)",   "гнёзд|гнезд",                     "sockets",               "Предметы с гнёздами у вендоров."),
        new("vn_qual",         "vendor",  "С качеством (под разбор)",        "качество:",                       "quality:",              "Предметы с качеством у вендоров.")
    };

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("regex.getConfig", (_, _) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            return Task.FromResult<object?>(new
            {
                config = cfg.DeepClone(),
                catalog = Catalog.Select(t => new
                {
                    id = t.Id,
                    group = t.Group,
                    label = t.Label,
                    ru = t.RuPattern,
                    en = t.EnPattern,
                    tip = t.Tip
                }).ToArray()
            });
        });

        ipc.Register("regex.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("regex.copyToClipboard", (payload, _) =>
        {
            var text = payload?.TryGetProperty("text", out var te) == true ? (te.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(text))
                return Task.FromResult<object?>(new { ok = false, message = "Пустая строка regex." });

            bool copied = SetClipboardSta(text);
            return Task.FromResult<object?>(new
            {
                ok = copied,
                length = text.Length,
                message = copied
                    ? $"Regex скопирован в буфер ({text.Length} симв.) — вставьте Ctrl+V в поиск тайника/вендора!"
                    : "Не удалось записать в буфер обмена."
            });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }
    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();
    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Idle, "RU / EN");
    public void Dispose() { }

    public static bool SetClipboardSta(string text)
    {
        bool ok = false;
        var th = new Thread(() =>
        {
            try { Clipboard.SetText(text); ok = true; } catch { }
        });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        th.Join(1500);
        return ok;
    }
}
