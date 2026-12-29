using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using ExileCompanion.Modules.Threat;
using ExileCompanion.UI;

namespace ExileCompanion.Modules.PriceChecker;

public sealed record ParsedMod(string RawText, string Domain, string? TierBadge, string? StatId, double? Value, double? MinValue, bool Selected, bool IsDangerous, string ValueGrade = "normal", string? ImpactText = null);
public sealed record SmartStat(string Key, string Label, string StatType, string? StatId, double Value, double MinValue, bool Selected);
public sealed record TradeListing(string PriceText, string CurrencyKey, double PriceDiv, string AgeText, string Account, string TradeType);
public sealed record PriceBucket(string PriceText, string CurrencyKey, int Count);
public sealed record ChanceOutcome(string UniqueNameEn, string UniqueNameRu, string PriceText, string CurrencyKey, double PriceDiv, bool IsChanceable);

public sealed class ParsedItem
{
    public string RawText { get; set; } = "";
    public string ItemClass { get; set; } = "";
    public string? TradeCategory { get; set; }
    public string Rarity { get; set; } = "Rare";
    public string Name { get; set; } = "";
    public string BaseType { get; set; } = "";
    public string CanonicalBaseEn { get; set; } = "";
    public int ItemLevel { get; set; }
    public int Quality { get; set; }
    public int Sockets { get; set; }
    public int StackSize { get; set; } = 1;
    public int GemLevel { get; set; }
    public int WaystoneTier { get; set; }
    public int UsesRemaining { get; set; }
    public bool Corrupted { get; set; }
    public double TotalDps { get; set; }
    public double PhysDps { get; set; }
    public double ElemDps { get; set; }
    public double ChaosDps { get; set; }
    public int Armour { get; set; }
    public int Evasion { get; set; }
    public int EnergyShield { get; set; }
    public int Spirit { get; set; }
    public List<SmartStat> SmartStats { get; set; } = new();
    public List<ParsedMod> Mods { get; set; } = new();
    public List<string> DangerousModWarnings { get; set; } = new();
}

public sealed class SearchFilterOptions
{
    public int? MinIlvl { get; set; }
    public int? MinSockets { get; set; }
    public int? MinUses { get; set; }
    public string Corrupted { get; set; } = "any"; // any | false | true
    public string TradeStatus { get; set; } = "securable"; // securable | online
    public bool ExactBase { get; set; } = true; // true = exact BaseType, false = whole ItemClass category
}

public sealed class PriceCheckResult
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string CheckedAt { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public ParsedItem Item { get; set; } = new();
    public SearchFilterOptions AppliedFilters { get; set; } = new();
    public string Source { get; set; } = "cache";
    public string MarketPriceText { get; set; } = "—";
    public string MarketCurrencyKey { get; set; } = "";
    public double EstimatedDiv { get; set; }
    public string FastSalePriceText { get; set; } = "—";
    public string FastSaleCurrencyKey { get; set; } = "";
    public string StackTotalText { get; set; } = "";
    public string StackTotalCurrencyKey { get; set; } = "";
    public int ActiveFilterCount { get; set; }
    public int TotalMatches { get; set; }
    public string LiquidityBadge { get; set; } = "";
    public string ValueTag { get; set; } = ""; // Топ | Продать | Вендору
    public string? TradeUrl { get; set; }
    public string? WikiUrl { get; set; }
    public string? IconUrl { get; set; }
    public int RateLimitWaitSec { get; set; }
    public List<TradeListing> Listings { get; set; } = new();
    public List<PriceBucket> Histogram { get; set; } = new();
    public List<ChanceOutcome> ChanceOutcomes { get; set; } = new();
    public string CraftSummary { get; set; } = "";
    public string BuildMatchSummary { get; set; } = "";
    public int BuildMatchScore { get; set; }
    public string TabletMapSummary { get; set; } = "";
}

public static class ItemTextParser
{
    private static readonly string[] DefaultDangerTokens =
    {
        "не могут восстанавливать", "cannot regenerate",
        "максимальному сопротивлению", "maximum player resistances",
        "временные цепи", "temporal chains",
        "уязвимость к стихиям", "elemental weakness",
        "дополнительного урона в виде", "extra damage as",
        "шанса критического удара", "critical strike chance"
    };

    public static ParsedItem Parse(string raw, EconomySyncService eco, double statMult = 0.88, IEnumerable<string>? customDangerTokens = null)
    {
        var item = new ParsedItem { RawText = raw };
        var sections = raw.Replace("\r\n", "\n").Split("\n--------\n", StringSplitOptions.RemoveEmptyEntries);
        if (sections.Length == 0) return item;

        var headerLines = sections[0].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
        var nameLines = new List<string>();
        foreach (var line in headerLines)
        {
            if (line.StartsWith("Класс предмета:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase))
                item.ItemClass = line.Split(':', 2)[1].Trim();
            else if (line.StartsWith("Редкость:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase))
                item.Rarity = NormalizeRarity(line.Split(':', 2)[1].Trim());
            else
                nameLines.Add(line);
        }
        if (nameLines.Count >= 2) { item.Name = nameLines[0]; item.BaseType = nameLines[1]; }
        else if (nameLines.Count == 1) { item.Name = nameLines[0]; item.BaseType = nameLines[0]; }

        // Handles BOTH exact match AND longest-substring match for Magic items (e.g. Blue Precursor Tablets!)
        item.CanonicalBaseEn = eco.ResolveCanonicalBaseEn(item.BaseType, item.Rarity);
        item.TradeCategory = MapItemClassToTradeCategory(item.ItemClass);

        var dangerTokens = (customDangerTokens is not null && customDangerTokens.Any()) ? customDangerTokens.ToArray() : DefaultDangerTokens;
        bool isWaystone = item.ItemClass.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || item.ItemClass.Contains("Камни пути", StringComparison.OrdinalIgnoreCase) || item.CanonicalBaseEn.Contains("Waystone", StringComparison.OrdinalIgnoreCase);
        bool isTablet = item.ItemClass.Contains("Tablet", StringComparison.OrdinalIgnoreCase) || item.ItemClass.Contains("Плитк", StringComparison.OrdinalIgnoreCase) || item.CanonicalBaseEn.Contains("Tablet", StringComparison.OrdinalIgnoreCase);

        double physAvg = 0, fireAvg = 0, coldAvg = 0, lightAvg = 0, chaosAvg = 0, aps = 0;

        for (int s = 1; s < sections.Length; s++)
        {
            var lines = sections[s].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
            string? pendingTier = null;
            string pendingDomain = "explicit";

            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                if (line.Equals("Осквернено", StringComparison.OrdinalIgnoreCase) || line.Equals("Corrupted", StringComparison.OrdinalIgnoreCase))
                { item.Corrupted = true; continue; }

                if (TryExtractInt(line, "Уровень предмета:", "Item Level:", out var ilvl)) { item.ItemLevel = ilvl; continue; }
                if (TryExtractInt(line, "Качество:", "Quality:", out var qual)) { item.Quality = qual; continue; }
                if (TryExtractInt(line, "Размер стопки:", "Stack Size:", out var stackSz)) { item.StackSize = Math.Max(1, stackSz); continue; }
                if (TryExtractInt(line, "Уровень:", "Level:", out var gemLv)) { item.GemLevel = gemLv; continue; }
                if (TryExtractInt(line, "Уровень камня пути:", "Waystone Tier:", out var wt)) { item.WaystoneTier = wt; continue; }
                if (TryExtractInt(line, "Осталось использований:", "Uses remaining:", out var uses)) { item.UsesRemaining = uses; continue; }
                if (TryExtractInt(line, "Броня:", "Armour:", out var ar)) { item.Armour = ar; continue; }
                if (TryExtractInt(line, "Уклонение:", "Evasion Rating:", out var ev)) { item.Evasion = ev; continue; }
                if (TryExtractInt(line, "Энергетический щит:", "Energy Shield:", out var es)) { item.EnergyShield = es; continue; }
                if (TryExtractInt(line, "Дух:", "Spirit:", out var sp)) { item.Spirit = sp; continue; }
                if (line.StartsWith("Гнёзда:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Гнезда:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase))
                {
                    var after = line.Split(':', 2)[1];
                    item.Sockets = Regex.Matches(after, @"[SRGBWA]").Count;
                    continue;
                }

                if (line.StartsWith("Физический урон:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Physical Damage:", StringComparison.OrdinalIgnoreCase))
                { physAvg = ParseDamageAvg(line); continue; }
                if (line.StartsWith("Урон от огня:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Fire Damage:", StringComparison.OrdinalIgnoreCase))
                { fireAvg = ParseDamageAvg(line); continue; }
                if (line.StartsWith("Урон от холода:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Cold Damage:", StringComparison.OrdinalIgnoreCase))
                { coldAvg = ParseDamageAvg(line); continue; }
                if (line.StartsWith("Урон от молнии:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Lightning Damage:", StringComparison.OrdinalIgnoreCase))
                { lightAvg = ParseDamageAvg(line); continue; }
                if (line.StartsWith("Урон хаосом:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Chaos Damage:", StringComparison.OrdinalIgnoreCase))
                { chaosAvg = ParseDamageAvg(line); continue; }
                if (line.StartsWith("Атак в секунду:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Attacks per Second:", StringComparison.OrdinalIgnoreCase))
                { aps = ParseFirstDouble(line); continue; }

                if (line.StartsWith("{") && line.EndsWith("}"))
                {
                    bool isPrefix = line.Contains("Prefix", StringComparison.OrdinalIgnoreCase) || line.Contains("префикс", StringComparison.OrdinalIgnoreCase);
                    bool isSuffix = line.Contains("Suffix", StringComparison.OrdinalIgnoreCase) || line.Contains("суффикс", StringComparison.OrdinalIgnoreCase);
                    var tm = Regex.Match(line, @"(?:Tier|Уровень):\s*(\d+)", RegexOptions.IgnoreCase);
                    if (tm.Success && (isPrefix || isSuffix))
                        pendingTier = (isPrefix ? "P" : "S") + tm.Groups[1].Value;
                    if (line.Contains("Implicit", StringComparison.OrdinalIgnoreCase) || line.Contains("Собственное", StringComparison.OrdinalIgnoreCase)) pendingDomain = "implicit";
                    else if (line.Contains("Desecrated", StringComparison.OrdinalIgnoreCase) || line.Contains("Осквернён", StringComparison.OrdinalIgnoreCase) || line.Contains("Очернён", StringComparison.OrdinalIgnoreCase)) pendingDomain = "desecrated";
                    else if (line.Contains("Fractured", StringComparison.OrdinalIgnoreCase) || line.Contains("Расколот", StringComparison.OrdinalIgnoreCase)) pendingDomain = "fractured";
                    else if (line.Contains("Enchant", StringComparison.OrdinalIgnoreCase) || line.Contains("Зачаров", StringComparison.OrdinalIgnoreCase)) pendingDomain = "enchant";
                    else if (line.Contains("Rune", StringComparison.OrdinalIgnoreCase) || line.Contains("Рун", StringComparison.OrdinalIgnoreCase)) pendingDomain = "rune";
                    else pendingDomain = "explicit";
                    continue;
                }

                if (line.StartsWith("Требуется:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Requires:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Поместите", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Place ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Удерживайте", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Hold ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Нажмите", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Right click", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Clean Ctrl+Alt+C inline roll ranges like "71(65-74)%" or "23(20-24) до 37(31-38)" AND extract trailing domain tags!
                if (s >= 1)
                {
                    string modDomain = pendingDomain;
                    var cleanLine = CleanModLine(line, ref modDomain);
                    if (string.IsNullOrWhiteSpace(cleanLine)) continue;

                    // Skip non-mod metadata lines in section 1 unless it's a granted skill (e.g. "Дарует умение: Злость 18 уровня")
                    bool isGrantedSkill = cleanLine.StartsWith("Дарует умение:", StringComparison.OrdinalIgnoreCase) || cleanLine.StartsWith("Grants Skill:", StringComparison.OrdinalIgnoreCase);
                    if (s == 1 && !isGrantedSkill) continue;
                    if (isGrantedSkill) modDomain = "skill";

                    var statId = eco.FindStatId(modDomain, cleanLine);

                    // Try multiline stat match (78 entries in trade2_stats_ru.json span 2 lines)
                    if (statId is null && li + 1 < lines.Count && !lines[li + 1].StartsWith("{"))
                    {
                        string nextDom = modDomain;
                        var nextClean = CleanModLine(lines[li + 1], ref nextDom);
                        var combined = cleanLine + "\n" + nextClean;
                        var multiId = eco.FindStatId(modDomain, combined);
                        if (multiId is not null)
                        {
                            statId = multiId;
                            cleanLine = cleanLine + " " + nextClean;
                            li++;
                        }
                    }

                    bool hasDigits = Regex.IsMatch(cleanLine, @"\d");
                    if (statId is null && !hasDigits) continue;

                    double? val = hasDigits ? ParseModValue(cleanLine) : null;
                    bool exactLevelMod = isGrantedSkill || cleanLine.Contains("к уровню", StringComparison.OrdinalIgnoreCase) || cleanLine.Contains("to level of", StringComparison.OrdinalIgnoreCase);
                    double? minV = val.HasValue
                        ? (exactLevelMod ? val.Value : (val.Value > 0 ? Math.Floor(val.Value * statMult) : Math.Ceiling(val.Value * statMult)))
                        : null;

                    bool isDanger = isWaystone && dangerTokens.Any(tk => cleanLine.Contains(tk, StringComparison.OrdinalIgnoreCase));
                    if (isDanger) item.DangerousModWarnings.Add(cleanLine);

                    bool autoTabletMod = isTablet && !string.IsNullOrEmpty(statId) && IsHighValueTabletMod(cleanLine);
                    string grade = GradeMod(cleanLine, pendingTier, modDomain, isDanger);
                    item.Mods.Add(new ParsedMod(cleanLine, modDomain, pendingTier, statId, val, minV, autoTabletMod, isDanger, grade, null));
                    pendingTier = null;
                }
            }
        }

        if (aps > 0)
        {
            item.PhysDps = Math.Round(physAvg * aps, 1);
            item.ElemDps = Math.Round((fireAvg + coldAvg + lightAvg) * aps, 1);
            item.ChaosDps = Math.Round(chaosAvg * aps, 1);
            item.TotalDps = Math.Round(item.PhysDps + item.ElemDps + item.ChaosDps, 1);
        }

        if (!isTablet && item.Rarity != "Unique") BuildSmartStats(item, statMult);
        return item;
    }

    private static bool IsHighValueTabletMod(string line)
    {
        var t = line.ToLowerInvariant();
        return t.Contains("количеств") || t.Contains("quantity") ||
               t.Contains("редкост") || t.Contains("rarity") ||
               t.Contains("размер групп") || t.Contains("pack size") ||
               t.Contains("опыт") || t.Contains("experience") ||
               t.Contains("дополнительн") || t.Contains("additional") ||
               t.Contains("босс") || t.Contains("boss") ||
               t.Contains("редких монстр") || t.Contains("rare monster");
    }

    private static void BuildSmartStats(ParsedItem item, double mult)
    {
        double elemRes = 0, chaosRes = 0, totalLife = 0, totalAttr = 0, moveSpeed = 0;

        foreach (var m in item.Mods)
        {
            if (m.Domain == "rune") continue; // Inserted runes/soul cores are replaceable, don't mix into native roll search!
            var t = m.RawText.ToLowerInvariant();
            double v = m.Value ?? 0;
            if (v <= 0) continue;

            if (t.Contains("всем стихиям") || t.Contains("all elemental resistances")) elemRes += v * 3;
            else if (t.Contains("сопротивлению огн") || t.Contains("сопротивлению холод") || t.Contains("сопротивлению молни") ||
                     t.Contains("to fire resistance") || t.Contains("to cold resistance") || t.Contains("to lightning resistance"))
                elemRes += v;
            else if (t.Contains("сопротивлению хаос") || t.Contains("to chaos resistance"))
                chaosRes += v;

            if ((t.Contains("максимуму здоров") || t.Contains("to maximum life")) && !t.Contains("%"))
                totalLife += v;

            if (t.Contains("ко всем характеристикам") || t.Contains("to all attributes")) totalAttr += v * 3;
            else if (t.Contains("к силе") || t.Contains("к ловкости") || t.Contains("к интеллекту") ||
                     t.Contains("to strength") || t.Contains("to dexterity") || t.Contains("to intelligence"))
            {
                totalAttr += v;
                if (t.Contains("к силе") || t.Contains("to strength")) totalLife += Math.Floor(v * 0.5);
            }

            if (t.Contains("скорости передвижения") || t.Contains("movement speed"))
                moveSpeed += v;

            if ((t.Contains("к уровню") || t.Contains("to level of")) && !string.IsNullOrEmpty(m.StatId))
                item.SmartStats.Add(new SmartStat($"skill_{item.SmartStats.Count}", $"Ключ: {m.RawText}", "explicit", m.StatId, v, v, true));
        }

        if (item.TotalDps >= 80)
        {
            if (item.PhysDps > item.ElemDps * 1.3 && item.PhysDps >= 120)
                item.SmartStats.Add(new SmartStat("equip_pdps", $"Физ. УВС (pDPS): {item.PhysDps}", "equip", "pdps", item.PhysDps, Math.Floor(item.PhysDps * 0.90), true));
            else
                item.SmartStats.Add(new SmartStat("equip_dps", $"Общий УВС (DPS): {item.TotalDps}", "equip", "dps", item.TotalDps, Math.Floor(item.TotalDps * 0.90), true));
        }

        if (item.EnergyShield >= 120)
            item.SmartStats.Add(new SmartStat("equip_es", $"Энергощит (ES): {item.EnergyShield}", "equip", "es", item.EnergyShield, Math.Floor(item.EnergyShield * 0.90), item.EnergyShield >= 180));
        if (item.Evasion >= 300)
            item.SmartStats.Add(new SmartStat("equip_ev", $"Уклонение (EV): {item.Evasion}", "equip", "ev", item.Evasion, Math.Floor(item.Evasion * 0.90), item.Evasion >= 450));
        if (item.Armour >= 350)
            item.SmartStats.Add(new SmartStat("equip_ar", $"Броня (AR): {item.Armour}", "equip", "ar", item.Armour, Math.Floor(item.Armour * 0.90), item.Armour >= 500));
        if (item.Spirit >= 110)
            item.SmartStats.Add(new SmartStat("equip_spirit", $"Дух (Spirit): {item.Spirit}", "equip", "spirit", item.Spirit, Math.Floor(item.Spirit * 0.92), item.Spirit >= 130));

        if (elemRes >= 25)
            item.SmartStats.Add(new SmartStat("pseudo_eres", $"Σ Резисты стихий: +{elemRes:0}%", "pseudo", "pseudo.pseudo_total_elemental_resistance", elemRes, Math.Floor(elemRes * mult), elemRes >= 45));
        if (chaosRes >= 10)
            item.SmartStats.Add(new SmartStat("pseudo_cres", $"Резист хаосу: +{chaosRes:0}%", "pseudo", "pseudo.pseudo_total_chaos_resistance", chaosRes, Math.Floor(chaosRes * mult), chaosRes >= 15));
        if (totalLife >= 40)
            item.SmartStats.Add(new SmartStat("pseudo_life", $"Σ Макс. здоровье: +{totalLife:0}", "pseudo", "pseudo.pseudo_total_life", totalLife, Math.Floor(totalLife * mult), totalLife >= 60));
        if (totalAttr >= 25)
            item.SmartStats.Add(new SmartStat("pseudo_attr", $"Σ Атрибуты: +{totalAttr:0}", "pseudo", "pseudo.pseudo_total_attributes", totalAttr, Math.Floor(totalAttr * mult), totalAttr >= 40));
        if (moveSpeed >= 15)
            item.SmartStats.Add(new SmartStat("pseudo_ms", $"Скорость бега: +{moveSpeed:0}%", "pseudo", "pseudo.pseudo_increased_movement_speed", moveSpeed, Math.Floor(moveSpeed * 0.95), moveSpeed >= 25));

        if (!item.SmartStats.Any(s => s.Selected))
        {
            int picked = 0;
            for (int i = 0; i < item.Mods.Count && picked < 2; i++)
            {
                if (!string.IsNullOrEmpty(item.Mods[i].StatId) && item.Mods[i].Domain == "explicit")
                {
                    item.Mods[i] = item.Mods[i] with { Selected = true };
                    picked++;
                }
            }
        }
    }

    private static string NormalizeRarity(string r) => r.ToLowerInvariant() switch
    {
        "уникальный" or "unique" => "Unique",
        "редкий" or "rare" => "Rare",
        "волшебный" or "magic" => "Magic",
        "валюта" or "currency" => "Currency",
        "камень" or "gem" => "Gem",
        _ => "Normal"
    };

    private static bool TryExtractInt(string line, string ruPrefix, string enPrefix, out int value)
    {
        value = 0;
        if (!line.StartsWith(ruPrefix, StringComparison.OrdinalIgnoreCase) && !line.StartsWith(enPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var m = Regex.Match(line, @"\d+");
        return m.Success && int.TryParse(m.Value, out value);
    }

    private static double ParseDamageAvg(string line)
    {
        double total = 0;
        foreach (Match m in Regex.Matches(line, @"(\d+)\s*[-–]\s*(\d+)"))
            if (double.TryParse(m.Groups[1].Value, out var lo) && double.TryParse(m.Groups[2].Value, out var hi))
                total += (lo + hi) / 2.0;
        return total;
    }

    private static double ParseFirstDouble(string line)
    {
        var m = Regex.Match(line, @"\d+(?:[.,]\d+)?");
        return m.Success && double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    private static string CleanModLine(string rawLine, ref string domain)
    {
        var s = rawLine.Trim();
        // 1. Extract trailing domain tag like "(implicit)", "(fractured)", "(rune)", "(enchant)", "(desecrated)"
        var tagMatch = Regex.Match(s, @"\s*\((implicit|fractured|rune|enchant|desecrated|augmented|собственное|расколото|руна|зачаровано|осквернено|усилено)\)\s*$", RegexOptions.IgnoreCase);
        if (tagMatch.Success)
        {
            var tag = tagMatch.Groups[1].Value.ToLowerInvariant();
            if (tag is "implicit" or "собственное") domain = "implicit";
            else if (tag is "fractured" or "расколото") domain = "fractured";
            else if (tag is "rune" or "руна") domain = "rune";
            else if (tag is "enchant" or "зачаровано") domain = "enchant";
            else if (tag is "desecrated" or "осквернено") domain = "desecrated";
            s = s[..tagMatch.Index].Trim();
        }
        // 2. Strip Ctrl+Alt+C inline roll ranges: "71(65-74)%" -> "71%", "23(20-24) до 37(31-38)" -> "23 до 37"
        s = Regex.Replace(s, @"\(\s*[+-]?\d+(?:[.,]\d+)?\s*[-–—]\s*[+-]?\d+(?:[.,]\d+)?\s*\)", "");
        s = Regex.Replace(s, @"(?<=\d)\(\s*[+-]?\d+(?:[.,]\d+)?\s*\)", "");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static double? ParseModValue(string cleanLine)
    {
        // Range mod ("от 23 до 37" or "23 to 37"): Trade2 filters by AVERAGE (23+37)/2 = 30!
        var rm = Regex.Match(cleanLine, @"(?:от\s+|from\s+)?(-?\d+(?:[.,]\d+)?)\s*(?:до|to)\s*(-?\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);
        if (rm.Success &&
            double.TryParse(rm.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var lo) &&
            double.TryParse(rm.Groups[2].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var hi))
        {
            return Math.Round((lo + hi) / 2.0, 2);
        }
        var m = Regex.Match(cleanLine, @"-?\d+(?:[.,]\d+)?");
        return m.Success && double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static string GradeMod(string cleanLine, string? tierBadge, string domain, bool isDanger)
    {
        if (domain == "rune") return "rune";
        if (isDanger) return "low";
        var t = cleanLine.ToLowerInvariant();
        if (t.Contains("радиус света") || t.Contains("light radius") || t.Contains("требования к характеристикам") || t.Contains("attribute requirements") || t.Contains("за каждого убитого") || t.Contains("life on kill"))
            return "low";

        int tierNum = 0;
        if (!string.IsNullOrEmpty(tierBadge) && tierBadge.Length >= 2)
            int.TryParse(tierBadge[1..], out tierNum);

        bool isHighValueStat =
            t.Contains("к уровню") || t.Contains("to level of") ||
            t.Contains("скорости передвижения") || t.Contains("movement speed") ||
            t.Contains("союзники в вашем присутствии") || t.Contains("allies in your presence") ||
            t.Contains("увеличение физического урона") || t.Contains("increased physical damage") ||
            t.Contains("повышение скорости атаки") || t.Contains("increased attack speed") ||
            t.Contains("критического") || t.Contains("critical") ||
            t.Contains("дух") || t.Contains("spirit") ||
            t.Contains("сопротивлению") || t.Contains("resistance") ||
            t.Contains("максимуму здоровья") || t.Contains("maximum life") ||
            t.Contains("редкость находимых") || t.Contains("rarity of items");

        if (isHighValueStat && (tierNum == 0 || tierNum <= 3)) return "top";
        if (tierNum >= 5) return "low";
        return "normal";
    }

    private static string? MapItemClassToTradeCategory(string itemClass)
    {
        var c = (itemClass ?? "").ToLowerInvariant();
        if (c.Contains("скипетр") || c.Contains("sceptre")) return "weapon.sceptre";
        if (c.Contains("кинжал") || c.Contains("dagger")) return "weapon.dagger";
        if (c.Contains("жезл") || c.Contains("wand")) return "weapon.wand";
        if (c.Contains("посох") || c.Contains("quarterstaff")) return "weapon.warstaff";
        if (c.Contains("лук") || c.Contains("bow")) return "weapon.bow";
        if (c.Contains("арбалет") || c.Contains("самострел") || c.Contains("crossbow")) return "weapon.crossbow";
        if (c.Contains("кольц") || c.Contains("ring")) return "accessory.ring";
        if (c.Contains("амулет") || c.Contains("amulet")) return "accessory.amulet";
        if (c.Contains("пояс") || c.Contains("belt")) return "accessory.belt";
        if (c.Contains("сапог") || c.Contains("ботин") || c.Contains("boots")) return "armour.boots";
        if (c.Contains("перчат") || c.Contains("gloves")) return "armour.gloves";
        if (c.Contains("шлем") || c.Contains("helmet")) return "armour.helmet";
        if (c.Contains("доспех") || c.Contains("нательн") || c.Contains("body armour")) return "armour.chest";
        if (c.Contains("щит") || c.Contains("shield")) return "armour.shield";
        if (c.Contains("фокус") || c.Contains("focus")) return "armour.focus";
        if (c.Contains("колчан") || c.Contains("quiver")) return "armour.quiver";
        if (c.Contains("самоцвет") || c.Contains("jewel")) return "jewel";
        return null;
    }
}

public sealed class RateLimitGuard
{
    private readonly Queue<DateTime> _window = new();
    private readonly Dictionary<string, (DateTime ExpireAt, PriceCheckResult Result)> _cache = new();
    private DateTime _blockedUntil = DateTime.MinValue;
    public const int MaxRequestsPer600s = 22;

    public int RemainingRequests { get { Prune(); return Math.Max(0, MaxRequestsPer600s - _window.Count); } }
    private void Prune() { var now = DateTime.UtcNow; while (_window.Count > 0 && (now - _window.Peek()).TotalSeconds > 600) _window.Dequeue(); }

    public bool TryGetCached(string key, out PriceCheckResult? result)
    {
        result = null;
        if (_cache.TryGetValue(key, out var entry) && entry.ExpireAt > DateTime.UtcNow) { result = entry.Result; return true; }
        return false;
    }
    public void PutCache(string key, PriceCheckResult res) => _cache[key] = (DateTime.UtcNow.AddSeconds(180), res);

    public int GetWaitSeconds()
    {
        var now = DateTime.UtcNow;
        if (_blockedUntil > now) return (int)Math.Ceiling((_blockedUntil - now).TotalSeconds);
        Prune();
        return _window.Count >= MaxRequestsPer600s ? Math.Max(1, (int)Math.Ceiling(600 - (now - _window.Peek()).TotalSeconds)) : 0;
    }
    public void RecordRequest() => _window.Enqueue(DateTime.UtcNow);
    public void Record429(int retryAfterSec = 60) => _blockedUntil = DateTime.UtcNow.AddSeconds(Math.Max(15, retryAfterSec));
}

public sealed class PriceCheckerModule : ICompanionModule
{
    public string Id => "pricechecker";
    public string DisplayName => "Прайс-чекер";
    public string IconId => "scales";
    public int NavOrder => 30;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private ModuleContext _ctx = null!;
    private IHotkeyRegistry? _hotkeys;
    private PriceOverlayWindow? _overlay;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly RateLimitGuard _guard = new();
    private readonly List<PriceCheckResult> _history = new();
    private ParsedItem? _lastParsedItem;
    private SearchFilterOptions _lastFilterOpts = new();
    private Point _lastCursorPos;
    private long _checkSeq;

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ExileCompanion/2.0 (desktop-poe2-assistant)");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return Task.CompletedTask;
    }

    public void AttachOverlay(PriceOverlayWindow overlay)
    {
        _overlay = overlay;
        _overlay.OnHidden += () => _ctx.Events.Publish(new PriceOverlayOpenedEvent(false));
        _overlay.OnPositionSaved += (x, y) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            if (x < 0 && y < 0) { cfg.Remove("popupX"); cfg.Remove("popupY"); }
            else { cfg["popupX"] = x; cfg["popupY"] = y; }
            _ctx.Config.Save();
        };
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("pricecheck.getConfig", (_, _) => Task.FromResult<object?>(new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            history = _history.Take(50).ToList(),
            sessionTotalDiv = Math.Round(_history.Sum(h => h.EstimatedDiv), 2),
            rateLimitWaitSec = _guard.GetWaitSeconds(),
            rateLimitRemaining = _guard.RemainingRequests,
            rateLimitMax = RateLimitGuard.MaxRequestsPer600s
        }));

        ipc.Register("pricecheck.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            if (_hotkeys is not null) { _hotkeys.UnregisterOwner(Id); RegisterHotkeys(_hotkeys); }
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("pricecheck.getHistory", (_, _) => Task.FromResult<object?>(_history.Take(50).ToList()));
        ipc.Register("pricecheck.clearHistory", (_, _) => { _history.Clear(); return Task.FromResult<object?>(new { ok = true }); });

        ipc.Register("pricecheck.openTradeUrl", (payload, _) =>
        {
            var url = payload?.GetProperty("url").GetString();
            if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return Task.FromResult<object?>(new { opened = true });
        });

        ipc.Register("pricecheck.setPinned", (payload, _) =>
        {
            bool pinned = payload?.GetProperty("pinned").GetBoolean() ?? false;
            _overlay?.SetPinned(pinned);
            return Task.FromResult<object?>(new { pinned });
        });

        ipc.Register("pricecheck.resetPos", (_, _) => { _overlay?.ResetSavedPosition(); return Task.FromResult<object?>(new { ok = true }); });
        ipc.Register("pricecheck.dragStart", (_, _) => { _overlay?.StartDrag(); return Task.FromResult<object?>(new { ok = true }); });
        ipc.Register("pricecheck.dragMove", (_, _) => Task.FromResult<object?>(new { ok = true }));

        ipc.Register("pricecheck.closeOverlay", (_, _) =>
        {
            _overlay?.HideOverlay();
            _ctx.Events.Publish(new PriceOverlayOpenedEvent(false));
            return Task.FromResult<object?>(new { closed = true });
        });

        ipc.Register("pricecheck.recheck", async (payload, _) =>
        {
            if (_lastParsedItem is null) return new { ok = false };
            if (payload.HasValue)
            {
                var p = payload.Value;
                if (p.TryGetProperty("smartStates", out var smArr))
                {
                    var map = new Dictionary<string, (bool Sel, double Min)>();
                    foreach (var el in smArr.EnumerateArray())
                        map[el.GetProperty("key").GetString() ?? ""] = (el.GetProperty("selected").GetBoolean(), el.GetProperty("min").GetDouble());
                    _lastParsedItem.SmartStats = _lastParsedItem.SmartStats.Select(s =>
                        map.TryGetValue(s.Key, out var v) ? s with { Selected = v.Sel, MinValue = v.Min } : s).ToList();
                }
                if (p.TryGetProperty("modStates", out var mdArr))
                {
                    var map = new Dictionary<int, (bool Sel, double? Min)>();
                    foreach (var el in mdArr.EnumerateArray())
                    {
                        double? mv = el.TryGetProperty("min", out var me) && me.ValueKind == JsonValueKind.Number ? me.GetDouble() : null;
                        map[el.GetProperty("idx").GetInt32()] = (el.GetProperty("selected").GetBoolean(), mv);
                    }
                    _lastParsedItem.Mods = _lastParsedItem.Mods.Select((m, i) =>
                        map.TryGetValue(i, out var v) ? m with { Selected = v.Sel, MinValue = v.Min ?? m.MinValue } : m).ToList();
                }
                if (p.TryGetProperty("filters", out var fEl))
                {
                    _lastFilterOpts = new SearchFilterOptions
                    {
                        MinIlvl = fEl.TryGetProperty("minIlvl", out var il) && il.ValueKind == JsonValueKind.Number ? il.GetInt32() : null,
                        MinSockets = fEl.TryGetProperty("minSockets", out var sk) && sk.ValueKind == JsonValueKind.Number ? sk.GetInt32() : null,
                        MinUses = fEl.TryGetProperty("minUses", out var us) && us.ValueKind == JsonValueKind.Number ? us.GetInt32() : null,
                        Corrupted = fEl.TryGetProperty("corrupted", out var co) ? co.GetString() ?? "any" : "any",
                        TradeStatus = fEl.TryGetProperty("tradeStatus", out var ts) ? ts.GetString() ?? "securable" : "securable",
                        ExactBase = !fEl.TryGetProperty("exactBase", out var eb) || eb.GetBoolean()
                    };
                }
            }
            var res = await EstimateAsync(_lastParsedItem, _lastFilterOpts, forceTrade2: true);
            _overlay?.ShowResult(_lastCursorPos, res);
            return new { ok = true };
        });

        ipc.Register("pricecheck.checkClipboard", async (_, _) =>
        {
            string? clip = null;
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (string.IsNullOrWhiteSpace(clip)) return new { ok = false, message = "В буфере обмена нет текста предмета (нажмите Ctrl+C на предмете в игре)" };
            await ProcessItemTextAsync(clip, Cursor.Position, openWikiOnly: false);
            return new { ok = true };
        });

        ipc.Register("pricecheck.analyzeMods", async (_, _) =>
        {
            if (_lastParsedItem is null) return new { ok = false };
            var res = await AnalyzeModImpactsAsync(_lastParsedItem, _lastFilterOpts);
            _overlay?.ShowResult(_lastCursorPos, res);
            return new { ok = true };
        });

        ipc.Register("pricecheck.previewSample", (_, _) => { ShowSamplePreview(); return Task.FromResult<object?>(new { ok = true }); });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys)
    {
        _hotkeys = hotkeys;
        var cfg = _ctx.Config.GetModuleSection(Id);
        var key = cfg["hotkey"]?.GetValue<string>() ?? "D";
        uint mods = (uint)(cfg["modifiers"]?.GetValue<int>() ?? 2);
        uint vk = HotkeyManager.ParseVirtualKey(key);
        hotkeys.Register(Id, "Прайс-чекер", mods, vk, () => _ = TriggerFromGameAsync(vk, openWikiOnly: false));

        // Alt+W: instant PoE2DB / Wiki lookup (like Sidekick & Exiled Exchange 2)
        hotkeys.Register(Id, "PoE2DB Wiki", 1 /* Alt */, (uint)Keys.W, () => _ = TriggerFromGameAsync((uint)Keys.W, openWikiOnly: true));
    }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => new[]
    {
        new TrayMenuAction("Предпросмотр поп-апа Прайс-чекера", ShowSamplePreview)
    };

    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Active, "Ctrl+D");

    private void RecordHistory(PriceCheckResult res)
    {
        _history.Insert(0, res);
        if (_history.Count > 50) _history.RemoveRange(50, _history.Count - 50);
    }

    public void ShowSamplePreview()
    {
        const string sampleRaw = """
            Класс предмета: Кольца
            Редкость: Редкий
            Орлиный палец
            Железное кольцо
            --------
            Уровень предмета: 80
            --------
            { Свойство префикса "Энергичное" (Уровень: 2) }
            +84 к максимуму здоровья
            { Свойство суффикса "Печи" (Уровень: 2) }
            +38% к сопротивлению огню
            { Свойство суффикса "Шторма" (Уровень: 2) }
            +34% к сопротивлению молнии
            { Свойство суффикса "Изгнания" (Уровень: 2) }
            +23% к сопротивлению хаосу
            """;
        var item = ItemTextParser.Parse(sampleRaw, _ctx.Economy, 0.88);
        _lastParsedItem = item;
        _lastFilterOpts = new SearchFilterOptions();
        _lastCursorPos = Cursor.Position;
        var res = new PriceCheckResult
        {
            Item = item, AppliedFilters = _lastFilterOpts, Source = "trade2",
            MarketPriceText = "12.5", MarketCurrencyKey = "div", EstimatedDiv = 12.5,
            FastSalePriceText = "10.6", FastSaleCurrencyKey = "div",
            TotalMatches = 18, ValueTag = "Топ",
            LiquidityBadge = "Средняя (18 аналогов · умный поиск по Σ резистам и ХП)",
            TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(_ctx.Economy.Current.League)}",
            WikiUrl = "https://poe2db.tw/ru/Iron_Ring",
            Histogram = new() { new("11", "div", 2), new("12", "div", 5), new("13", "div", 6), new("15", "div", 4) },
            Listings = new()
            {
                new("11", "div", 11, "1 ч.", "ExileOne", "Выкуп"),
                new("12", "div", 12, "3 ч.", "CraftKing", "Выкуп"),
                new("12.5", "div", 12.5, "6 ч.", "ShadowBlade", "Выкуп"),
                new("14", "div", 14, "1 д.", "AtlasRunner", "Выкуп"),
                new("16", "div", 16, "2 д.", "VaultKeeper", "Выкуп")
            }
        };
        _overlay?.ShowResult(_lastCursorPos, res);
    }

    private static IntPtr FindPoe2MainWindow()
    {
        foreach (var nm in new[] { "PathOfExileSteam", "PathOfExile" })
        {
            foreach (var p in Process.GetProcessesByName(nm))
                if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
        }
        return IntPtr.Zero;
    }

    private async Task TriggerFromGameAsync(uint triggerVk, bool openWikiOnly)
    {
        bool poeFg = Win32Input.IsPoe2Foreground(new[] { "PathOfExileSteam", "PathOfExile" }, out _);
        bool overlayFg = _overlay is not null && _overlay.IsHandleCreated && Win32Input.GetForegroundWindow() == _overlay.Handle;

        if (!poeFg && !overlayFg) return;

        // Fix #5: if user pressed hotkey on a new item while our overlay had focus, return focus to PoE 2 cleanly!
        if (overlayFg)
        {
            var poeHwnd = FindPoe2MainWindow();
            if (poeHwnd == IntPtr.Zero) return;
            SetForegroundWindow(poeHwnd);
            await Task.Delay(75);
        }

        _ctx.Events.Publish(new PriceOverlayOpenedEvent(true));
        var cursorPos = Cursor.Position;

        string? prevClip = null;
        string? itemText = null;
        try
        {
            if (Clipboard.ContainsText())
            {
                var cur = Clipboard.GetText();
                // Do not restore old PoE item text back into clipboard
                if (!cur.StartsWith("Класс предмета:", StringComparison.OrdinalIgnoreCase) &&
                    !cur.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase))
                    prevClip = cur;
            }
            uint seq0 = GetClipboardSequenceNumber();
            await Task.Run(() => Win32Input.SendHardwareCopyChord(withAlt: true, triggerVk));
            for (int i = 0; i < 18 && GetClipboardSequenceNumber() == seq0; i++) await Task.Delay(20);
            if (GetClipboardSequenceNumber() == seq0)
            {
                await Task.Run(() => Win32Input.SendHardwareCopyChord(withAlt: false, triggerVk));
                for (int i = 0; i < 18 && GetClipboardSequenceNumber() == seq0; i++) await Task.Delay(20);
            }
            if (GetClipboardSequenceNumber() != seq0 && Clipboard.ContainsText())
                itemText = Clipboard.GetText();
        }
        finally
        {
            if (prevClip is not null) { try { Clipboard.SetText(prevClip); } catch { } }
        }

        if (string.IsNullOrWhiteSpace(itemText))
        {
            _ctx.Events.Publish(new PriceOverlayOpenedEvent(false));
            return;
        }

        await ProcessItemTextAsync(itemText, cursorPos, openWikiOnly);
    }

    private async Task ProcessItemTextAsync(string itemText, Point cursorPos, bool openWikiOnly)
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        double mult = cfg["statMinMultiplier"]?.GetValue<double>() ?? 0.88;
        var customDanger = (cfg["dangerousMapMods"]?.GetValue<string>() ?? "")
            .Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => s.Length > 2).ToList();

        var parsed = ItemTextParser.Parse(itemText, _ctx.Economy, mult, customDanger);
        string wikiQuery = !string.IsNullOrWhiteSpace(parsed.Name) && parsed.Rarity == "Unique" ? parsed.Name : parsed.CanonicalBaseEn;
        string wikiUrl = $"https://poe2db.tw/ru/search?q={Uri.EscapeDataString(wikiQuery)}";

        if (openWikiOnly)
        {
            Process.Start(new ProcessStartInfo(wikiUrl) { UseShellExecute = true });
            return;
        }

        long mySeq = Interlocked.Increment(ref _checkSeq);
        _lastParsedItem = parsed;
        _lastCursorPos = cursorPos;
        int? autoSockets = ComputeAutoMinSockets(parsed);
        _lastFilterOpts = new SearchFilterOptions
        {
            MinSockets = autoSockets,
            MinUses = parsed.UsesRemaining >= 5 ? Math.Max(1, parsed.UsesRemaining - 1) : null,
            TradeStatus = "securable"
        };

        _overlay?.ShowResult(cursorPos, new PriceCheckResult
        {
            Item = parsed, AppliedFilters = _lastFilterOpts, Source = "loading",
            MarketPriceText = "...", FastSalePriceText = "...",
            LiquidityBadge = "Умный поиск на Trade2...", WikiUrl = wikiUrl
        });

        var result = await EstimateAsync(parsed, _lastFilterOpts);
        if (Interlocked.Read(ref _checkSeq) != mySeq) return; // Superseded by a newer check!
        result.WikiUrl = wikiUrl;
        EnrichInsights(result);
        RecordHistory(result);
        bool isWs = parsed.WaystoneTier > 0 || parsed.ItemClass.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || parsed.ItemClass.Contains("Камни пути", StringComparison.OrdinalIgnoreCase);
        bool isTb = parsed.UsesRemaining > 0 || parsed.ItemClass.Contains("Tablet", StringComparison.OrdinalIgnoreCase) || parsed.ItemClass.Contains("Плитк", StringComparison.OrdinalIgnoreCase);
        _ctx.Events.Publish(new PriceCheckedEvent(
            string.IsNullOrWhiteSpace(parsed.Name) ? parsed.BaseType : parsed.Name,
            result.EstimatedDiv, isWs, isTb));
        _overlay?.ShowResult(cursorPos, result);
    }

    private void EnrichInsights(PriceCheckResult res)
    {
        var it = res.Item;
        if (it is null) return;

        bool isWaystone = it.WaystoneTier > 0 || it.ItemClass.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || it.ItemClass.Contains("Камни пути", StringComparison.OrdinalIgnoreCase);
        bool isTablet = it.UsesRemaining > 0 || it.ItemClass.Contains("Tablet", StringComparison.OrdinalIgnoreCase) || it.ItemClass.Contains("Плитк", StringComparison.OrdinalIgnoreCase);

        // 1. Оценка Waystones и Precursor Tablets по ключевым модам
        if (isTablet || isWaystone)
        {
            int score = 0;
            var perks = new List<string>();
            foreach (var m in it.Mods)
            {
                var low = m.RawText.ToLowerInvariant();
                if (low.Contains("количество предмет") || low.Contains("quantity of items") || low.Contains("item quantity")) { score += 35; perks.Add("Quantity"); }
                if (low.Contains("редкость предмет") || low.Contains("rarity of items") || low.Contains("item rarity")) { score += 25; perks.Add("Rarity"); }
                if (low.Contains("случайное свойство") || low.Contains("additional random")) { score += 30; perks.Add("+Mod"); }
                if (low.Contains("размер групп") || low.Contains("pack size")) { score += 20; perks.Add("PackSize"); }
                if (low.Contains("редких монстр") || low.Contains("rare monsters")) { score += 20; perks.Add("Rares"); }
                if (low.Contains("разлом") || low.Contains("breach") || low.Contains("ритуал") || low.Contains("ritual") || low.Contains("делириум") || low.Contains("delirium")) { score += 15; perks.Add("Лига"); }
            }
            if (isTablet && it.UsesRemaining >= 8) score += 15;
            if (isWaystone && it.WaystoneTier >= 15) score += 15;
            score = Math.Clamp(score, 0, 100);
            string grade = score >= 70 ? "ТОП" : (score >= 40 ? "ХОРОШАЯ" : "ОБЫЧНАЯ");
            string kind = isTablet ? "Плитка" : $"Карта T{it.WaystoneTier}";
            var perkTxt = perks.Count > 0 ? $" ({string.Join(" + ", perks.Distinct().Take(4))})" : "";
            res.TabletMapSummary = $"{kind}: {grade} [{score}/100]{perkTxt}";
        }

        // 2. Крафт-анализ (префиксы/суффиксы и открытые слоты для Rare/Magic экипировки)
        if (!isWaystone && !isTablet && it.Rarity is "Rare" or "Magic" && it.Mods.Count > 0)
        {
            var explicitMods = it.Mods.Where(m => m.Domain is "explicit" or "fractured" or "desecrated").ToList();
            int pCnt = explicitMods.Count(m => m.TierBadge != null && m.TierBadge.StartsWith("P", StringComparison.OrdinalIgnoreCase));
            int sCnt = explicitMods.Count(m => m.TierBadge != null && m.TierBadge.StartsWith("S", StringComparison.OrdinalIgnoreCase));
            int topTiers = explicitMods.Count(m => m.TierBadge is "P1" or "S1" or "P2" or "S2");
            int maxSlots = it.Rarity == "Magic" ? 2 : 6;

            if (pCnt > 0 || sCnt > 0)
            {
                int openP = Math.Max(0, (it.Rarity == "Magic" ? 1 : 3) - pCnt);
                int openS = Math.Max(0, (it.Rarity == "Magic" ? 1 : 3) - sCnt);
                string openTxt = (openP > 0 || openS > 0)
                    ? $"открыто: {openP}P / {openS}S (можно Exalt/Omen)"
                    : "6/6 забит";
                res.CraftSummary = $"Крафт: {pCnt}P + {sCnt}S · {openTxt}" + (topTiers > 0 ? $" · T1–T2: {topTiers}" : "");
            }
            else if (explicitMods.Count > 0)
            {
                int free = Math.Max(0, maxSlots - explicitMods.Count);
                res.CraftSummary = free > 0
                    ? $"Крафт: ~{explicitMods.Count}/{maxSlots} модов · есть свободные слоты ({free})"
                    : $"Крафт: {explicitMods.Count}/{maxSlots} модов (слоты заполнены)";
            }

            // 3. Сравнение с профилем билда (Build Compare)
            var cfg = _ctx.Config.GetModuleSection(Id);
            var buildProfile = cfg["buildProfile"]?.GetValue<string>() ?? "universal";
            var weights = GetBuildKeywords(buildProfile);
            int bScore = 0;
            var matchedTags = new List<string>();
            foreach (var m in it.Mods)
            {
                var low = m.RawText.ToLowerInvariant();
                foreach (var (kw, tag, pts) in weights)
                {
                    if (low.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        bScore += pts;
                        if (!matchedTags.Contains(tag)) matchedTags.Add(tag);
                        break;
                    }
                }
            }
            if (it.ItemLevel >= 82) bScore += 8;
            res.BuildMatchScore = Math.Clamp(bScore, 0, 100);
            if (res.BuildMatchScore > 0)
            {
                string verdict = res.BuildMatchScore >= 65 ? "Апгрейд / Топ под билд" : (res.BuildMatchScore >= 35 ? "Потенциал под билд" : "Слабо под билд");
                res.BuildMatchSummary = $"Билд ({BuildProfileTitle(buildProfile)}): {res.BuildMatchScore}/100 · {verdict}" +
                    (matchedTags.Count > 0 ? $" [{string.Join(", ", matchedTags.Take(4))}]" : "");
            }
        }
    }

    private static string BuildProfileTitle(string id) => id switch
    {
        "spell_es" => "Чары / ES",
        "attack_life" => "Атака / HP",
        "minion_spirit" => "Прислужники / Дух",
        "bow_crit" => "Лук / Крит",
        "melee_armour" => "Ближний бой",
        _ => "Универсальный"
    };

    private static (string Kw, string Tag, int Pts)[] GetBuildKeywords(string profile) => profile switch
    {
        "spell_es" => new[]
        {
            ("к уровню всех", "+Уровень чар", 30), ("to level of all", "+Spell Lvl", 30),
            ("энергетического щита", "ES", 22), ("energy shield", "ES", 22),
            ("скорость сотворения", "Cast Speed", 20), ("cast speed", "Cast Speed", 20),
            ("урона от чар", "Spell Dmg", 20), ("spell damage", "Spell Dmg", 20),
            ("крит", "Крит", 18), ("critical", "Crit", 18),
            ("сопротивлен", "Резист", 14), ("resistance", "Res", 14),
            ("скорость передвижен", "MS", 22), ("movement speed", "MS", 22),
            ("максимуму ман", "Мана", 12), ("maximum mana", "Mana", 12)
        },
        "minion_spirit" => new[]
        {
            ("дух", "Дух", 30), ("spirit", "Spirit", 30),
            ("прислужник", "Прислужники", 28), ("minion", "Minions", 28),
            ("к уровню всех", "+Уровень", 26), ("to level of all", "+Lvl", 26),
            ("энергетического щита", "ES", 18), ("максимуму здоров", "HP", 18),
            ("сопротивлен", "Резист", 15), ("скорость передвижен", "MS", 20)
        },
        "bow_crit" => new[]
        {
            ("к уровню всех", "+Уровень", 28), ("физического урона", "Физ урон", 24),
            ("скорость атаки", "AS", 22), ("attack speed", "AS", 22),
            ("крит", "Крит", 24), ("critical", "Crit", 24),
            ("уклонен", "Уклонение", 16), ("evasion", "Evasion", 16),
            ("максимуму здоров", "HP", 18), ("сопротивлен", "Резист", 14),
            ("скорость передвижен", "MS", 22)
        },
        "melee_armour" => new[]
        {
            ("физического урона", "Физ урон", 26), ("скорость атаки", "AS", 22),
            ("к уровню всех", "+Уровень", 24), ("максимуму здоров", "HP", 22),
            ("брон", "Броня", 18), ("armour", "Armour", 18),
            ("сопротивлен", "Резист", 16), ("скорость передвижен", "MS", 20)
        },
        _ => new[]
        {
            ("к уровню всех", "+Уровень", 28), ("to level of all", "+Lvl", 28),
            ("скорость передвижен", "MS", 24), ("movement speed", "MS", 24),
            ("дух", "Дух", 22), ("spirit", "Spirit", 22),
            ("максимуму здоров", "HP", 18), ("maximum life", "HP", 18),
            ("энергетического щита", "ES", 18), ("energy shield", "ES", 18),
            ("крит", "Крит", 18), ("critical", "Crit", 18),
            ("сопротивлен", "Резист", 15), ("resistance", "Res", 15),
            ("редкость найденных", "IIR", 16), ("rarity of items", "IIR", 16)
        }
    };

    private static double ReadDoubleCfg(System.Text.Json.Nodes.JsonObject cfg, string key, double fallback)
    {
        var raw = cfg[key]?.ToJsonString()?.Trim('"');
        return double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;
    }

    private async Task<PriceCheckResult> EstimateAsync(ParsedItem item, SearchFilterOptions opts, bool forceTrade2 = false)
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        double discount = Math.Clamp(ReadDoubleCfg(cfg, "fastSaleDiscountPercent", 15.0), 0, 50) / 100.0;
        var league = _ctx.Economy.Current.League;
        string wikiUrl = $"https://poe2db.tw/ru/search?q={Uri.EscapeDataString(item.Rarity == "Unique" ? item.Name : item.CanonicalBaseEn)}";

        // Path 0: White (Normal) Base Item -> Instant Orb of Chance Advisor
        if (!forceTrade2 && item.Rarity == "Normal" && !string.IsNullOrWhiteSpace(item.CanonicalBaseEn))
        {
            var outcomes = _ctx.Economy.Current.Items
                .Where(u => u.IsUnique && u.BaseType.Equals(item.CanonicalBaseEn, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(u => u.PriceDivine)
                .Select(u =>
                {
                    var ruName = _ctx.Economy.EnToRuItem.TryGetValue(u.Name, out var rn) ? rn : u.Name;
                    var (pt, ck) = FormatPricePair(u.PriceDivine, _ctx.Economy.Current);
                    return new ChanceOutcome(u.Name, ruName, pt, ck, u.PriceDivine, u.IsChanceable);
                }).ToList();

            var chanceable = outcomes.Where(o => o.IsChanceable).ToList();
            var top = chanceable.FirstOrDefault() ?? outcomes.FirstOrDefault();
            var verdict = chanceable.Count > 0 && top!.PriceDiv >= 10.0
                ? $"ТОП ШАНС-БАЗА! Макс. уник: {top.PriceText} {top.CurrencyKey}"
                : chanceable.Count > 0 ? $"Можно шансить ({chanceable.Count} уник.)"
                : outcomes.Count > 0 ? "Уники этой базы не падают со Сферы удачи" : "Нет уников со Сферы удачи";

            return new PriceCheckResult
            {
                Item = item, AppliedFilters = opts, Source = "chance", WikiUrl = wikiUrl,
                MarketPriceText = chanceable.Count > 0 ? chanceable[0].PriceText : "Нет",
                MarketCurrencyKey = chanceable.Count > 0 ? chanceable[0].CurrencyKey : "",
                FastSalePriceText = item.Quality >= 21 || item.Sockets >= 2 ? "Exceptional!" : (item.ItemLevel >= 82 ? $"Крафт i{item.ItemLevel}" : "Обычная"),
                LiquidityBadge = verdict, ChanceOutcomes = outcomes,
                TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
            };
        }

        // Path A: Instant local cache for ALL exchange items (Currency, Fragments, Runes, SoulCores, Essences, UncutGems, etc.) + non-corrupted Uniques
        if (!forceTrade2 && (item.Rarity is "Currency" or "Gem" || (item.Rarity == "Unique" && !item.Corrupted && item.Sockets < 2) || (item.Rarity == "Normal" && item.TradeCategory is null)))
        {
            PriceItem? cached = null;
            if (item.Rarity == "Gem" && item.GemLevel > 0 && !string.IsNullOrWhiteSpace(item.CanonicalBaseEn))
                cached = _ctx.Economy.FindExactItem($"{item.CanonicalBaseEn} (Level {item.GemLevel})", preferUnique: false);
            cached ??= _ctx.Economy.FindExactItem(item.Rarity == "Unique" ? item.Name : item.BaseType, item.Rarity == "Unique");

            if (cached is not null && (item.Rarity == "Unique" || !cached.IsUnique))
            {
                var (mp, mck) = FormatPricePair(cached.PriceDivine, _ctx.Economy.Current);
                var (fp, fck) = FormatPricePair(cached.PriceDivine * (1.0 - discount), _ctx.Economy.Current);
                string stackTxt = "", stackCur = "";
                if (item.StackSize > 1)
                    (stackTxt, stackCur) = FormatPricePair(cached.PriceDivine * item.StackSize, _ctx.Economy.Current);

                return new PriceCheckResult
                {
                    Item = item, AppliedFilters = opts, Source = "cache", WikiUrl = wikiUrl,
                    MarketPriceText = mp, MarketCurrencyKey = mck, EstimatedDiv = cached.PriceDivine * Math.Max(1, item.StackSize),
                    FastSalePriceText = fp, FastSaleCurrencyKey = fck,
                    StackTotalText = stackTxt, StackTotalCurrencyKey = stackCur,
                    ValueTag = ComputeValueTag(cached.PriceDivine * Math.Max(1, item.StackSize), _ctx.Economy.Current),
                    LiquidityBadge = cached.IsUnique
                        ? "poe2scout (кэш · отметьте роллы и ↻ для Trade2)"
                        : $"poe.ninja ({cached.Category} · кэш · 0 запросов)",
                    IconUrl = cached.IconUrl,
                    TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
                };
            }
        }

        // Path B: Live Trade2 with Full Filters (SmartStats + Exact Mods + Equipment + Misc/Map/Type Filters)
        var statFilters = new List<object>();
        var eqFilters = new Dictionary<string, object>();
        var miscFilters = new Dictionary<string, object>();
        var mapFilters = new Dictionary<string, object>();
        var typeFilters = new Dictionary<string, object>();

        foreach (var s in item.SmartStats.Where(x => x.Selected))
        {
            if (s.StatType == "equip" && !string.IsNullOrEmpty(s.StatId))
                eqFilters[s.StatId] = new { min = s.MinValue };
            else if (!string.IsNullOrEmpty(s.StatId))
                statFilters.Add(new { id = s.StatId, value = new { min = s.MinValue } });
        }

        foreach (var m in item.Mods.Where(x => x.Selected && !string.IsNullOrEmpty(x.StatId)))
        {
            if (m.MinValue.HasValue && m.MinValue.Value != 0)
                statFilters.Add(new { id = m.StatId, value = new { min = m.MinValue.Value } });
            else
                statFilters.Add(new { id = m.StatId });
        }

        if (opts.MinIlvl is > 0) typeFilters["ilvl"] = new { min = opts.MinIlvl.Value };
        if (opts.MinSockets is > 0) eqFilters["total_augment_sockets"] = new { min = opts.MinSockets.Value };
        if (opts.MinUses is > 0) statFilters.Add(new { id = "pseudo.pseudo_number_of_uses_remaining", value = new { min = opts.MinUses.Value } });
        if (opts.Corrupted == "true") miscFilters["corrupted"] = new { option = "true" };
        else if (opts.Corrupted == "false") miscFilters["corrupted"] = new { option = "false" };
        if (item.WaystoneTier > 0) mapFilters["map_tier"] = new { min = item.WaystoneTier };
        if (item.Rarity == "Gem" && item.GemLevel > 0) miscFilters["gem_level"] = new { min = item.GemLevel };
        if (item.Rarity == "Gem" && item.Quality >= 10) typeFilters["quality"] = new { min = item.Quality };
        if (item.Rarity == "Unique") typeFilters["rarity"] = new { option = "unique" };
        else if (!opts.ExactBase && !string.IsNullOrEmpty(item.TradeCategory)) typeFilters["category"] = new { option = item.TradeCategory };

        int activeFilters = statFilters.Count + eqFilters.Count + miscFilters.Count + mapFilters.Count + (opts.MinIlvl is > 0 ? 1 : 0);

        // Full collision-free cache key — NEVER reuse stale Item from cache!
        var cacheKey = $"{league}|{(opts.ExactBase ? item.CanonicalBaseEn : item.TradeCategory)}|{item.Rarity}|{opts.TradeStatus}|{opts.Corrupted}|{opts.MinIlvl}|{opts.MinSockets}|{opts.MinUses}|{item.WaystoneTier}|{item.GemLevel}|{JsonSerializer.Serialize(eqFilters)}|{JsonSerializer.Serialize(statFilters)}";
        if (_guard.TryGetCached(cacheKey, out var cachedRes) && cachedRes is not null)
        {
            return new PriceCheckResult
            {
                Item = item,
                AppliedFilters = opts,
                Source = cachedRes.Source,
                MarketPriceText = cachedRes.MarketPriceText,
                MarketCurrencyKey = cachedRes.MarketCurrencyKey,
                EstimatedDiv = cachedRes.EstimatedDiv,
                FastSalePriceText = cachedRes.FastSalePriceText,
                FastSaleCurrencyKey = cachedRes.FastSaleCurrencyKey,
                ActiveFilterCount = activeFilters,
                TotalMatches = cachedRes.TotalMatches,
                LiquidityBadge = cachedRes.LiquidityBadge,
                ValueTag = cachedRes.ValueTag,
                TradeUrl = cachedRes.TradeUrl,
                WikiUrl = wikiUrl,
                IconUrl = cachedRes.IconUrl,
                RateLimitWaitSec = cachedRes.RateLimitWaitSec,
                Listings = cachedRes.Listings,
                Histogram = cachedRes.Histogram,
                ChanceOutcomes = cachedRes.ChanceOutcomes
            };
        }

        int wait = _guard.GetWaitSeconds();
        if (wait > 0)
        {
            return new PriceCheckResult
            {
                Item = item, AppliedFilters = opts, Source = "ratelimit", RateLimitWaitSec = wait, WikiUrl = wikiUrl,
                ActiveFilterCount = activeFilters,
                MarketPriceText = "Лимит", FastSalePriceText = $"{wait} с",
                LiquidityBadge = "Откройте поиск в браузере",
                TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
            };
        }

        try
        {
            var queryDict = new Dictionary<string, object>
            {
                ["status"] = new { option = opts.TradeStatus == "online" ? "online" : "securable" },
                ["stats"] = new[] { new { type = "and", filters = statFilters } }
            };

            if (item.Rarity == "Unique" && !string.IsNullOrEmpty(item.Name))
            {
                var normName = item.Name.Replace('ё', 'е').Replace('Ё', 'Е');
                var enName = _ctx.Economy.RuToEnItem.TryGetValue(item.Name, out var unEn) ? unEn
                    : (_ctx.Economy.RuToEnItem.TryGetValue(normName, out var unEn2) ? unEn2 : item.Name);
                queryDict["name"] = enName;
            }
            if ((opts.ExactBase || string.IsNullOrEmpty(item.TradeCategory)) && !string.IsNullOrWhiteSpace(item.CanonicalBaseEn))
                queryDict["type"] = item.CanonicalBaseEn;

            var allFilters = new Dictionary<string, object>();
            if (typeFilters.Count > 0) allFilters["type_filters"] = new { filters = typeFilters };
            if (eqFilters.Count > 0) allFilters["equipment_filters"] = new { filters = eqFilters };
            if (miscFilters.Count > 0) allFilters["misc_filters"] = new { filters = miscFilters };
            if (mapFilters.Count > 0) allFilters["map_filters"] = new { filters = mapFilters };
            if (allFilters.Count > 0) queryDict["filters"] = allFilters;

            var payloadJson = JsonSerializer.Serialize(new { query = queryDict, sort = new { price = "asc" } });
            _guard.RecordRequest();
            var resp = await _http.PostAsync(
                $"https://www.pathofexile.com/api/trade2/search/poe2/{Uri.EscapeDataString(league)}",
                new StringContent(payloadJson, Encoding.UTF8, "application/json"));

            var searchJson = await resp.Content.ReadAsStringAsync();
            try
            {
                File.WriteAllText(Path.Combine(_ctx.Config.DataDir, "pricechecker_last.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] HTTP {(int)resp.StatusCode} | Item='{item.Name}' / '{item.BaseType}' -> '{item.CanonicalBaseEn}' (Sockets={item.Sockets})\nREQ: {payloadJson}\nRES: {(searchJson.Length > 600 ? searchJson[..600] : searchJson)}\n",
                    Encoding.UTF8);
            }
            catch { }

            if ((int)resp.StatusCode == 429)
            {
                _guard.Record429(60);
                return new PriceCheckResult
                {
                    Item = item, AppliedFilters = opts, Source = "ratelimit", RateLimitWaitSec = 60, WikiUrl = wikiUrl,
                    ActiveFilterCount = activeFilters,
                    MarketPriceText = "429", FastSalePriceText = "60 с",
                    TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new PriceCheckResult
                {
                    Item = item, AppliedFilters = opts, Source = "offline", WikiUrl = wikiUrl,
                    ActiveFilterCount = activeFilters,
                    MarketPriceText = $"HTTP {(int)resp.StatusCode}", FastSalePriceText = "—",
                    LiquidityBadge = "Снимите 1–2 галочки и нажмите ↻ Пересчитать",
                    TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
                };
            }

            using var sdoc = JsonDocument.Parse(searchJson);
            var qid = sdoc.RootElement.GetProperty("id").GetString() ?? "";
            var total = sdoc.RootElement.TryGetProperty("total", out var tot) ? tot.GetInt32() : 0;
            var ids = sdoc.RootElement.GetProperty("result").EnumerateArray().Take(10).Select(x => x.GetString()!).ToList();

            var listings = new List<TradeListing>();
            if (ids.Count > 0)
            {
                _guard.RecordRequest();
                var fetchRaw = await _http.GetStringAsync($"https://www.pathofexile.com/api/trade2/fetch/{string.Join(",", ids)}?query={qid}&realm=poe2");
                using var fdoc = JsonDocument.Parse(fetchRaw);
                var ownAcc = _ctx.Config.GetSection("general")["ownAccountName"]?.GetValue<string>() ?? "";
                bool exclOwn = cfg["excludeOwnAccount"]?.GetValue<bool>() ?? true;
                var seenAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var r in fdoc.RootElement.GetProperty("result").EnumerateArray())
                {
                    var listing = r.GetProperty("listing");
                    var acc = listing.TryGetProperty("account", out var aEl) && aEl.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (exclOwn && !string.IsNullOrEmpty(ownAcc) && acc.Equals(ownAcc, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Anti-price-fixer: max 1 listing per seller account
                    if (!string.IsNullOrEmpty(acc) && !seenAccounts.Add(acc))
                        continue;
                    if (!listing.TryGetProperty("price", out var price)) continue;
                    double amt = price.GetProperty("amount").GetDouble();
                    string cur = price.GetProperty("currency").GetString() ?? "exalted";
                    string ckey = ShortCur(cur);
                    double divVal = ckey == "div" ? amt
                        : ckey == "mirror" ? amt * 500.0
                        : ckey == "c" ? amt / Math.Max(1, _ctx.Economy.Current.DivineToChaos)
                        : ckey == "ex" ? amt / Math.Max(1, _ctx.Economy.Current.DivineToExalted)
                        : (amt * 0.2) / Math.Max(1, _ctx.Economy.Current.DivineToExalted);
                    string age = FormatAge(listing.TryGetProperty("indexed", out var ix) ? ix.GetString() : null);
                    listings.Add(new TradeListing($"{amt:0.#}", ckey, divVal, age, acc, opts.TradeStatus == "online" ? "Онлайн" : "Выкуп"));
                }
            }

            listings = listings.OrderBy(l => l.PriceDiv).ToList();

            // Build compact price distribution buckets (histogram)
            var histogram = listings
                .GroupBy(l => (l.PriceText, l.CurrencyKey))
                .Select(g => new PriceBucket(g.Key.PriceText, g.Key.CurrencyKey, g.Count()))
                .Take(5).ToList();

            string liq = total >= 30 ? $"Высокая ({total} аналогов)" : total >= 5 ? $"Средняя ({total} аналогов)" : total > 0 ? $"Редкий ({total})" : "Нет аналогов — ослабьте фильтры";
            if (activeFilters == 0 && item.Rarity is "Rare" or "Magic")
                liq = $"⚠ Нет фильтров модов — показана цена пустой базы ({total})";

            var res = new PriceCheckResult
            {
                Item = item, AppliedFilters = opts, Source = "trade2", TotalMatches = total, WikiUrl = wikiUrl,
                ActiveFilterCount = activeFilters,
                TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}/{qid}",
                Listings = listings.Take(6).ToList(),
                Histogram = histogram,
                LiquidityBadge = liq
            };

            if (listings.Count > 0)
            {
                // Anti-price-fixer outlier trim: drop listings cheaper than 35% of the 5th listing when >= 4 sellers exist
                var clean = listings;
                if (listings.Count >= 4)
                {
                    double refPrice = listings[Math.Min(4, listings.Count - 1)].PriceDiv;
                    var filtered = listings.Where(l => l.PriceDiv >= refPrice * 0.35).ToList();
                    if (filtered.Count >= 2) clean = filtered;
                }
                var sample = clean.Count >= 5 ? clean.Skip(1).Take(4).ToList() : clean;
                double medDiv = sample[sample.Count / 2].PriceDiv;
                res.EstimatedDiv = Math.Round(medDiv, 2);
                res.ValueTag = ComputeValueTag(medDiv, _ctx.Economy.Current);
                (res.MarketPriceText, res.MarketCurrencyKey) = FormatPricePair(medDiv, _ctx.Economy.Current);
                (res.FastSalePriceText, res.FastSaleCurrencyKey) = FormatPricePair(medDiv * (1 - discount), _ctx.Economy.Current);
            }

            _guard.PutCache(cacheKey, res);
            return res;
        }
        catch
        {
            return new PriceCheckResult
            {
                Item = item, AppliedFilters = opts, Source = "offline", WikiUrl = wikiUrl,
                ActiveFilterCount = activeFilters,
                MarketPriceText = "Нет связи", FastSalePriceText = "—",
                TradeUrl = $"https://ru.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}"
            };
        }
    }

    public async Task<string> RunSelfTestAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== ExileCompanion PriceChecker v4.1 Self-Test ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
        var cases = new (string Label, string Raw, bool LiveTrade)[]
        {
            ("1. Sceptre 2S (user screenshot Ctrl+Alt+C)", """
                Класс предмета: Скипетры
                Редкость: Редкий
                Беспамятная песня
                Скипетр предвестия
                --------
                Качество: +20% (augmented)
                Дух: 100
                Гнёзда: S S
                --------
                Уровень предмета: 83
                --------
                Дарует умение: Злость 18 уровня
                --------
                { Свойство префикса "Приказывающее" (Уровень: 4) }
                Союзники в вашем присутствии наносят увеличенный на 71(65-74)% урон
                { Свойство префикса "Пылающее" (Уровень: 2) }
                Союзники в вашем присутствии наносят от 23(20-24) до 37(31-38) дополнительного урона от огня атаками
                { Свойство суффикса "Жестокости" (Уровень: 3) }
                20(18-22)% увеличение дополнительного критического урона союзников в вашем присутствии
                { Свойство суффикса "Рвения" (Уровень: 2) }
                12(10-14)% повышение скорости атаки компаньонов
                --------
                Осквернено
                """, true),
            ("1b. Rathpith Globe 2S Corrupted (Сфера мёртвых)", """
                Класс предмета: Фокусы
                Редкость: Уникальный
                Сфера мёртвых
                Священный фокус
                --------
                Качество: +20% (augmented)
                Энергетический щит: 235 (augmented)
                Гнёзда: S S
                --------
                Уровень предмета: 81
                --------
                Умения жертвуют 10% вашего здоровья при применении
                4% увеличение урона чарами за каждые 100 максимума здоровья
                --------
                Осквернено
                """, true),
            ("2. Rare Dagger (pDPS + flat range)", """
                Класс предмета: Кинжалы
                Редкость: Редкий
                Почётный секач
                Серповидный кинжал
                --------
                Качество: +20%
                Физический урон: 146-256
                Атак в секунду: 2.25
                --------
                Уровень предмета: 80
                --------
                { Свойство префикса (Уровень: 4) }
                133(120-139)% увеличение физического урона
                { Свойство префикса (Уровень: 3) }
                Добавляет от 23(20-25) до 29(27-32) физического урона
                { Свойство суффикса (Уровень: 2) }
                25(23-27)% повышение скорости атаки
                """, false),
            ("3. Rare Ring (3 res + life + flat)", """
                Класс предмета: Кольца
                Редкость: Редкий
                Орлиный палец
                Железное кольцо
                --------
                Уровень предмета: 80
                --------
                { Свойство префикса (Уровень: 2) }
                +84(80-89) к максимуму здоровья
                { Свойство суффикса (Уровень: 2) }
                +38(36-40)% к сопротивлению огню
                { Свойство суффикса (Уровень: 2) }
                +34(31-35)% к сопротивлению молнии
                { Свойство суффикса (Уровень: 2) }
                +23(20-24)% к сопротивлению хаосу
                """, false),
            ("4. Rare Boots (ES + MS + Res)", """
                Класс предмета: Сапоги
                Редкость: Редкий
                Шаг бури
                Сапоги колдуна
                --------
                Энергетический щит: 245
                --------
                Уровень предмета: 82
                --------
                { Свойство префикса (Уровень: 1) }
                30(30)% повышение скорости передвижения
                { Свойство суффикса (Уровень: 2) }
                +38(36-40)% к сопротивлению холоду
                """, false),
            ("5. Unique Belt (Ingenuity)", """
                Класс предмета: Пояса
                Редкость: Уникальный
                Остроумие
                Пояс с инструментами
                --------
                Уровень предмета: 82
                --------
                68(40-80)% усиление эффекта надетых колец
                """, false),
            ("6. Magic Precursor Tablet (Breach)", """
                Класс предмета: Плитки
                Редкость: Волшебный
                Богатая Плитка Предтеч Разлома изобилия
                --------
                Осталось использований: 10
                --------
                { Свойство префикса }
                В областях в радиусе действия увеличено количество находимых предметов на 14(10-15)%
                """, false),
            ("7. Rare T15 Waystone (Dangerous Mods)", """
                Класс предмета: Камни пути
                Редкость: Редкий
                Древний путь
                Камень пути (уровень 15)
                --------
                Уровень камня пути: 15
                --------
                { Свойство префикса }
                Игроки не могут восстанавливать здоровье, ману или энергетический щит
                { Свойство суффикса }
                На игроков действуют Временные цепи
                """, false),
            ("8. Currency Stack (14x Divine Orb)", """
                Класс предмета: Валюта
                Редкость: Валюта
                Божественная сфера
                --------
                Размер стопки: 14/20
                """, false),
            ("9. Uncut Skill Gem Level 20", """
                Класс предмета: Камни умений
                Редкость: Камень
                Неогранённый камень умений
                --------
                Уровень: 20
                """, false),
            ("10. Normal Chance Base (Heavy Belt)", """
                Класс предмета: Пояса
                Редкость: Обычный
                Тяжёлый пояс
                --------
                Уровень предмета: 82
                """, false)
        };

        foreach (var (label, raw, live) in cases)
        {
            var p = ItemTextParser.Parse(raw, _ctx.Economy, 0.88);
            int matched = p.Mods.Count(m => !string.IsNullOrEmpty(m.StatId));
            sb.AppendLine($"\n[{label}] Base='{p.CanonicalBaseEn}' Cat='{p.TradeCategory}' Rarity={p.Rarity} Mods={matched}/{p.Mods.Count} Smart={p.SmartStats.Count} Danger={p.DangerousModWarnings.Count} Stack={p.StackSize} GemLv={p.GemLevel}");
            foreach (var m in p.Mods)
                sb.AppendLine($"   {(m.StatId is not null ? "OK " : "MISS")} [{m.Domain}] '{m.RawText}' -> {m.StatId ?? "null"} (val={m.Value}, min={m.MinValue}, sel={m.Selected})");

            if (live)
            {
                var autoSock = ComputeAutoMinSockets(p);
                if (p.Rarity == "Rare")
                {
                    p.SmartStats = p.SmartStats.Select(s => s with { Selected = false }).ToList();
                    p.Mods = p.Mods.Select(m => m with { Selected = m.StatId == "explicit.stat_1798257884" }).ToList();
                }
                var res = await EstimateAsync(p, new SearchFilterOptions { ExactBase = true, MinSockets = autoSock, TradeStatus = "securable" }, forceTrade2: true);
                sb.AppendLine($"   LIVE TRADE2 (MinSockets={autoSock}) -> Market={res.MarketPriceText} {res.MarketCurrencyKey} | Fast={res.FastSalePriceText} {res.FastSaleCurrencyKey} | Matches={res.TotalMatches} | ActiveFilters={res.ActiveFilterCount} | Listings={res.Listings.Count}");
            }
            else if (p.Rarity is "Currency" or "Unique" or "Normal" or "Gem")
            {
                var res = await EstimateAsync(p, new SearchFilterOptions(), forceTrade2: false);
                sb.AppendLine($"   CACHE/CHANCE -> Source={res.Source} | Market={res.MarketPriceText} {res.MarketCurrencyKey} | Stack={res.StackTotalText} {res.StackTotalCurrencyKey} | Badge={res.LiquidityBadge}");
            }
        }
        return sb.ToString();
    }

    private async Task<PriceCheckResult> AnalyzeModImpactsAsync(ParsedItem item, SearchFilterOptions opts)
    {
        var fullRes = await EstimateAsync(item, opts, forceTrade2: true);
        double fullDiv = fullRes.EstimatedDiv;

        // Leave-One-Out on up to 3 selected mods (rate-limit safe: max 3 extra requests)
        var selectedIndices = item.Mods
            .Select((m, idx) => (m, idx))
            .Where(x => x.m.Selected && !string.IsNullOrEmpty(x.m.StatId))
            .Take(3)
            .ToList();

        if (selectedIndices.Count == 0) return fullRes;

        var updatedMods = new List<ParsedMod>(item.Mods);
        foreach (var (mod, idx) in selectedIndices)
        {
            if (_guard.GetWaitSeconds() > 0) break;
            await Task.Delay(250);
            var clone = new ParsedItem
            {
                RawText = item.RawText, ItemClass = item.ItemClass, TradeCategory = item.TradeCategory,
                Rarity = item.Rarity, Name = item.Name, BaseType = item.BaseType, CanonicalBaseEn = item.CanonicalBaseEn,
                ItemLevel = item.ItemLevel, Quality = item.Quality, Sockets = item.Sockets,
                WaystoneTier = item.WaystoneTier, UsesRemaining = item.UsesRemaining, Corrupted = item.Corrupted,
                SmartStats = item.SmartStats.ToList(),
                Mods = item.Mods.Select((m, i) => i == idx ? m with { Selected = false } : m).ToList()
            };
            var withoutRes = await EstimateAsync(clone, opts, forceTrade2: true);
            double delta = fullDiv - withoutRes.EstimatedDiv;
            string impact;
            if (Math.Abs(delta) < 0.02) impact = "~0";
            else
            {
                var (amt, cur) = FormatPricePair(Math.Abs(delta), _ctx.Economy.Current);
                impact = (delta > 0 ? "+" : "-") + $"{amt} {cur}";
            }
            updatedMods[idx] = updatedMods[idx] with { ImpactText = impact };
        }

        item.Mods = updatedMods;
        fullRes.Item = item;
        return fullRes;
    }

    private static int? ComputeAutoMinSockets(ParsedItem item)
    {
        if (item.Sockets <= 0) return null;
        var cat = item.TradeCategory ?? "";
        // Sceptres normally have 0 sockets — even 1 or 2 sockets is a huge value multiplier!
        if (cat == "weapon.sceptre") return item.Sockets >= 1 ? item.Sockets : null;
        // Body armour & 2H weapons normally have up to 2 sockets — 3+ sockets is Exceptional/Corrupt value!
        if (cat is "armour.chest" or "weapon.bow" or "weapon.crossbow" or "weapon.warstaff")
            return item.Sockets >= 3 ? item.Sockets : null;
        // 1H weapons, foci, shields, helmets, gloves, boots normally have 1 socket — 2+ sockets is a major price jump!
        return item.Sockets >= 2 ? item.Sockets : null;
    }

    private static string ComputeValueTag(double divVal, EconomySnapshot eco)
    {
        if (divVal >= 1.0) return "Топ";
        if (divVal * Math.Max(1, eco.DivineToChaos) >= 5.0) return "Продать";
        return "Вендору";
    }

    private static string ShortCur(string c) => c switch
    {
        "divine" => "div", "chaos" => "c", "exalted" => "ex", "mirror" => "mirror", "vaal" => "vaal", "alch" => "alch", _ => "ex"
    };

    private static (string Amount, string CurrencyKey) FormatPricePair(double divVal, EconomySnapshot eco)
    {
        if (divVal >= 0.95) return ($"{divVal:0.##}", "div");
        double chaos = divVal * Math.Max(1, eco.DivineToChaos);
        if (chaos >= 1.0) return ($"{chaos:0.#}", "c");
        double ex = divVal * Math.Max(1, eco.DivineToExalted);
        return ($"{Math.Max(1, Math.Round(ex)):0}", "ex");
    }

    private static string FormatAge(string? iso)
    {
        if (string.IsNullOrEmpty(iso) || !DateTime.TryParse(iso, out var dt)) return "недавно";
        var span = DateTime.UtcNow - dt.ToUniversalTime();
        if (span.TotalMinutes < 60) return $"{Math.Max(1, (int)span.TotalMinutes)} м.";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} ч.";
        return $"{(int)span.TotalDays} д.";
    }

    public void Dispose() => _http.Dispose();
}
