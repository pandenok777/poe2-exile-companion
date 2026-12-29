using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using ExileCompanion.Modules.Threat;

namespace ExileCompanion.Modules.FarmTracker;

public sealed class FarmMapRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string CharacterName { get; set; } = "";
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
    public long GoldFound { get; set; }
    public long XpGained { get; set; }
    public int StartLevel { get; set; }
    public int EndLevel { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public uint StartXp { get; set; }
    public List<string> LootNotes { get; set; } = new();
    public double ProfitDiv => Math.Round(RevenueDiv - CostDiv, 3);
}

public sealed class FarmCharacterProfile
{
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public uint Xp { get; set; }
    public double LevelPct { get; set; }
    public long XpToNext { get; set; }
    public int Str { get; set; }
    public int Dex { get; set; }
    public int Intel { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed class FarmStatsStore
{
    public List<FarmMapRun> Runs { get; set; } = new();
    public double TotalHideoutSeconds { get; set; }
    public Dictionary<string, FarmCharacterProfile> Characters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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

    // Total XP thresholds for levels 1..100 (PoE 2)
    private static readonly long[] LevelXpTable =
    {
        0, 0, 525, 1760, 3781, 7184, 12186, 19324, 29377, 43181, 61693,
        85990, 117506, 157384, 207736, 269997, 346462, 439268, 551295, 685171, 843709,
        1030734, 1249629, 1504995, 1800847, 2142652, 2535122, 2984677, 3496798, 4080655, 4742836,
        5490247, 6334393, 7283446, 8384398, 9541110, 10874351, 12361842, 14018289, 15859432, 17905634,
        20171471, 22679999, 25456123, 28517857, 31897771, 35621447, 39721017, 44225461, 49176560, 54607467,
        60565335, 67094245, 74247659, 82075627, 90631041, 99984974, 110197515, 121340161, 133497202, 146749362,
        161191120, 176922628, 194049893, 212684946, 232956711, 255001620, 278952403, 304972236, 333233648, 363906163,
        397194041, 433312945, 472476370, 514937180, 560961898, 610815862, 664824416, 723298169, 786612664, 855129128,
        929261318, 1009443795, 1096169525, 1189918242, 1291270350, 1400795257, 1519130326, 1646943474, 1784977296, 1934009687,
        2094900291, 2268549086, 2455921256, 2658074992, 2876116901, 3082125425, 3388225535, 3722727219, 4088524209, 4250334444
    };

    private static (double Pct, long XpToNext) ComputeLevelProgress(int level, uint xp)
    {
        if (level < 1 || level >= 100) return (level >= 100 ? 100.0 : 0.0, 0);
        long curMin = LevelXpTable[level];
        long nextMin = LevelXpTable[level + 1];
        long span = Math.Max(1, nextMin - curMin);
        long into = Math.Clamp((long)xp - curMin, 0, span);
        return (Math.Round(into * 100.0 / span, 1), Math.Max(0, nextMin - (long)xp));
    }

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
    private readonly HashSet<uint> _seenDropIds = new();
    private uint _lastAreaHash;
    private string _autoLootStatus = "Ожидание карты...";
    private int _autoLootCountCurrentMap;
    private bool _playerOk;
    private string _playerName = "";
    private int _playerLevel;
    private uint _playerXp;
    private double _playerLevelPct;
    private long _playerXpToNext;
    private int _playerStr;
    private int _playerDex;
    private int _playerIntel;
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
            cfg["autoLootMemory"] = true;
            cfg["minChaosToTrack"] = 0.05;
            cfg["defaultCostChaos"] = 0.0;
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

        _pollTimer = new System.Threading.Timer(_ => PollClientLogSafe(), null, 1500, 1000);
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
                _seenDropIds.Clear();
                _autoLootCountCurrentMap = 0;
                SaveStatsLocked();
            }
            return Task.FromResult<object?>(new { ok = true, message = "Статистика фарма полностью сброшена." });
        });

        ipc.Register("farm.probeWorldLoot", (_, _) =>
        {
            if (!_ctx.IsAdmin)
                return Task.FromResult<object?>(new { ok = false, message = "Для авто-сканирования выпавшего лута из памяти нужны права Администратора." });
            try
            {
                var offsets = Offsets.Load(_ctx.Config.OffsetsPath);
                using var mem = new GameMemory(offsets);
                mem.Attach();
                if (!mem.Attached)
                    return Task.FromResult<object?>(new { ok = false, message = "PoE 2 не запущена или не подключена." });
                var scanner = new ThreatScanner(offsets, mem);
                var (ok, hash, lvl, items, note) = scanner.ScanWorldItems();
                var prog = scanner.ReadPlayerProgress();
                string xpInfo = "";
                if (prog.Ok)
                {
                    var (pct, _) = ComputeLevelProgress(prog.Level, prog.Xp);
                    var nm = string.IsNullOrEmpty(prog.CharacterName) ? "Персонаж" : prog.CharacterName;
                    xpInfo = $" · {nm}: Ур.{prog.Level} ({pct:0.#}%, {prog.Xp:N0} XP)";
                }
                if (!ok)
                    return Task.FromResult<object?>(new { ok = false, message = $"Ошибка чтения памяти: {note}{xpInfo}" });

                var artMap = BuildUniqueArtMap();
                var sample = items.Take(8).Select(w =>
                {
                    if (IsGoldDrop(w)) return $"Золото ×{w.StackSize}";
                    var (name, chaos, _) = PriceWorldDrop(w, artMap);
                    return $"{name}{(w.StackSize > 1 ? $" ×{w.StackSize}" : "")} ({chaos:0.##} c)";
                }).ToList();
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    count = items.Count,
                    message = $"Память ОК (зона ур.{lvl}, hash={hash}): {note}{xpInfo}" + (sample.Count > 0 ? $" · Примеры: {string.Join(", ", sample)}" : " · На земле пока нет предметов.")
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult<object?>(new { ok = false, message = $"Ошибка калибровки: {ex.Message}" });
            }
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

    public void Dispose()
    {
        _pollTimer?.Dispose();
        lock (_lock)
        {
            if (_currentRun is not null && _currentRun.ActiveSeconds >= 15)
            {
                FinalizeCurrentRunLocked();
                SaveStatsLocked();
            }
        }
    }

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

            if (lines.Count > 0)
            {
                lock (_lock)
                {
                    foreach (var line in lines) ProcessLogLineLocked(line);
                }
            }
        }
        catch { }

        PollWorldLootSafe();
    }

    private void PollWorldLootSafe()
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        bool autoLoot = cfg["autoLootMemory"]?.GetValue<bool>() ?? true;
        if (!autoLoot)
        {
            _autoLootStatus = "Авто-лут выключен";
            return;
        }
        if (!_ctx.IsAdmin)
        {
            _autoLootStatus = "Нужны права Администратора для чтения лута из памяти";
            return;
        }

        bool skipWorldItems;
        lock (_lock)
        {
            // Авто-завершение карты, если игрок вернулся в Убежище и находится там > 90 сек
            if (_inHideout && _currentRun is not null && (DateTime.UtcNow - _stateSinceUtc).TotalSeconds >= 90)
            {
                FinalizeCurrentRunLocked();
                SaveStatsLocked();
            }
            skipWorldItems = _inHideout || _currentRun is null;
            if (skipWorldItems)
            {
                _autoLootStatus = _inHideout ? "В убежище (пауза)" : "Ожидание входа на карту...";
            }
        }

        try
        {
            var offsets = Offsets.Load(_ctx.Config.OffsetsPath);
            using var mem = new GameMemory(offsets);
            mem.Attach();
            if (!mem.Attached)
            {
                _autoLootStatus = "PoE 2 не подключена";
                return;
            }
            var scanner = new ThreatScanner(offsets, mem);

            // Всегда читаем текущий уровень, имя и XP персонажа (даже в убежище — чтобы UI показывал актуальный прогресс)
            var prog = scanner.ReadPlayerProgress();
            if (prog.Ok)
            {
                var (pct, xpNext) = ComputeLevelProgress(prog.Level, prog.Xp);
                lock (_lock)
                {
                    bool charChanged = !string.IsNullOrEmpty(prog.CharacterName) &&
                        (!prog.CharacterName.Equals(_playerName, StringComparison.OrdinalIgnoreCase) || _playerLevel != prog.Level);
                    _playerOk = true;
                    if (!string.IsNullOrEmpty(prog.CharacterName)) _playerName = prog.CharacterName;
                    _playerLevel = prog.Level;
                    _playerXp = prog.Xp;
                    _playerLevelPct = pct;
                    _playerXpToNext = xpNext;
                    _playerStr = prog.Str;
                    _playerDex = prog.Dex;
                    _playerIntel = prog.Intel;

                    if (!string.IsNullOrEmpty(_playerName))
                    {
                        bool isNew = !_store.Characters.ContainsKey(_playerName);
                        _store.Characters[_playerName] = new FarmCharacterProfile
                        {
                            Name = _playerName,
                            Level = prog.Level,
                            Xp = prog.Xp,
                            LevelPct = pct,
                            XpToNext = xpNext,
                            Str = prog.Str,
                            Dex = prog.Dex,
                            Intel = prog.Intel,
                            LastSeenUtc = DateTime.UtcNow
                        };
                        if (isNew || charChanged) SaveStatsLocked();
                    }

                    if (_currentRun is not null && !_inHideout)
                    {
                        if (string.IsNullOrEmpty(_currentRun.CharacterName) && !string.IsNullOrEmpty(_playerName))
                            _currentRun.CharacterName = _playerName;
                        if (_currentRun.StartXp == 0)
                        {
                            _currentRun.StartXp = prog.Xp;
                            _currentRun.StartLevel = prog.Level;
                        }
                        _currentRun.EndLevel = prog.Level;
                        _currentRun.XpGained = (long)prog.Xp - (long)_currentRun.StartXp;
                    }
                }
            }

            if (skipWorldItems) return;

            var (ok, areaHash, _, drops, note) = scanner.ScanWorldItems();
            if (!ok)
            {
                _autoLootStatus = $"Память: {note}";
                return;
            }

            double minChaos = cfg["minChaosToTrack"]?.GetValue<double>() ?? 0.05;
            var artMap = BuildUniqueArtMap();

            lock (_lock)
            {
                if (_currentRun is null) return;
                if (areaHash != 0 && areaHash != _lastAreaHash)
                {
                    _lastAreaHash = areaHash;
                    _seenDropIds.Clear();
                    _autoLootCountCurrentMap = 0;
                }

                int addedNow = 0;
                bool goldAdded = false;
                foreach (var w in drops)
                {
                    // Строгая дедупликация по уникальному EntityId: неподнятый предмет никогда не засчитается дважды!
                    if (!_seenDropIds.Add(w.EntityId)) continue;

                    // Отдельный учёт выпавшего золота (не смешиваем с торговым профитом в хаосах/дивайнах)
                    if (IsGoldDrop(w))
                    {
                        _currentRun.GoldFound += Math.Max(1, w.StackSize);
                        goldAdded = true;
                        continue;
                    }

                    var (name, chaosVal, divVal) = PriceWorldDrop(w, artMap);
                    if (chaosVal < minChaos || divVal <= 0) continue;

                    _currentRun.RevenueDiv = Math.Round(_currentRun.RevenueDiv + divVal, 4);
                    var qty = w.StackSize > 1 ? $" ×{w.StackSize}" : "";
                    var priceTag = divVal >= 0.9 ? $"{divVal:0.##} div" : $"{chaosVal:0.#} c";
                    _currentRun.LootNotes.Add($"[авто] {name}{qty} (+{priceTag})");
                    if (_currentRun.LootNotes.Count > 60) _currentRun.LootNotes.RemoveAt(0);
                    _autoLootCountCurrentMap++;
                    addedNow++;
                }

                if (addedNow > 0 || goldAdded) SaveStatsLocked();
                _autoLootStatus = $"Авто-лут ВКЛ · Учтено на карте: {_autoLootCountCurrentMap} поз. · Золото: {_currentRun.GoldFound:N0}";
            }
        }
        catch (Exception ex)
        {
            _autoLootStatus = $"Ошибка авто-лута: {ex.Message}";
        }
    }

    private static bool IsGoldDrop(WorldDropItem w)
    {
        if (!string.IsNullOrEmpty(w.RuBaseName) &&
            (w.RuBaseName.Equals("Золото", StringComparison.OrdinalIgnoreCase) ||
             w.RuBaseName.Equals("Gold", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (!string.IsNullOrEmpty(w.MetaPath) &&
            w.MetaPath.EndsWith("/Gold", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private (string Name, double Chaos, double Div) PriceWorldDrop(WorldDropItem w, Dictionary<string, PriceItem> uniqueByArt)
    {
        var eco = _ctx.Economy.Current;
        string normArt = NormalizeArtPath(w.ArtPath);
        bool isUniqueArt = normArt.Contains("/uniques/", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(normArt) && uniqueByArt.TryGetValue(normArt, out var exactUniq))
        {
            var ruName = _ctx.Economy.EnToRuItem.TryGetValue(exactUniq.Name, out var rn) ? rn : exactUniq.Name;
            return (ruName, exactUniq.PriceChaos * w.StackSize, exactUniq.PriceDivine * w.StackSize);
        }

        if (isUniqueArt)
            return (string.IsNullOrEmpty(w.RuBaseName) ? "Уник" : w.RuBaseName, 0, 0);

        string enName = "";
        if (!string.IsNullOrEmpty(w.RuBaseName) && _ctx.Economy.RuToEnItem.TryGetValue(w.RuBaseName, out var mapped))
            enName = mapped;

        string lookup = !string.IsNullOrEmpty(enName) ? enName : ExtractBaseFromMeta(w.MetaPath);
        if (string.IsNullOrWhiteSpace(lookup))
            return (w.RuBaseName, 0, 0);

        // Игнорируем золото (не торговая валюта) и не-уникальную обычную экипировку
        if (lookup.Equals("Gold", StringComparison.OrdinalIgnoreCase))
            return ("Gold", 0, 0);

        var hit = eco.Items.FirstOrDefault(i =>
            !i.IsUnique &&
            (i.Name.Equals(lookup, StringComparison.OrdinalIgnoreCase) ||
             i.BaseType.Equals(lookup, StringComparison.OrdinalIgnoreCase)));

        if (hit is null)
            return (string.IsNullOrEmpty(w.RuBaseName) ? lookup : w.RuBaseName, 0, 0);

        var label = string.IsNullOrEmpty(w.RuBaseName) ? hit.Name : w.RuBaseName;
        return (label, hit.PriceChaos * w.StackSize, hit.PriceDivine * w.StackSize);
    }

    private Dictionary<string, PriceItem> BuildUniqueArtMap()
    {
        var map = new Dictionary<string, PriceItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in _ctx.Economy.Current.Items)
        {
            if (!it.IsUnique || string.IsNullOrWhiteSpace(it.IconUrl)) continue;
            var art = ExtractArtPathFromIconUrl(it.IconUrl);
            if (string.IsNullOrEmpty(art)) continue;
            if (!map.TryGetValue(art, out var prev) || it.PriceDivine < prev.PriceDivine)
                map[art] = it;
        }
        return map;
    }

    private static string NormalizeArtPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var s = path.Trim().Replace('\\', '/');
        if (s.StartsWith("Art/", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        if (s.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        if (s.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.Trim('/').ToLowerInvariant();
    }

    private static string ExtractArtPathFromIconUrl(string url)
    {
        try
        {
            const string marker = "/gen/image/";
            int idx = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + marker.Length;
            int end = url.IndexOf('/', start);
            if (end <= start) return "";
            string b64 = url[start..end].Replace('-', '+').Replace('_', '/');
            int pad = b64.Length % 4;
            if (pad > 0) b64 += new string('=', 4 - pad);
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            int fIdx = json.IndexOf("\"f\":\"", StringComparison.Ordinal);
            if (fIdx < 0) return "";
            int fStart = fIdx + 5;
            int fEnd = json.IndexOf('"', fStart);
            if (fEnd <= fStart) return "";
            return NormalizeArtPath(json[fStart..fEnd].Replace("\\/", "/"));
        }
        catch { return ""; }
    }

    private static string ExtractBaseFromMeta(string metaPath)
    {
        var file = metaPath.Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        return Regex.Replace(file, @"(?<!^)([A-Z])", " $1").Trim();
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
            _seenDropIds.Clear();
            _autoLootCountCurrentMap = 0;

            var cfg = _ctx.Config.GetModuleSection(Id);
            double defaultCostChaos = cfg["defaultCostChaos"]?.GetValue<double>() ?? 0.0;
            var defTablets = cfg["defaultTablets"]?.AsArray()
                .Select(x => x?.GetValue<string>() ?? "")
                .Where(x => x.Length > 0).ToList() ?? new List<string>();

            var run = new FarmMapRun
            {
                CharacterName = _playerName,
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
        long totalGold = runs.Sum(r => r.GoldFound);
        long totalXp = runs.Sum(r => r.XpGained);
        int totalDeaths = runs.Sum(r => r.Deaths);
        double avgSec = runs.Count > 0 ? totalMapSec / runs.Count : 0;
        double divPerHour = totalMapSec >= 60 ? (totalProfit / (totalAllSec / 3600.0)) : 0;
        double goldPerHour = totalMapSec >= 60 ? (totalGold / (totalAllSec / 3600.0)) : 0;
        double goldPerMap = runs.Count > 0 ? (double)totalGold / runs.Count : 0;
        double xpPerHour = totalMapSec >= 60 ? (totalXp / (totalAllSec / 3600.0)) : 0;
        double xpPerMap = runs.Count > 0 ? (double)totalXp / runs.Count : 0;
        double surviveRatePct = runs.Count > 0 ? Math.Round(100.0 * runs.Count(r => r.Deaths == 0) / runs.Count, 1) : 100.0;
        double bestRunProfitDiv = runs.Count > 0 ? Math.Round(runs.Max(r => r.ProfitDiv), 2) : 0;
        double hideoutPct = Math.Round(100.0 * totalHideSec / totalAllSec, 1);

        // Разбивка по активностям
        var byActivity = runs
            .SelectMany(r => (r.Activities.Count > 0 ? r.Activities : new List<string> { "Обычная карта" }).Select(a => (Act: a, Run: r)))
            .GroupBy(x => x.Act)
            .Select(g =>
            {
                double sec = Math.Max(60, g.Sum(x => x.Run.ActiveSeconds));
                double prof = g.Sum(x => x.Run.ProfitDiv);
                long gold = g.Sum(x => x.Run.GoldFound);
                long xp = g.Sum(x => x.Run.XpGained);
                return new
                {
                    name = g.Key,
                    count = g.Count(),
                    avgMin = Math.Round(g.Average(x => x.Run.ActiveSeconds) / 60.0, 1),
                    profitDiv = Math.Round(prof, 2),
                    divPerHour = Math.Round(prof / (sec / 3600.0), 2),
                    goldTotal = gold,
                    goldPerHour = Math.Round(gold / (sec / 3600.0), 0),
                    xpTotal = xp,
                    xpPerHour = Math.Round(xp / (sec / 3600.0), 0),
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
                long gold = g.Sum(r => r.GoldFound);
                long xp = g.Sum(r => r.XpGained);
                return new
                {
                    tier = $"T{g.Key}",
                    count = g.Count(),
                    avgMin = Math.Round(g.Average(r => r.ActiveSeconds) / 60.0, 1),
                    profitDiv = Math.Round(prof, 2),
                    divPerHour = Math.Round(prof / (sec / 3600.0), 2),
                    goldPerHour = Math.Round(gold / (sec / 3600.0), 0),
                    xpPerHour = Math.Round(xp / (sec / 3600.0), 0)
                };
            })
            .ToList();

        // Детерминированные рекомендации (без ИИ — чистая математика по статистике!)
        var recs = new List<object>();
        if (runs.Count < 3)
        {
            recs.Add(new { type = "info", title = "Сбор базовой статистики", text = $"Пробегите ещё {3 - runs.Count} карт(ы) — трекер сам рассчитает, какая активность и тир приносят вам максимум div/ч, XP/ч и золота/ч." });
        }
        else
        {
            var bestAct = byActivity.Where(a => a.count >= 2 && a.profitDiv > 0).OrderByDescending(a => a.divPerHour).FirstOrDefault();
            if (bestAct is not null)
            {
                recs.Add(new
                {
                    type = "good",
                    title = $"Лучший профит: {bestAct.name}",
                    text = $"Приносит {bestAct.divPerHour:0.##} div/ч за {bestAct.count} карт (ср. время {bestAct.avgMin:0.#} мин). Выгоднее фокусировать плитки именно на ней."
                });
            }

            var bestXpAct = byActivity.Where(a => a.count >= 2 && a.xpPerHour > 0).OrderByDescending(a => a.xpPerHour).FirstOrDefault();
            if (bestXpAct is not null)
            {
                recs.Add(new
                {
                    type = "info",
                    title = $"Лучший опыт (XP): {bestXpAct.name}",
                    text = $"Даёт {bestXpAct.xpPerHour / 1_000_000.0:0.##}M XP/ч за {bestXpAct.count} карт (смертей/карту: {bestXpAct.deathsPerMap:0.##})."
                });
            }

            var bestGoldAct = byActivity.Where(a => a.count >= 2 && a.goldPerHour > 0).OrderByDescending(a => a.goldPerHour).FirstOrDefault();
            if (bestGoldAct is not null)
            {
                recs.Add(new
                {
                    type = "good",
                    title = $"Больше всего золота: {bestGoldAct.name}",
                    text = $"В среднем {bestGoldAct.goldPerHour / 1000.0:0.#}k золота/ч ({bestGoldAct.goldTotal:N0} золота за {bestGoldAct.count} карт)."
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

        // Сводка по всем персонажам (из профилей + из забегов)
        var allCharNames = new HashSet<string>(_store.Characters.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var r in runs)
            if (!string.IsNullOrWhiteSpace(r.CharacterName)) allCharNames.Add(r.CharacterName);
        if (!string.IsNullOrWhiteSpace(_playerName)) allCharNames.Add(_playerName);

        var characters = allCharNames.Select(cn =>
        {
            _store.Characters.TryGetValue(cn, out var prof);
            var cr = runs.Where(r => r.CharacterName.Equals(cn, StringComparison.OrdinalIgnoreCase)).ToList();
            double sec = cr.Sum(r => r.ActiveSeconds);
            double hr = Math.Max(60, sec) / 3600.0;
            double pDiv = cr.Sum(r => r.ProfitDiv);
            long gTot = cr.Sum(r => r.GoldFound);
            long xTot = cr.Sum(r => r.XpGained);
            int dTot = cr.Sum(r => r.Deaths);
            double surv = cr.Count > 0 ? Math.Round(100.0 * cr.Count(r => r.Deaths == 0) / cr.Count, 1) : 100.0;
            return new
            {
                name = prof?.Name ?? cn,
                isCurrent = cn.Equals(_playerName, StringComparison.OrdinalIgnoreCase),
                level = prof?.Level ?? (cr.FirstOrDefault()?.EndLevel ?? 0),
                levelPct = prof?.LevelPct ?? 0,
                xpToNext = prof?.XpToNext ?? 0,
                str = prof?.Str ?? 0,
                dex = prof?.Dex ?? 0,
                intel = prof?.Intel ?? 0,
                runsCount = cr.Count,
                totalTimeMin = Math.Round(sec / 60.0, 1),
                totalProfitDiv = Math.Round(pDiv, 2),
                divPerHour = sec >= 60 ? Math.Round(pDiv / hr, 2) : 0,
                totalGold = gTot,
                goldPerHour = sec >= 60 ? Math.Round(gTot / hr, 0) : 0,
                totalXp = xTot,
                xpPerHour = sec >= 60 ? Math.Round(xTot / hr, 0) : 0,
                totalDeaths = dTot,
                surviveRatePct = surv,
                lastSeenUtc = prof?.LastSeenUtc
            };
        })
        .OrderByDescending(c => c.isCurrent)
        .ThenByDescending(c => c.runsCount)
        .ThenByDescending(c => c.level)
        .ToList();

        return new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            enabled = IsTrackingEnabled(),
            isAdmin = _ctx.IsAdmin,
            autoLootStatus = _autoLootStatus,
            autoLootCountCurrentMap = _autoLootCountCurrentMap,
            divToChaos = Math.Round(_ctx.Economy.Current.DivineToChaos, 1),
            allActivities = AllActivities,
            inHideout = _inHideout,
            totalHideoutSeconds = Math.Round(_store.TotalHideoutSeconds, 1),
            currentRun = _currentRun,
            player = new
            {
                ok = _playerOk,
                name = _playerName,
                level = _playerLevel,
                xp = _playerXp,
                levelPct = _playerLevelPct,
                xpToNext = _playerXpToNext,
                str = _playerStr,
                dex = _playerDex,
                intel = _playerIntel
            },
            characters,
            lastPricedItem = _lastPricedItem,
            lastPricedDiv = Math.Round(_lastPricedDiv, 3),
            kpi = new
            {
                totalRuns = runs.Count,
                avgMin = Math.Round(avgSec / 60.0, 1),
                hideoutPct,
                totalProfitDiv = Math.Round(totalProfit, 2),
                totalProfitChaos = Math.Round(totalProfit * Math.Max(1.0, _ctx.Economy.Current.DivineToChaos), 0),
                totalRevenueDiv = Math.Round(totalRevenue, 2),
                totalCostDiv = Math.Round(totalCost, 2),
                divPerHour = Math.Round(divPerHour, 2),
                chaosPerHour = Math.Round(divPerHour * Math.Max(1.0, _ctx.Economy.Current.DivineToChaos), 0),
                totalGold,
                goldPerHour = Math.Round(goldPerHour, 0),
                goldPerMap = Math.Round(goldPerMap, 0),
                totalXp,
                xpPerHour = Math.Round(xpPerHour, 0),
                xpPerMap = Math.Round(xpPerMap, 0),
                surviveRatePct,
                bestRunProfitDiv,
                totalDeaths
            },
            byActivity,
            byTier,
            recommendations = recs,
            recentRuns = runs.Take(25).ToList(),
            allRuns = runs.Take(200).ToList()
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
