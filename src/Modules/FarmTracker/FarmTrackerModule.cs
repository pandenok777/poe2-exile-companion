using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Modules.FarmTracker;

public sealed class FarmMapRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string MapCode { get; set; } = "";
    public string MapName { get; set; } = "";
    public string Seed { get; set; } = "";
    public int AreaLevel { get; set; }
    public int Tier { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAtUtc { get; set; }
    public double ActiveSeconds { get; set; }
    public double HideoutSecondsBefore { get; set; }
    public int Deaths { get; set; }
    public List<string> Activities { get; set; } = new();
    public List<string> TabletsUsed { get; set; } = new();
    public double CostDiv { get; set; }
    public double RevenueDiv { get; set; }
    public List<string> LootNotes { get; set; } = new();
    public double ProfitDiv => Math.Round(RevenueDiv - CostDiv, 3);
}

public sealed class FarmStatsStore
{
    public List<FarmMapRun> Runs { get; set; } = new();
    public double TotalHideoutSeconds { get; set; }
}

public sealed class FarmTrackerModule : ICompanionModule
{
    public string Id => "farmtracker";
    public string DisplayName => "Трекер фарма";
    public string IconId => "chart";
    public int NavOrder => 48;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private static readonly Regex RxGenArea = new(
        @"Generating level (\d+) area ""([^""]+)"" with seed (\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] AllActivities =
    {
        "Ритуал", "Разлом", "Делириум", "Экспедиция", "Бездна", "Босс", "Башня", "Сехемы", "Ультиматум"
    };

    private ModuleContext _ctx = null!;
    private string _statsPath = "";
    private FarmStatsStore _store = new();
    private FarmMapRun? _currentRun;
    private bool _inHideout = true;
    private DateTime _stateSinceUtc = DateTime.UtcNow;
    private long _logOffset = -1;
    private string _trackedLogPath = "";
    private string _lastPricedItem = "";
    private double _lastPricedDiv;
    private System.Threading.Timer? _pollTimer;
    private readonly object _lock = new();

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _statsPath = Path.Combine(ctx.Config.DataDir, "farm_stats.json");
        LoadStats();

        var cfg = _ctx.Config.GetModuleSection(Id);
        if (cfg["enabled"] is null)
        {
            cfg["enabled"] = true;
            cfg["defaultCostChaos"] = 10.0;
            cfg["defaultTablets"] = new JsonArray();
            _ctx.Config.Save();
        }

        // Авто-детект Ритуала от AltarScanner (даже если не было плиток на Ритуал!)
        _ctx.Events.Subscribe<AltarDetectedEvent>(_ =>
        {
            lock (_lock)
            {
                if (!IsTrackingEnabled() || _currentRun is null) return;
                AddActivityLocked(_currentRun, "Ритуал");
            }
        });

        // Запоминаем последний проверенный предмет из PriceChecker для добавления в лут в 1 клик
        _ctx.Events.Subscribe<PriceCheckedEvent>(ev =>
        {
            lock (_lock)
            {
                if (ev.EstimatedDiv > 0)
                {
                    _lastPricedItem = ev.ItemName;
                    _lastPricedDiv = ev.EstimatedDiv;
                }
            }
        });

        _pollTimer = new System.Threading.Timer(_ => PollClientLogSafe(), null, 2000, 1500);
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("farm.getState", (_, _) =>
        {
            lock (_lock)
            {
                return Task.FromResult<object?>(BuildStateSnapshotLocked());
            }
        });

        ipc.Register("farm.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("farm.logLoot", (payload, _) =>
        {
            if (!payload.HasValue) return Task.FromResult<object?>(new { ok = false, message = "Нет данных" });
            double amount = payload.Value.TryGetProperty("amount", out var aEl) ? aEl.GetDouble() : 0;
            string cur = payload.Value.TryGetProperty("currency", out var cEl) ? (cEl.GetString() ?? "div") : "div";
            string note = payload.Value.TryGetProperty("note", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
            bool isCost = payload.Value.TryGetProperty("isCost", out var icEl) && icEl.GetBoolean();
            string runId = payload.Value.TryGetProperty("runId", out var rEl) ? (rEl.GetString() ?? "") : "";

            double divVal = ConvertToDiv(amount, cur);
            if (divVal <= 0) return Task.FromResult<object?>(new { ok = false, message = "Укажите сумму > 0" });

            lock (_lock)
            {
                FarmMapRun? target = null;
                if (!string.IsNullOrEmpty(runId))
                    target = _store.Runs.FirstOrDefault(r => r.Id == runId) ?? (_currentRun?.Id == runId ? _currentRun : null);
                else
                    target = _currentRun ?? _store.Runs.FirstOrDefault();

                if (target is null)
                {
                    target = new FarmMapRun
                    {
                        MapCode = "ManualSession",
                        MapName = "Ручная запись фарма",
                        Tier = 15,
                        AreaLevel = 79,
                        ActiveSeconds = 180,
                        EndedAtUtc = DateTime.UtcNow
                    };
                    _store.Runs.Insert(0, target);
                }

                if (isCost) target.CostDiv = Math.Round(target.CostDiv + divVal, 3);
                else
                {
                    target.RevenueDiv = Math.Round(target.RevenueDiv + divVal, 3);
                    var lbl = string.IsNullOrEmpty(note) ? $"+{amount:0.##} {cur}" : $"{note} (+{amount:0.##} {cur})";
                    target.LootNotes.Add(lbl);
                }
                SaveStatsLocked();
                return Task.FromResult<object?>(new { ok = true, message = isCost ? $"Записан расход: {amount:0.##} {cur}" : $"Записан лут: +{amount:0.##} {cur} в «{target.MapName}»" });
            }
        });

        ipc.Register("farm.toggleActivity", (payload, _) =>
        {
            var act = payload?.TryGetProperty("activity", out var aEl) == true ? (aEl.GetString() ?? "") : "";
            var runId = payload?.TryGetProperty("runId", out var rEl) == true ? (rEl.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(act)) return Task.FromResult<object?>(new { ok = false });

            lock (_lock)
            {
                var target = !string.IsNullOrEmpty(runId)
                    ? (_store.Runs.FirstOrDefault(r => r.Id == runId) ?? (_currentRun?.Id == runId ? _currentRun : null))
                    : (_currentRun ?? _store.Runs.FirstOrDefault());
                if (target is null) return Task.FromResult<object?>(new { ok = false, message = "Нет активной или последней карты" });

                if (target.Activities.Contains(act, StringComparer.OrdinalIgnoreCase))
                    target.Activities.RemoveAll(x => x.Equals(act, StringComparison.OrdinalIgnoreCase));
                else
                    target.Activities.Add(act);

                SaveStatsLocked();
                return Task.FromResult<object?>(new { ok = true });
            }
        });

        ipc.Register("farm.finishCurrentMap", (_, _) =>
        {
            lock (_lock)
            {
                if (_currentRun is null)
                    return Task.FromResult<object?>(new { ok = false, message = "Сейчас нет активной карты." });
                FinalizeCurrentRunLocked();
                SaveStatsLocked();
                return Task.FromResult<object?>(new { ok = true, message = "Карта завершена и сохранена в статистику." });
            }
        });

        ipc.Register("farm.resetStats", (_, _) =>
        {
            lock (_lock)
            {
                _store = new FarmStatsStore();
                _currentRun = null;
                SaveStatsLocked();
            }
            return Task.FromResult<object?>(new { ok = true, message = "Статистика фарма полностью сброшена." });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }
    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus()
    {
        if (!IsTrackingEnabled()) return new(ModuleHealthState.Idle, "Выкл");
        lock (_lock)
        {
            if (_currentRun is not null)
                return new(ModuleHealthState.Active, $"T{_currentRun.Tier} · {_currentRun.MapName}");
            return new(ModuleHealthState.Active, $"Карт: {_store.Runs.Count}");
        }
    }

    public void Dispose() => _pollTimer?.Dispose();

    private bool IsTrackingEnabled() =>
        _ctx.Config.GetModuleSection(Id)["enabled"]?.GetValue<bool>() ?? true;

    private double ConvertToDiv(double amount, string cur)
    {
        var eco = _ctx.Economy.Current;
        return cur.ToLowerInvariant() switch
        {
            "div" => amount,
            "c" => amount / Math.Max(1.0, eco.DivineToChaos),
            "ex" => amount / Math.Max(1.0, eco.DivineToExalted),
            _ => amount
        };
    }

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
        candidates.Add(@"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\logs\LatestClient.txt");
        return candidates.FirstOrDefault(File.Exists);
    }

    private void PollClientLogSafe()
    {
        if (!IsTrackingEnabled()) return;
        try
        {
            var path = FindClientLogPath();
            if (string.IsNullOrEmpty(path)) return;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!path.Equals(_trackedLogPath, StringComparison.OrdinalIgnoreCase) || _logOffset < 0 || fs.Length < _logOffset)
            {
                _trackedLogPath = path;
                // При первом старте встаём в конец лога (не перечитываем старую историю за прошлые дни)
                _logOffset = fs.Length;
                return;
            }
            if (fs.Length == _logOffset) return;

            fs.Seek(_logOffset, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, true, 4096, leaveOpen: true);
            var lines = new List<string>();
            while (!sr.EndOfStream)
            {
                var line = sr.ReadLine();
                if (line is not null) lines.Add(line);
            }
            _logOffset = fs.Position;

            if (lines.Count == 0) return;
            lock (_lock)
            {
                foreach (var line in lines) ProcessLogLineLocked(line);
            }
        }
        catch { }
    }

    private void ProcessLogLineLocked(string line)
    {
        var now = DateTime.UtcNow;

        // 1. Смерть персонажа
        if (_currentRun is not null &&
            (line.Contains("был убит", StringComparison.OrdinalIgnoreCase) ||
             line.Contains("была убита", StringComparison.OrdinalIgnoreCase) ||
             line.Contains("has been slain", StringComparison.OrdinalIgnoreCase)))
        {
            // Игнорируем глобальный/торговый чат ($ / #)
            if (!line.Contains("] $") && !line.Contains("] #"))
            {
                _currentRun.Deaths++;
                SaveStatsLocked();
            }
            return;
        }

        // 2. Генерация/вход в область
        var m = RxGenArea.Match(line);
        if (!m.Success) return;

        int lvl = int.TryParse(m.Groups[1].Value, out var lv) ? lv : 65;
        string area = m.Groups[2].Value;
        string seed = m.Groups[3].Value;

        double elapsed = Math.Clamp((now - _stateSinceUtc).TotalSeconds, 0, 3600);
        if (_inHideout) _store.TotalHideoutSeconds += elapsed;
        else if (_currentRun is not null) _currentRun.ActiveSeconds += elapsed;
        _stateSinceUtc = now;

        // Убежище / Город
        if (area.StartsWith("Hideout", StringComparison.OrdinalIgnoreCase) ||
            area.Contains("Town", StringComparison.OrdinalIgnoreCase) ||
            area.Contains("Refuge", StringComparison.OrdinalIgnoreCase))
        {
            _inHideout = true;
            SaveStatsLocked();
            return;
        }

        // Суб-зоны механик внутри карты (например Abyss_Depths3 во время MapMausoleum!)
        string? subActivity = DetectSubZoneActivity(area);
        if (subActivity is not null && _currentRun is not null &&
            !area.StartsWith("Map", StringComparison.OrdinalIgnoreCase))
        {
            _inHideout = false;
            AddActivityLocked(_currentRun, subActivity);
            SaveStatsLocked();
            return;
        }

        // Это карта Атласа (или отдельная эндгейм-активность с уровнем >= 65)
        if (area.StartsWith("Map", StringComparison.OrdinalIgnoreCase) || subActivity is not null)
        {
            _inHideout = false;
            // Возврат в ту же самую карту (тот же seed) — продолжаем!
            if (_currentRun is not null && _currentRun.Seed == seed && _currentRun.MapCode == area)
                return;

            // Закрываем предыдущую карту и начинаем новую
            if (_currentRun is not null) FinalizeCurrentRunLocked();

            var cfg = _ctx.Config.GetModuleSection(Id);
            double defaultCostChaos = cfg["defaultCostChaos"]?.GetValue<double>() ?? 10.0;
            var defTablets = cfg["defaultTablets"]?.AsArray()
                .Select(x => x?.GetValue<string>() ?? "")
                .Where(x => x.Length > 0).ToList() ?? new List<string>();

            var run = new FarmMapRun
            {
                MapCode = area,
                MapName = FormatMapName(area),
                Seed = seed,
                AreaLevel = lvl,
                Tier = Math.Clamp(lvl - 64, 1, 16),
                StartedAtUtc = now,
                CostDiv = Math.Round(ConvertToDiv(defaultCostChaos, "c"), 3),
                TabletsUsed = new List<string>(defTablets),
                Activities = new List<string>(defTablets)
            };
            if (subActivity is not null) AddActivityLocked(run, subActivity);
            if (area.Contains("Tower", StringComparison.OrdinalIgnoreCase)) AddActivityLocked(run, "Башня");
            if (area.Contains("Boss", StringComparison.OrdinalIgnoreCase) || area.Contains("Citadel", StringComparison.OrdinalIgnoreCase)) AddActivityLocked(run, "Босс");

            _currentRun = run;
            SaveStatsLocked();
        }
    }

    private void FinalizeCurrentRunLocked()
    {
        if (_currentRun is null) return;
        var now = DateTime.UtcNow;
        if (!_inHideout)
            _currentRun.ActiveSeconds += Math.Clamp((now - _stateSinceUtc).TotalSeconds, 0, 3600);
        _currentRun.EndedAtUtc = now;
        if (_currentRun.ActiveSeconds < 5) _currentRun.ActiveSeconds = 5;
        _store.Runs.Insert(0, _currentRun);
        if (_store.Runs.Count > 500) _store.Runs.RemoveRange(500, _store.Runs.Count - 500);
        _currentRun = null;
        _stateSinceUtc = now;
    }

    private static void AddActivityLocked(FarmMapRun run, string act)
    {
        if (!run.Activities.Contains(act, StringComparer.OrdinalIgnoreCase))
            run.Activities.Add(act);
    }

    private static string? DetectSubZoneActivity(string area)
    {
        if (area.Contains("Abyss", StringComparison.OrdinalIgnoreCase)) return "Бездна";
        if (area.Contains("Breach", StringComparison.OrdinalIgnoreCase)) return "Разлом";
        if (area.Contains("Delirium", StringComparison.OrdinalIgnoreCase) || area.Contains("Simulacrum", StringComparison.OrdinalIgnoreCase)) return "Делириум";
        if (area.Contains("Sekhema", StringComparison.OrdinalIgnoreCase) || area.Contains("Sanctum", StringComparison.OrdinalIgnoreCase)) return "Сехемы";
        if (area.Contains("Ultimatum", StringComparison.OrdinalIgnoreCase) || area.Contains("ChaosTrial", StringComparison.OrdinalIgnoreCase)) return "Ультиматум";
        if (area.Contains("Expedition", StringComparison.OrdinalIgnoreCase) || area.Contains("Logbook", StringComparison.OrdinalIgnoreCase)) return "Экспедиция";
        if (area.Contains("Pinnacle", StringComparison.OrdinalIgnoreCase) || area.Contains("Arbiter", StringComparison.OrdinalIgnoreCase)) return "Босс";
        return null;
    }

    private static string FormatMapName(string code)
    {
        var s = code.StartsWith("Map", StringComparison.OrdinalIgnoreCase) ? code[3..] : code;
        s = s.Replace('_', ' ');
        return Regex.Replace(s, @"(?<!^)([A-Z])", " $1").Trim();
    }

    private object BuildStateSnapshotLocked()
    {
        var runs = _store.Runs;
        double totalMapSec = runs.Sum(r => r.ActiveSeconds);
        double totalHideSec = _store.TotalHideoutSeconds;
        double totalAllSec = Math.Max(1, totalMapSec + totalHideSec);
        double totalProfit = runs.Sum(r => r.ProfitDiv);
        double totalRevenue = runs.Sum(r => r.RevenueDiv);
        double totalCost = runs.Sum(r => r.CostDiv);
        int totalDeaths = runs.Sum(r => r.Deaths);
        double avgSec = runs.Count > 0 ? totalMapSec / runs.Count : 0;
        double divPerHour = totalMapSec >= 60 ? (totalProfit / (totalAllSec / 3600.0)) : 0;
        double hideoutPct = Math.Round(100.0 * totalHideSec / totalAllSec, 1);

        // Разбивка по активностям
        var byActivity = runs
            .SelectMany(r => (r.Activities.Count > 0 ? r.Activities : new List<string> { "Обычная карта" }).Select(a => (Act: a, Run: r)))
            .GroupBy(x => x.Act)
            .Select(g =>
            {
                double sec = Math.Max(60, g.Sum(x => x.Run.ActiveSeconds));
                double prof = g.Sum(x => x.Run.ProfitDiv);
                return new
                {
                    name = g.Key,
                    count = g.Count(),
                    avgMin = Math.Round(g.Average(x => x.Run.ActiveSeconds) / 60.0, 1),
                    profitDiv = Math.Round(prof, 2),
                    divPerHour = Math.Round(prof / (sec / 3600.0), 2),
                    deathsPerMap = Math.Round(g.Average(x => (double)x.Run.Deaths), 2)
                };
            })
            .OrderByDescending(x => x.divPerHour)
            .ToList();

        // Разбивка по тирам
        var byTier = runs
            .GroupBy(r => r.Tier)
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                double sec = Math.Max(60, g.Sum(r => r.ActiveSeconds));
                double prof = g.Sum(r => r.ProfitDiv);
                return new
                {
                    tier = $"T{g.Key}",
                    count = g.Count(),
                    avgMin = Math.Round(g.Average(r => r.ActiveSeconds) / 60.0, 1),
                    profitDiv = Math.Round(prof, 2),
                    divPerHour = Math.Round(prof / (sec / 3600.0), 2)
                };
            })
            .ToList();

        // Детерминированные рекомендации (без ИИ — чистая математика по статистике!)
        var recs = new List<object>();
        if (runs.Count < 3)
        {
            recs.Add(new { type = "info", title = "Сбор базовой статистики", text = $"Пробегите ещё {3 - runs.Count} карт(ы) и фиксируйте крупный лут — трекер сам рассчитает, какая активность и тир приносят вам максимум div/час." });
        }
        else
        {
            var bestAct = byActivity.Where(a => a.count >= 2 && a.profitDiv > 0).OrderByDescending(a => a.divPerHour).FirstOrDefault();
            if (bestAct is not null)
            {
                recs.Add(new
                {
                    type = "good",
                    title = $"Лучшая активность: {bestAct.name}",
                    text = $"Приносит {bestAct.divPerHour:0.##} div/ч за {bestAct.count} карт (ср. время {bestAct.avgMin:0.#} мин). Выгоднее фокусировать плитки и башни именно на ней."
                });
            }

            if (hideoutPct >= 25 && totalProfit > 0)
            {
                double potentialDivHr = totalProfit / (Math.Max(60, totalMapSec * 1.15) / 3600.0);
                double gain = Math.Max(0, potentialDivHr - divPerHour);
                recs.Add(new
                {
                    type = "warn",
                    title = $"Много времени в Убежище ({hideoutPct:0.#}%)",
                    text = $"Сокращение пауз между картами до 15% (подготовьте 10–20 карт заранее через Regex) поднимет темп примерно на +{gain:0.##} div/ч."
                });
            }

            var deadlyAct = byActivity.Where(a => a.count >= 2 && a.deathsPerMap >= 0.5).OrderByDescending(a => a.deathsPerMap).FirstOrDefault();
            if (deadlyAct is not null)
            {
                recs.Add(new
                {
                    type = "danger",
                    title = $"Высокая смертность: {deadlyAct.name}",
                    text = $"В среднем {deadlyAct.deathsPerMap:0.##} смертей/карту. Проверьте опасные моды Waystones через Regex-конструктор — это сохранит и опыт, и порталы."
                });
            }

            var fastMap = runs.GroupBy(r => r.MapName).Where(g => g.Count() >= 2)
                .Select(g => new { name = g.Key, avgMin = g.Average(x => x.ActiveSeconds) / 60.0, count = g.Count() })
                .OrderBy(x => x.avgMin).FirstOrDefault();
            if (fastMap is not null)
            {
                recs.Add(new
                {
                    type = "info",
                    title = $"Самый быстрый биом: {fastMap.name}",
                    text = $"В среднем {fastMap.avgMin:0.#} мин за {fastMap.count} забег(ов) — отличный вариант для быстрого фарма боссов и башен."
                });
            }
        }

        return new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            enabled = IsTrackingEnabled(),
            allActivities = AllActivities,
            inHideout = _inHideout,
            currentRun = _currentRun,
            lastPricedItem = _lastPricedItem,
            lastPricedDiv = Math.Round(_lastPricedDiv, 3),
            kpi = new
            {
                totalRuns = runs.Count,
                avgMin = Math.Round(avgSec / 60.0, 1),
                hideoutPct,
                totalProfitDiv = Math.Round(totalProfit, 2),
                totalRevenueDiv = Math.Round(totalRevenue, 2),
                totalCostDiv = Math.Round(totalCost, 2),
                divPerHour = Math.Round(divPerHour, 2),
                totalDeaths
            },
            byActivity,
            byTier,
            recommendations = recs,
            recentRuns = runs.Take(25).ToList()
        };
    }

    private void LoadStats()
    {
        try
        {
            if (File.Exists(_statsPath))
            {
                var parsed = JsonSerializer.Deserialize<FarmStatsStore>(File.ReadAllText(_statsPath), ConfigStore.JsonOpts);
                if (parsed is not null) _store = parsed;
            }
        }
        catch { _store = new FarmStatsStore(); }
    }

    private void SaveStatsLocked()
    {
        try
        {
            File.WriteAllText(_statsPath, JsonSerializer.Serialize(_store, ConfigStore.JsonOpts));
        }
        catch { }
    }
}
