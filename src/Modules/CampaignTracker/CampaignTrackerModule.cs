using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Modules.RegexHelper;
using ExileCompanion.Modules.Threat;
using ExileCompanion.UI;

namespace ExileCompanion.Modules.CampaignTracker;

public sealed record CampaignStepDef(
    string Id,
    int Act,
    int Order,
    string Title,
    string ZoneName,
    string[] ZoneCodes,
    string LayoutHint,
    string? PermanentBonus,
    bool IsOptional);

public sealed class CampaignProgressStore
{
    public int CurrentAct { get; set; } = 1;
    public string CurrentStepId { get; set; } = "";
    public string CurrentZone { get; set; } = "Ожидание входа в локацию кампании";
    public int CurrentZoneLevel { get; set; }
    public string CurrentLayoutHint { get; set; } = "";
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public HashSet<string> CompletedStepIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CampaignTrackerModule : ICompanionModule
{
    public string Id => "campaign";
    public string DisplayName => "Трекер кампании";
    public string IconId => "compass";
    public int NavOrder => 50;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private static readonly Regex RxGenArea = new(
        @"Generating level (\d+) area ""([^""]+)"" with seed (\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Полная база Актов 1–3 (Норма) + Актов 4–6 (Жестокий / Cruel 1–3) со всеми постоянными бонусами и Layout Hints
    private static readonly CampaignStepDef[] Steps =
    {
        // === АКТ 1 ===
        new("a1_clearfell", 1, 1, "Убить Бейру в Заснеженном лесу", "Заснеженный лес (Clearfell)", new[] { "G1_2", "Clearfell" }, "Держитесь севера — Бейра всегда на открытой поляне наверху.", "+10% сопр. холоду", true),
        new("a1_mud",       1, 2, "Найти Прогнившую чащу и убить Пожирателя", "Грязевые норы (Mud Burrow)", new[] { "G1_3", "MudBurrow" }, "Идите вдоль стен по часовой стрелке к логову.", null, false),
        new("a1_grelwood",  1, 3, "Найти Дерево душ и Котел ведьмы", "Мрачный лес (Grelwood)", new[] { "G1_4", "Grelwood" }, "Дерево душ обычно в центре карты, выходы по краям.", null, false),
        new("a1_redvale",   1, 4, "Убить Короля в туманах / Взять Рунные знаки", "Красная долина (Red Vale)", new[] { "G1_5", "RedVale" }, "3 алтаря всегда расположены треугольником по периметру.", null, false),
        new("a1_grim",      1, 5, "Убить Врача-палача (Краубелла) в Мрачном сплетении", "Мрачное сплетение (Grim Tangle)", new[] { "G1_6", "GrimTangle" }, "Следуйте по дорожке с корнями прямо к арене.", null, false),
        new("a1_cemetery",  1, 6, "Кладбище Вечных — 2 склепа (Дравен и Асиния)", "Кладбище Вечных (Cemetery)", new[] { "G1_7", "Cemetery" }, "2 склепа почти всегда в противоположных углах, мавзолей по центру.", null, false),
        new("a1_hunting",   1, 7, "Убить Воронку (Crowbell) в Охотничьих угодьях", "Охотничьи угодья (Hunting Grounds)", new[] { "G1_8", "HuntingGrounds" }, "Ищите арену с колоколом; выход к Фрейторну по краю.", "+2 очка умений", true),
        new("a1_freythorn", 1, 8, "Ритуалы Фрейторна — убить Короля в туманах", "Фрейторн (Freythorn)", new[] { "G1_9", "Freythorn" }, "Очистите 3 алтаря, затем появится арена Короля.", "+30 к Духу", true),
        new("a1_ogham_farm",1, 9, "Усадьба Огхэма — найти Лютню Уны", "Усадьба Огхэма (Ogham Farmlands)", new[] { "G1_11", "Farmlands" }, "Лютня лежит в домике-хижине у края поля.", "+2 очка умений", true),
        new("a1_ogham_manor",1,10,"Поместье Огхэма — убить Кандлемасса и Графа Жеонора", "Поместье Огхэма (Ogham Manor)", new[] { "G1_13", "OghamManor" }, "Кандлемасс на 1 этаже в часовне; спуск вниз ведёт к Графу.", "+20 к макс. здоровью", false),

        // === АКТ 2 ===
        new("a2_keth",      2, 1, "Кет — убить Кабалу (Задушительницу)", "Кет (Keth)", new[] { "G2_3", "Keth" }, "Кабала в круглой яме-арене; ищите яд-реликт с мобов.", "+2 очка умений", true),
        new("a2_sekhemas",  2, 2, "Испытание Сехем (1-е Возвышение)", "Испытание Сехем (Trial of Sekhemas)", new[] { "TrialOfTheSekhemas", "Sanctum" }, "Выбирайте комнаты с ключами и фонтанами чести, избегайте -40% защиты.", "1-е Возвышение (2 очка)", true),
        new("a2_valley",    2, 3, "Долина Титанов — выбор реликвии на алтаре", "Долина Титанов (Valley of the Titans)", new[] { "G2_4", "ValleyOfTheTitans" }, "Алтарь реликвий рядом с телепортом.", "+30% к оберегам / фласкам", true),
        new("a2_deshar",    2, 4, "Дешар — найти Письмо павшего (Окончательное письмо)", "Дешар (Deshar)", new[] { "G2_8", "Deshar" }, "Труп с письмом лежит в тупиковой комнате в глубине.", "+2 очка умений", true),
        new("a2_spires",    2, 5, "Шпили Дешара — Сёстры Гарухан", "Шпили Дешара (Spires of Deshar)", new[] { "G2_9", "Spires" }, "Святилище Сестёр на возвышенности, спуститесь по лестницам к боссу.", "+10% сопр. молнии", true),
        new("a2_dreadnought",2,6, "Дредноут — убить Джаманру (босс Акта 2)", "Дредноут (Dreadnought)", new[] { "G2_13", "Dreadnought" }, "Линейная зона по мостам — бегите вперёд до арены.", "Переход в Акт 3", false),

        // === АКТ 3 ===
        new("a3_sandswept", 3, 1, "Занесённые песком топи — лагерь Орока", "Топи (Sandswept Marsh)", new[] { "G3_1", "Sandswept" }, "Держитесь берега/краёв до входа в Зиккурат.", null, false),
        new("a3_jungle",    3, 2, "Руины джунглей — убить Могучую Серебряную (Гориллу)", "Руины джунглей (Jungle Ruins)", new[] { "G3_2", "JungleRuins" }, "Горилла в круглой заросшей арене у телепорта.", "+2 очка умений", true),
        new("a3_venom",     3, 3, "Склеп Ядов — выбор Настойки Серви", "Склеп Ядов (Venom Crypts)", new[] { "G3_3", "VenomCrypts" }, "Труп с флаконом в тупике; сдайте Серви в городе (навсегда!).", "Настойка (+25% Stun / Ailment / Mana)", true),
        new("a3_azaks",     3, 4, "Болото Азака — убить Игнагдук (Болотную ведьму)", "Болото Азака (Azak Bog)", new[] { "G3_4", "AzakBog" }, "Костры-факелы ведут прямо к арене Игнагдук.", "+30 к Духу", true),
        new("a3_jiquani",   3, 5, "Машинариум Джикуани — убить Блэкджоу", "Машинариум (Jiquani's Machinarium)", new[] { "G3_6", "Machinarium" }, "Сначала соберите 2 малых ядра души, Блэкджоу за боковой дверью.", "+10% сопр. огню", true),
        new("a3_chaos",     3, 6, "Храм Хаоса (2-е Возвышение)", "Храм Хаоса (Temple of Chaos)", new[] { "Ultimatum", "ChaosTrial" }, "Берите проклятия без снижения урона/защиты.", "2-е Возвышение (2 очка)", true),
        new("a3_aggorat",   3, 7, "Аггорат — Сердце жертвоприношения на алтаре", "Аггорат (Aggorat)", new[] { "G3_12", "Aggorat" }, "Выбейте Сердце с мобов, положите на алтарь и проткните кинжалом.", "+2 очка умений", true),
        new("a3_doryani",   3, 8, "Чёрные чертоги — убить Дориани (босс Акта 3)", "Чёрные чертоги (Black Chambers)", new[] { "G3_14", "BlackChambers" }, "Идите к центральной арене Дориани.", "Переход в Жестокий Акт 1", false),

        // === АКТ 4–6 (ЖЕСТОКИЙ / CRUEL) ===
        new("c1_clearfell", 4, 1, "[Жест. А1] Бейра в Заснеженном лесу", "Заснеженный лес (Жестокий)", new[] { "C1_2", "G1_2_C" }, "Север карты — быстрый бонус на сопротивление.", "+10% сопр. холоду", true),
        new("c1_hunting",   4, 2, "[Жест. А1] Воронка в Охотничьих угодьях", "Охотничьи угодья (Жестокий)", new[] { "C1_8", "G1_8_C" }, "Арена с колоколом.", "+2 очка умений", true),
        new("c1_ogham",     4, 3, "[Жест. А1] Лютня Уны + Кандлемасс + Граф", "Усадьба / Поместье (Жестокий)", new[] { "C1_11", "C1_13" }, "Лютня в домике, Кандлемасс на 1 этаже поместья.", "+2 очка + 8% макс. HP", false),

        new("c2_keth",      5, 1, "[Жест. А2] Кабала в Кете + Письмо в Дешаре", "Кет / Дешар (Жестокий)", new[] { "C2_3", "C2_8" }, "Быстрый забег за 4 очками умений.", "+4 очка умений", true),
        new("c2_spires",    5, 2, "[Жест. А2] Сёстры Гарухан + Джаманра", "Шпили / Дредноут (Жестокий)", new[] { "C2_9", "C2_13" }, "Святилище Сестёр → Дредноут.", "+10% сопр. молнии", false),

        new("c3_bonuses",   6, 1, "[Жест. А3] Горилла + Настойка Серви + Игнагдук", "Джунгли / Яды / Болото (Жестокий)", new[] { "C3_2", "C3_3", "C3_4" }, "Соберите +2 очка, +40 духа и +10% сопр. хаосу/статам.", "+2 очка + 40 Духа + Настойка", true),
        new("c3_finish",    6, 2, "[Жест. А3] Блэкджоу + Сердце Аггората + Дориани", "Машинариум / Аггорат / Чертоги", new[] { "C3_6", "C3_12", "C3_14" }, "Финал кампании → открытие Атласа и эндгейма!", "+10% огню + 2 очка → Атлас", false)
    };

    private ModuleContext _ctx = null!;
    private CampaignOverlayForm? _overlay;
    private string _progressPath = "";
    private CampaignProgressStore _store = new();
    private long _logOffset = -1;
    private string _trackedLogPath = "";
    private bool _pinnedPreview;
    private System.Threading.Timer? _pollTimer;
    private readonly object _lock = new();

    public void AttachOverlay(CampaignOverlayForm overlay)
    {
        _overlay = overlay;
        _overlay.OnPositionChanged += (x, y) =>
        {
            if (_ctx is null) return;
            var cfg = _ctx.Config.GetModuleSection(Id);
            cfg["overlayX"] = x;
            cfg["overlayY"] = y;
            _ctx.Config.Save();
        };
    }

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _progressPath = Path.Combine(ctx.Config.DataDir, "campaign_progress.json");
        LoadProgress();

        var cfg = _ctx.Config.GetModuleSection(Id);
        if (cfg["enabled"] is null)
        {
            cfg["enabled"] = false; // Выключен по умолчанию, чтобы не мешать на эндгейме
            cfg["showOverlay"] = true;
            cfg["onlyWhenPoeActive"] = true;
            cfg["hideCompleted"] = true;
            cfg["onlyPermanentBonuses"] = false;
            cfg["overlayOpacity"] = 0.88;
            _ctx.Config.Save();
        }

        _pollTimer = new System.Threading.Timer(_ => PollTickSafe(), null, 2500, 1500);
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("campaign.getState", (_, _) =>
        {
            lock (_lock)
            {
                return Task.FromResult<object?>(BuildStateLocked());
            }
        });

        ipc.Register("campaign.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            RefreshOverlay();
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("campaign.toggleStep", (payload, _) =>
        {
            var stepId = payload?.TryGetProperty("stepId", out var sEl) == true ? (sEl.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(stepId)) return Task.FromResult<object?>(new { ok = false });

            lock (_lock)
            {
                if (_store.CompletedStepIds.Contains(stepId)) _store.CompletedStepIds.Remove(stepId);
                else _store.CompletedStepIds.Add(stepId);
                SaveProgressLocked();
            }
            RefreshOverlay();
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("campaign.setAct", (payload, _) =>
        {
            int act = payload?.TryGetProperty("act", out var aEl) == true ? Math.Clamp(aEl.GetInt32(), 1, 6) : 1;
            lock (_lock)
            {
                _store.CurrentAct = act;
                SaveProgressLocked();
            }
            RefreshOverlay();
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("campaign.resetProgress", (_, _) =>
        {
            lock (_lock)
            {
                _store = new CampaignProgressStore();
                SaveProgressLocked();
            }
            RefreshOverlay();
            return Task.FromResult<object?>(new { ok = true, message = "Прогресс кампании сброшен (новый персонаж)." });
        });

        ipc.Register("campaign.copyVendorRegex", (_, _) =>
        {
            // Готовый короткий RU vendor regex для прокачки в актах
            const string vendorRu = "\"скорость передвижен|к уровню всех|сопротивлен|гнёзд|гнезд\"";
            bool ok = RegexHelperModule.SetClipboardSta(vendorRu);
            return Task.FromResult<object?>(new
            {
                ok,
                regex = vendorRu,
                message = ok ? "Vendor Regex для актов скопирован! Вставьте Ctrl+V у торговца." : "Не удалось скопировать."
            });
        });

        ipc.Register("campaign.toggleOverlayPreview", (_, _) =>
        {
            _pinnedPreview = !_pinnedPreview;
            RefreshOverlay();
            return Task.FromResult<object?>(new { ok = true, preview = _pinnedPreview });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }
    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus()
    {
        if (!IsEnabled()) return new(ModuleHealthState.Idle, "Выкл");
        lock (_lock)
        {
            return new(ModuleHealthState.Active, $"Акт {_store.CurrentAct} ({_store.CompletedStepIds.Count}/{Steps.Length})");
        }
    }

    public void Dispose() => _pollTimer?.Dispose();

    private bool IsEnabled() => _ctx.Config.GetModuleSection(Id)["enabled"]?.GetValue<bool>() ?? false;

    private string? FindClientLogPath()
    {
        var gameDir = _ctx.Config.GetModuleSection("gametweaks")["poe2GameDir"]?.GetValue<string>() ?? "";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            candidates.Add(Path.Combine(gameDir, "logs", "LatestClient.txt"));
            candidates.Add(Path.Combine(gameDir, "logs", "Client.txt"));
        }
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2\logs\LatestClient.txt");
        candidates.Add(@"D:\SteamLibrary\steamapps\common\Path of Exile 2\logs\LatestClient.txt");
        return candidates.FirstOrDefault(File.Exists);
    }

    private void PollTickSafe()
    {
        if (!IsEnabled())
        {
            if (!_pinnedPreview) _overlay?.HideOverlay();
            return;
        }

        try
        {
            var path = FindClientLogPath();
            if (!string.IsNullOrEmpty(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (!path.Equals(_trackedLogPath, StringComparison.OrdinalIgnoreCase) || _logOffset < 0 || fs.Length < _logOffset)
                {
                    _trackedLogPath = path;
                    // При первом подключении читаем последние ~64 КБ лога, чтобы сразу подхватить текущую зону и уже пройденные шаги сессии!
                    long startPos = Math.Max(0, fs.Length - 65536);
                    fs.Seek(startPos, SeekOrigin.Begin);
                    using var srInit = new StreamReader(fs, System.Text.Encoding.UTF8, true, 4096, leaveOpen: true);
                    if (startPos > 0) srInit.ReadLine(); // пропустить обрезанную первую строку
                    var initLines = new List<string>();
                    while (!srInit.EndOfStream)
                    {
                        var l = srInit.ReadLine();
                        if (l is not null) initLines.Add(l);
                    }
                    _logOffset = fs.Position;
                    lock (_lock)
                    {
                        bool changed = false;
                        foreach (var l in initLines)
                            if (ProcessCampaignLogLineLocked(l)) changed = true;
                        if (changed) SaveProgressLocked();
                    }
                }
                else if (fs.Length > _logOffset)
                {
                    fs.Seek(_logOffset, SeekOrigin.Begin);
                    using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, true, 4096, leaveOpen: true);
                    var lines = new List<string>();
                    while (!sr.EndOfStream)
                    {
                        var l = sr.ReadLine();
                        if (l is not null) lines.Add(l);
                    }
                    _logOffset = fs.Position;

                    lock (_lock)
                    {
                        bool changed = false;
                        foreach (var l in lines)
                        {
                            if (ProcessCampaignLogLineLocked(l)) changed = true;
                        }
                        if (changed) SaveProgressLocked();
                    }
                }
            }
        }
        catch { }

        RefreshOverlay();
    }

    private bool ProcessCampaignLogLineLocked(string line)
    {
        bool changed = false;

        // 1. Авто-отметка при получении наград квестов в системном чате
        if (!line.Contains("] $") && !line.Contains("] #"))
        {
            if (line.Contains("очко пассивных", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("очка пассивных", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("passive skill point", StringComparison.OrdinalIgnoreCase))
            {
                // Отмечаем ближайший невыполненный шаг с бонусом очков умений в текущем акте
                var hit = Steps.FirstOrDefault(s => s.Act == _store.CurrentAct && !_store.CompletedStepIds.Contains(s.Id) &&
                    (s.PermanentBonus?.Contains("очк", StringComparison.OrdinalIgnoreCase) ?? false));
                if (hit is not null) { _store.CompletedStepIds.Add(hit.Id); changed = true; }
            }
            if (line.Contains("к Духу", StringComparison.OrdinalIgnoreCase) || line.Contains("maximum Spirit", StringComparison.OrdinalIgnoreCase))
            {
                var hit = Steps.FirstOrDefault(s => s.Act == _store.CurrentAct && !_store.CompletedStepIds.Contains(s.Id) &&
                    (s.PermanentBonus?.Contains("Дух", StringComparison.OrdinalIgnoreCase) ?? false));
                if (hit is not null) { _store.CompletedStepIds.Add(hit.Id); changed = true; }
            }
        }

        // 2. Авто-определение зоны и авто-закрытие предыдущей пройденной зоны + предыдущих обязательных шагов
        var m = RxGenArea.Match(line);
        if (!m.Success) return changed;

        int zoneLvl = int.TryParse(m.Groups[1].Value, out var lv) ? lv : 0;
        string area = m.Groups[2].Value;
        var matchedStep = Steps.FirstOrDefault(s =>
            s.ZoneCodes.Any(zc => area.Contains(zc, StringComparison.OrdinalIgnoreCase)));

        if (matchedStep is not null)
        {
            // Если игрок перешёл из другой зоны кампании в новую — автоматически считаем предыдущую зону пройденной!
            if (!string.IsNullOrEmpty(_store.CurrentStepId) && _store.CurrentStepId != matchedStep.Id)
                _store.CompletedStepIds.Add(_store.CurrentStepId);

            _store.CurrentAct = matchedStep.Act;
            _store.CurrentStepId = matchedStep.Id;
            _store.CurrentZone = matchedStep.ZoneName;
            _store.CurrentZoneLevel = zoneLvl;
            _store.CurrentLayoutHint = matchedStep.LayoutHint;

            // Автоматически закрываем все более ранние шаги этого и прошлых актов
            foreach (var prev in Steps.Where(s => s.Act < matchedStep.Act || (s.Act == matchedStep.Act && s.Order < matchedStep.Order)))
                _store.CompletedStepIds.Add(prev.Id);

            changed = true;
        }
        return changed;
    }

    private void RefreshOverlay()
    {
        if (_overlay is null) return;
        var cfg = _ctx.Config.GetModuleSection(Id);
        bool enabled = IsEnabled();
        bool showOverlay = cfg["showOverlay"]?.GetValue<bool>() ?? true;
        bool onlyPoe = cfg["onlyWhenPoeActive"]?.GetValue<bool>() ?? true;
        bool onlyBonuses = cfg["onlyPermanentBonuses"]?.GetValue<bool>() ?? false;
        double opacity = cfg["overlayOpacity"]?.GetValue<double>() ?? 0.88;

        bool poeFg = Win32Input.IsPoe2Foreground(new[] { "PathOfExileSteam", "PathOfExile" }, out _);
        bool shouldShow = _pinnedPreview || (enabled && showOverlay && (!onlyPoe || poeFg));

        if (!shouldShow)
        {
            _overlay.HideOverlay();
            return;
        }

        CampaignOverlayModel model;
        lock (_lock)
        {
            var actSteps = Steps.Where(s => s.Act == _store.CurrentAct).ToList();
            var remaining = actSteps
                .Where(s => !_store.CompletedStepIds.Contains(s.Id))
                .Where(s => !onlyBonuses || !string.IsNullOrEmpty(s.PermanentBonus))
                .Select(s => string.IsNullOrEmpty(s.PermanentBonus) ? s.Title : $"{s.Title} [{s.PermanentBonus}]")
                .Take(5)
                .ToList();

            if (remaining.Count == 0)
                remaining.Add("Все актуальные шаги этого акта выполнены!");

            var elapsed = DateTime.UtcNow - _store.StartedAtUtc;
            string timer = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
            string actTitle = _store.CurrentAct <= 3 ? $"АКТ {_store.CurrentAct} (Норма)" : $"АКТ {_store.CurrentAct - 3} (Жестокий)";
            int doneInAct = actSteps.Count(s => _store.CompletedStepIds.Contains(s.Id));

            model = new CampaignOverlayModel(
                actTitle,
                _store.CurrentZone,
                _store.CurrentLayoutHint,
                timer,
                $"{doneInAct}/{actSteps.Count}",
                remaining);
        }

        _overlay.UpdateModel(model, opacity, show: true);
    }

    private object BuildStateLocked()
    {
        var elapsed = DateTime.UtcNow - _store.StartedAtUtc;
        var allBonuses = Steps.Where(s => !string.IsNullOrEmpty(s.PermanentBonus)).ToList();
        var curStep = Steps.FirstOrDefault(s => s.Id == _store.CurrentStepId)
            ?? Steps.FirstOrDefault(s => s.Act == _store.CurrentAct && !_store.CompletedStepIds.Contains(s.Id));
        var nextStep = curStep is not null
            ? Steps.FirstOrDefault(s => (s.Act == curStep.Act && s.Order > curStep.Order) || s.Act == curStep.Act + 1)
            : null;
        return new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            enabled = IsEnabled(),
            preview = _pinnedPreview,
            currentAct = _store.CurrentAct,
            currentStepId = _store.CurrentStepId,
            currentZone = _store.CurrentZone,
            currentZoneLevel = _store.CurrentZoneLevel,
            currentLayoutHint = _store.CurrentLayoutHint,
            currentGoal = curStep?.Title ?? "",
            currentBonus = curStep?.PermanentBonus ?? "",
            nextGoal = nextStep is not null ? $"{nextStep.ZoneName} — {nextStep.Title}" : "Эндгейм / Атлас",
            timerText = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}",
            completedCount = _store.CompletedStepIds.Count,
            totalCount = Steps.Length,
            bonusesDone = allBonuses.Count(s => _store.CompletedStepIds.Contains(s.Id)),
            bonusesTotal = allBonuses.Count,
            steps = Steps.Select(s => new
            {
                id = s.Id,
                act = s.Act,
                order = s.Order,
                title = s.Title,
                zone = s.ZoneName,
                hint = s.LayoutHint,
                bonus = s.PermanentBonus ?? "",
                optional = s.IsOptional,
                isCurrent = s.Id == _store.CurrentStepId,
                done = _store.CompletedStepIds.Contains(s.Id)
            }).ToArray()
        };
    }

    private void LoadProgress()
    {
        try
        {
            if (File.Exists(_progressPath))
            {
                var p = JsonSerializer.Deserialize<CampaignProgressStore>(File.ReadAllText(_progressPath), ConfigStore.JsonOpts);
                if (p is not null) _store = p;
            }
        }
        catch { _store = new CampaignProgressStore(); }
    }

    private void SaveProgressLocked()
    {
        try { File.WriteAllText(_progressPath, JsonSerializer.Serialize(_store, ConfigStore.JsonOpts)); } catch { }
    }
}
