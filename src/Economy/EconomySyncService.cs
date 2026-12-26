using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Core;

namespace ExileCompanion.Economy;

public sealed record PriceItem(
    string Name,
    string BaseType,
    string Category,
    double PriceChaos,
    double PriceDivine,
    double Volume,
    bool IsUnique,
    bool IsChanceable,
    string? IconUrl);

public sealed class EconomySnapshot
{
    public string League { get; set; } = "Conquerors of Wraeclast";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.MinValue;
    public double DivineToChaos { get; set; } = 25.0;
    public double DivineToExalted { get; set; } = 300.0;
    public List<string> AvailableLeagues { get; set; } = new() { "Conquerors of Wraeclast", "Standard" };
    public List<PriceItem> Items { get; set; } = new();
}

public sealed class EconomySyncService
{
    private readonly ConfigStore _config;
    private readonly HttpClient _http;
    private readonly string _pricesPath;
    private readonly string _itemsEnPath;
    private readonly string _itemsRuPath;
    private readonly string _statsEnPath;
    private readonly string _statsRuPath;
    private readonly string _uniquesSeedPath;

    public EconomySnapshot Current { get; private set; } = new();
    public Dictionary<string, string> RuToEnItem { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> EnToRuItem { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ValidBaseTypesEn { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> StatTextToId { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> DomainStatTextToId { get; } = new(StringComparer.OrdinalIgnoreCase);
    private List<(string Ru, string En)> _ruToEnByLengthDesc = new();
    private List<string> _enBasesByLengthDesc = new();

    public event Action? OnEconomyUpdated;

    private static readonly string[] NinjaCategories =
    {
        "Currency", "Fragments", "Abyss", "UncutGems", "LineageSupportGems",
        "Essences", "SoulCores", "Idols", "Runes", "Ritual", "Expedition", "Delirium", "Breach"
    };

    private static readonly string[] ScoutCategories =
    {
        "armour", "weapon", "accessory", "jewel", "flask", "sanctum", "map"
    };

    public EconomySyncService(ConfigStore config)
    {
        _config = config;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ExileCompanion/1.0 (desktop-poe2-assistant)");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        _pricesPath = Path.Combine(config.DataDir, "league_prices.json");
        _itemsEnPath = Path.Combine(config.DataDir, "trade2_items_en.json");
        _itemsRuPath = Path.Combine(config.DataDir, "trade2_items_ru.json");
        _statsEnPath = Path.Combine(config.DataDir, "trade2_stats_en.json");
        _statsRuPath = Path.Combine(config.DataDir, "trade2_stats_ru.json");
        _uniquesSeedPath = Path.Combine(config.DataDir, "poe2scout_uniques_seed.json");

        LoadCacheFromDisk();
    }

    private void LoadCacheFromDisk()
    {
        try
        {
            if (File.Exists(_pricesPath))
            {
                var snap = JsonSerializer.Deserialize<EconomySnapshot>(File.ReadAllText(_pricesPath), ConfigStore.JsonOpts);
                if (snap is not null) Current = snap;
            }
            EnsureUniquesMerged(Current);
            RebuildDictionaries();
        }
        catch { }
    }

    private void EnsureUniquesMerged(EconomySnapshot snap)
    {
        if (snap.Items.Any(i => i.IsUnique)) return;
        if (!File.Exists(_uniquesSeedPath)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_uniquesSeedPath));
            double divEx = Math.Max(1, snap.DivineToExalted);
            double divC = Math.Max(1, snap.DivineToChaos);
            foreach (var u in doc.RootElement.EnumerateArray())
            {
                var name = u.TryGetProperty("name", out var n1) ? n1.GetString() : null;
                var btype = u.TryGetProperty("baseType", out var t1) ? t1.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(btype)) continue;
                var cat = u.TryGetProperty("category", out var c0) ? c0.GetString() ?? "Unique" : "Unique";
                double ex = u.TryGetProperty("currentPriceEx", out var p1) && p1.ValueKind == JsonValueKind.Number ? p1.GetDouble() : 0;
                bool chanceable = u.TryGetProperty("isChanceable", out var c1) && c1.ValueKind == JsonValueKind.True;
                var icon = u.TryGetProperty("iconUrl", out var i1) ? i1.GetString() : null;
                double priceDiv = ex / divEx;
                double priceChaos = priceDiv * divC;
                snap.Items.Add(new PriceItem(name, btype, cat, Math.Round(priceChaos, 2), Math.Round(priceDiv, 4), 0, true, chanceable, icon));
            }
        }
        catch { }
    }

    public async Task<EconomySnapshot> SyncAllAsync(Action<int, string>? onProgress, CancellationToken ct)
    {
        var league = _config.GetSection("general")["league"]?.GetValue<string>() ?? "Conquerors of Wraeclast";
        var snap = new EconomySnapshot { League = league, UpdatedAtUtc = DateTime.UtcNow };

        onProgress?.Invoke(8, "Загрузка списка лиг и курсов...");
        try
        {
            var scoutLeaguesRaw = await _http.GetStringAsync("https://api.poe2scout.com/poe2/Leagues", ct);
            using var doc = JsonDocument.Parse(scoutLeaguesRaw);
            var leagues = new List<string>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var val = el.TryGetProperty("value", out var v) ? v.GetString() :
                          el.TryGetProperty("Value", out var v2) ? v2.GetString() : null;
                if (string.IsNullOrWhiteSpace(val)) continue;
                leagues.Add(val);
                if (val.Equals(league, StringComparison.OrdinalIgnoreCase))
                {
                    if (el.TryGetProperty("chaosDivinePrice", out var cd) && cd.ValueKind == JsonValueKind.Number)
                        snap.DivineToChaos = Math.Max(1, cd.GetDouble());
                    else if (el.TryGetProperty("ChaosDivinePrice", out var cd2) && cd2.ValueKind == JsonValueKind.Number)
                        snap.DivineToChaos = Math.Max(1, cd2.GetDouble());

                    if (el.TryGetProperty("divinePrice", out var dp) && dp.ValueKind == JsonValueKind.Number)
                        snap.DivineToExalted = Math.Max(1, dp.GetDouble());
                    else if (el.TryGetProperty("DivinePrice", out var dp2) && dp2.ValueKind == JsonValueKind.Number)
                        snap.DivineToExalted = Math.Max(1, dp2.GetDouble());
                }
            }
            if (leagues.Count > 0) snap.AvailableLeagues = leagues.Distinct().ToList();
        }
        catch { /* fallback to existing rates */ }

        // 13 poe.ninja categories
        var items = new List<PriceItem>();
        int step = 0;
        foreach (var cat in NinjaCategories)
        {
            ct.ThrowIfCancellationRequested();
            step++;
            onProgress?.Invoke(12 + step * 3, $"poe.ninja: {cat}...");
            try
            {
                var url = $"https://poe.ninja/poe2/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type={cat}";
                var raw = await _http.GetStringAsync(url, ct);
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;

                var names = new Dictionary<string, (string Name, string? Icon)>();
                if (root.TryGetProperty("items", out var itemsArr))
                {
                    foreach (var it in itemsArr.EnumerateArray())
                    {
                        var id = it.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        var nm = it.TryGetProperty("name", out var nmEl) ? nmEl.GetString() : null;
                        var img = it.TryGetProperty("image", out var imEl) ? imEl.GetString() : null;
                        if (id is not null && nm is not null) names[id] = (nm, img);
                    }
                }

                if (root.TryGetProperty("lines", out var linesArr))
                {
                    foreach (var ln in linesArr.EnumerateArray())
                    {
                        var id = ln.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (id is null || !names.TryGetValue(id, out var meta)) continue;
                        double pv = ln.TryGetProperty("primaryValue", out var pvEl) && pvEl.ValueKind == JsonValueKind.Number ? pvEl.GetDouble() : 0;
                        double vol = ln.TryGetProperty("volumePrimaryValue", out var volEl) && volEl.ValueKind == JsonValueKind.Number ? volEl.GetDouble() : 0;
                        // primaryValue on poe.ninja PoE2 exchange is in Divine
                        double priceDiv = pv;
                        double priceChaos = pv * snap.DivineToChaos;
                        items.Add(new PriceItem(meta.Name, meta.Name, cat, Math.Round(priceChaos, 2), Math.Round(priceDiv, 4), vol, false, false, meta.Icon));
                    }
                }
            }
            catch { /* continue other categories */ }
        }

        // 7 api.poe2scout.com unique categories (short 5s timeout + capital "Items" support + seed fallback!)
        int uStep = 0;
        bool scoutReachable = true;
        foreach (var cat in ScoutCategories)
        {
            if (!scoutReachable) break;
            ct.ThrowIfCancellationRequested();
            uStep++;
            onProgress?.Invoke(52 + uStep * 4, $"poe2scout уники: {cat}...");
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var url = $"https://api.poe2scout.com/poe2/Leagues/{Uri.EscapeDataString(league)}/Uniques/ByCategory?category={cat}&perPage=250";
                var raw = await _http.GetStringAsync(url, cts.Token);
                using var doc = JsonDocument.Parse(raw);
                JsonElement arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : (doc.RootElement.TryGetProperty("Items", out var itCap) ? itCap
                    : (doc.RootElement.TryGetProperty("items", out var itLow) ? itLow : default));
                if (arr.ValueKind != JsonValueKind.Array) continue;

                foreach (var u in arr.EnumerateArray())
                {
                    var name = u.TryGetProperty("Name", out var n2) ? n2.GetString() :
                               u.TryGetProperty("name", out var n1) ? n1.GetString() : null;
                    var btype = u.TryGetProperty("Type", out var t2) ? t2.GetString() :
                                u.TryGetProperty("type", out var t1) ? t1.GetString() :
                                (u.TryGetProperty("ItemMetadata", out var meta) && meta.TryGetProperty("base_type", out var bt) ? bt.GetString() : null);
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(btype)) continue;
                    double curPriceEx = u.TryGetProperty("CurrentPrice", out var p2) && p2.ValueKind == JsonValueKind.Number ? p2.GetDouble() :
                                        u.TryGetProperty("currentPrice", out var p1) && p1.ValueKind == JsonValueKind.Number ? p1.GetDouble() : 0;
                    bool chanceable = (u.TryGetProperty("IsChanceable", out var c2) && c2.ValueKind == JsonValueKind.True) ||
                                      (u.TryGetProperty("isChanceable", out var c1) && c1.ValueKind == JsonValueKind.True);
                    var icon = u.TryGetProperty("IconUrl", out var i2) ? i2.GetString() :
                               u.TryGetProperty("iconUrl", out var i1) ? i1.GetString() : null;
                    double priceDiv = snap.DivineToExalted > 0 ? curPriceEx / snap.DivineToExalted : 0;
                    double priceChaos = priceDiv * snap.DivineToChaos;
                    items.Add(new PriceItem(name, btype, $"Unique:{cat}", Math.Round(priceChaos, 2), Math.Round(priceDiv, 4), 0, true, chanceable, icon));
                }
            }
            catch { scoutReachable = false; }
        }

        // Trade2 EN/RU dictionaries (cached if already fresh < 24h)
        onProgress?.Invoke(85, "Словари RU ↔ EN (Trade2)...");
        await TryDownloadIfStaleAsync("https://www.pathofexile.com/api/trade2/data/items", _itemsEnPath, ct);
        await TryDownloadIfStaleAsync("https://ru.pathofexile.com/api/trade2/data/items", _itemsRuPath, ct);
        await TryDownloadIfStaleAsync("https://www.pathofexile.com/api/trade2/data/stats", _statsEnPath, ct);
        await TryDownloadIfStaleAsync("https://ru.pathofexile.com/api/trade2/data/stats", _statsRuPath, ct);

        if (items.Count > 0)
        {
            snap.Items = items;
            EnsureUniquesMerged(snap);
            Current = snap;
            File.WriteAllText(_pricesPath, JsonSerializer.Serialize(snap, ConfigStore.JsonOpts));
        }

        RebuildDictionaries();
        onProgress?.Invoke(100, $"Готово: {Current.Items.Count} позиций");
        OnEconomyUpdated?.Invoke();
        return Current;
    }

    private async Task TryDownloadIfStaleAsync(string url, string path, CancellationToken ct)
    {
        try
        {
            if (File.Exists(path) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalHours < 24)
                return;
            var raw = await _http.GetStringAsync(url, ct);
            if (raw.StartsWith("{")) File.WriteAllText(path, raw);
        }
        catch { }
    }

    private void RebuildDictionaries()
    {
        RuToEnItem.Clear();
        EnToRuItem.Clear();
        ValidBaseTypesEn.Clear();
        StatTextToId.Clear();
        DomainStatTextToId.Clear();

        try
        {
            if (File.Exists(_itemsEnPath))
            {
                using var docEnOnly = JsonDocument.Parse(File.ReadAllText(_itemsEnPath));
                foreach (var grp in docEnOnly.RootElement.GetProperty("result").EnumerateArray())
                    foreach (var entry in grp.GetProperty("entries").EnumerateArray())
                        if (entry.TryGetProperty("type", out var tEl) && tEl.GetString() is string bt && bt.Length > 0)
                            ValidBaseTypesEn.Add(bt);
            }
            if (File.Exists(_itemsEnPath) && File.Exists(_itemsRuPath))
            {
                using var docEn = JsonDocument.Parse(File.ReadAllText(_itemsEnPath));
                using var docRu = JsonDocument.Parse(File.ReadAllText(_itemsRuPath));
                var resEn = docEn.RootElement.GetProperty("result");
                var resRu = docRu.RootElement.GetProperty("result");
                int gCount = Math.Min(resEn.GetArrayLength(), resRu.GetArrayLength());
                for (int g = 0; g < gCount; g++)
                {
                    var eEn = resEn[g].GetProperty("entries");
                    var eRu = resRu[g].GetProperty("entries");
                    // Guard against mismatched RU/EN array lengths (e.g. gems 1049 vs 1050)
                    if (eEn.GetArrayLength() != eRu.GetArrayLength()) continue;
                    int n = eEn.GetArrayLength();
                    for (int i = 0; i < n; i++)
                    {
                        var tEn = eEn[i].TryGetProperty("type", out var te) ? te.GetString() : null;
                        var tRu = eRu[i].TryGetProperty("type", out var tr) ? tr.GetString() : null;
                        if (!string.IsNullOrEmpty(tEn) && !string.IsNullOrEmpty(tRu))
                        {
                            RuToEnItem[tRu] = tEn;
                            RuToEnItem[tRu.Replace('ё', 'е').Replace('Ё', 'Е')] = tEn;
                            EnToRuItem[tEn] = tRu;
                        }
                        var nEn = eEn[i].TryGetProperty("name", out var ne) ? ne.GetString() : null;
                        var nRu = eRu[i].TryGetProperty("name", out var nr) ? nr.GetString() : null;
                        if (!string.IsNullOrEmpty(nEn) && !string.IsNullOrEmpty(nRu))
                        {
                            RuToEnItem[nRu] = nEn;
                            RuToEnItem[nRu.Replace('ё', 'е').Replace('Ё', 'Е')] = nEn;
                            EnToRuItem[nEn] = nRu;
                        }
                    }
                }
            }
        }
        catch { }

        _ruToEnByLengthDesc = RuToEnItem
            .Where(kv => kv.Key.Length >= 5)
            .OrderByDescending(kv => kv.Key.Length)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
        _enBasesByLengthDesc = ValidBaseTypesEn
            .Where(s => s.Length >= 5)
            .OrderByDescending(s => s.Length)
            .ToList();

        foreach (var path in new[] { _statsEnPath, _statsRuPath })
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var group in doc.RootElement.GetProperty("result").EnumerateArray())
                {
                    var gDomain = group.TryGetProperty("id", out var gd) ? gd.GetString() ?? "explicit" : "explicit";
                    foreach (var entry in group.GetProperty("entries").EnumerateArray())
                    {
                        var id = entry.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        var text = entry.TryGetProperty("text", out var txEl) ? txEl.GetString() : null;
                        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(text))
                        {
                            var nk = NormalizeStatKey(text);
                            DomainStatTextToId.TryAdd($"{gDomain}|{nk}", id);
                            StatTextToId.TryAdd(nk, id);

                            // Also index stripped version without trailing "(камень пути)", "(локальный)", "(плитка)", "(local)" etc.
                            var stripped = System.Text.RegularExpressions.Regex.Replace(text, @"\s*\([^)]*\)\s*$", "").Trim();
                            if (stripped.Length > 0 && stripped.Length != text.Length)
                            {
                                var snk = NormalizeStatKey(stripped);
                                DomainStatTextToId.TryAdd($"{gDomain}|{snk}", id);
                                StatTextToId.TryAdd(snk, id);
                            }
                        }
                    }
                }
            }
            catch { }
        }
    }

    public string? FindStatId(string domain, string rawText)
    {
        var nk = NormalizeStatKey(rawText);
        if (string.IsNullOrEmpty(nk)) return null;
        if (DomainStatTextToId.TryGetValue($"{domain}|{nk}", out var exact)) return exact;
        if (DomainStatTextToId.TryGetValue($"explicit|{nk}", out var exp)) return exp;
        if (DomainStatTextToId.TryGetValue($"skill|{nk}", out var sk)) return sk;
        if (DomainStatTextToId.TryGetValue($"implicit|{nk}", out var imp)) return imp;
        if (DomainStatTextToId.TryGetValue($"fractured|{nk}", out var frac)) return frac;
        if (DomainStatTextToId.TryGetValue($"desecrated|{nk}", out var des)) return des;
        if (DomainStatTextToId.TryGetValue($"rune|{nk}", out var rn)) return rn;
        if (DomainStatTextToId.TryGetValue($"enchant|{nk}", out var enc)) return enc;
        return StatTextToId.TryGetValue(nk, out var any) ? any : null;
    }

    public string ResolveCanonicalBaseEn(string rawBaseOrMagicName, string rarity)
    {
        if (string.IsNullOrWhiteSpace(rawBaseOrMagicName)) return "";
        var norm = rawBaseOrMagicName.Replace('ё', 'е').Replace('Ё', 'Е');
        if (RuToEnItem.TryGetValue(rawBaseOrMagicName, out var exactRu)) return exactRu;
        if (RuToEnItem.TryGetValue(norm, out var exactRuNorm)) return exactRuNorm;
        if (ValidBaseTypesEn.Contains(rawBaseOrMagicName)) return rawBaseOrMagicName;

        // Longest-substring match for Magic items (e.g. "Богатая Плитка Предтеч Разлома изобилия" -> "Breach Precursor Tablet")
        foreach (var (ru, en) in _ruToEnByLengthDesc)
            if (rawBaseOrMagicName.Contains(ru, StringComparison.OrdinalIgnoreCase) || norm.Contains(ru, StringComparison.OrdinalIgnoreCase))
                return en;
        foreach (var en in _enBasesByLengthDesc)
            if (rawBaseOrMagicName.Contains(en, StringComparison.OrdinalIgnoreCase))
                return en;

        return rawBaseOrMagicName;
    }

    public static string NormalizeStatKey(string text)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(text.Trim().ToLowerInvariant(), @"[+-]?\d+(?:[.,]\d+)?", "#");
        s = s.Replace("+#", "#");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    public PriceItem? FindExactItem(string nameOrBase, bool preferUnique = false)
    {
        if (RuToEnItem.TryGetValue(nameOrBase, out var en)) nameOrBase = en;
        return Current.Items.FirstOrDefault(i =>
            (i.IsUnique == preferUnique) &&
            (i.Name.Equals(nameOrBase, StringComparison.OrdinalIgnoreCase) ||
             i.BaseType.Equals(nameOrBase, StringComparison.OrdinalIgnoreCase)))
            ?? Current.Items.FirstOrDefault(i =>
                i.Name.Equals(nameOrBase, StringComparison.OrdinalIgnoreCase) ||
                i.BaseType.Equals(nameOrBase, StringComparison.OrdinalIgnoreCase));
    }
}
