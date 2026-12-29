using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;

namespace ExileCompanion.Modules.AutoFilter;

public sealed class AutoFilterModule : ICompanionModule
{
    public string Id => "autofilter";
    public string DisplayName => "Авто-фильтр";
    public string IconId => "filter";
    public int NavOrder => 20;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;
    private string _profilesDir = "";
    private string _stylesDir = "";
    private string _soundsDir = "";

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _profilesDir = Path.Combine(ctx.AppDir, "profiles");
        _stylesDir = Path.Combine(ctx.AppDir, "styles");
        _soundsDir = Path.Combine(ctx.AppDir, "sounds");
        Directory.CreateDirectory(_profilesDir);
        Directory.CreateDirectory(_stylesDir);
        Directory.CreateDirectory(Path.Combine(_soundsDir, "custom"));
        EnsureBuiltInProfiles();
        EnsureBuiltInStyles();
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("autofilter.getConfig", (_, _) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            if (cfg["categoryMatrix"] is null)
            {
                cfg["categoryMatrix"] = BuildDefaultCategoryMatrix();
                _ctx.Config.Save();
            }
            return Task.FromResult<object?>(new
            {
                config = cfg.DeepClone(),
                profiles = LoadJsonDir(_profilesDir),
                styles = LoadJsonDir(_stylesDir),
                sounds = LoadSoundManifest(),
                chanceBases = _ctx.Economy.Current.Items
                    .Where(u => u.IsUnique && u.IsChanceable && u.PriceChaos >= 1.0)
                    .GroupBy(u => u.BaseType, StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        var top = g.OrderByDescending(x => x.PriceDivine).First();
                        double estBaseChaos = Math.Round(Math.Max(1.0, top.PriceChaos * 0.008), 1);
                        return new
                        {
                            baseEn = top.BaseType,
                            baseRu = _ctx.Economy.EnToRuItem.TryGetValue(top.BaseType, out var br) ? br : top.BaseType,
                            uniqueEn = top.Name,
                            uniqueRu = _ctx.Economy.EnToRuItem.TryGetValue(top.Name, out var ur) ? ur : top.Name,
                            priceDiv = Math.Round(top.PriceDivine, 2),
                            priceChaos = Math.Round(top.PriceChaos, 1),
                            estBaseChaos
                        };
                    })
                    .OrderByDescending(x => x.priceDiv)
                    .Take(40)
                    .ToList()
            });
        });

        ipc.Register("autofilter.saveCategoryMatrix", (payload, _) =>
        {
            if (payload.HasValue)
            {
                var cfg = _ctx.Config.GetModuleSection(Id);
                cfg["categoryMatrix"] = JsonNode.Parse(payload.Value.GetRawText());
                _ctx.Config.Save();
            }
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("autofilter.checkCoverage", (_, _) =>
        {
            var eco = _ctx.Economy.Current;
            var pricedBases = eco.Items.Select(i => i.BaseType).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var valid = _ctx.Economy.ValidBaseTypesEn;
            var uncovered = valid.Where(b => !pricedBases.Contains(b)).OrderBy(x => x).Take(25).ToList();
            return Task.FromResult<object?>(new
            {
                totalKnownBases = valid.Count,
                pricedCount = valid.Count(b => pricedBases.Contains(b)),
                uncoveredSample = uncovered
            });
        });

        ipc.Register("autofilter.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("autofilter.saveStyle", (payload, _) =>
        {
            if (!payload.HasValue) throw new ArgumentException("Empty style payload");
            var obj = JsonNode.Parse(payload.Value.GetRawText())!.AsObject();
            var id = obj["id"]?.GetValue<string>() ?? $"custom_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            obj["id"] = id;
            obj["isBuiltIn"] = false;
            File.WriteAllText(Path.Combine(_stylesDir, $"{SanitizeSlug(id)}.json"), obj.ToJsonString(ConfigStore.JsonOpts));
            return Task.FromResult<object?>(new { id, styles = LoadJsonDir(_stylesDir) });
        });

        ipc.Register("autofilter.deleteStyle", (payload, _) =>
        {
            var id = payload?.GetProperty("id").GetString() ?? "";
            var path = Path.Combine(_stylesDir, $"{SanitizeSlug(id)}.json");
            if (File.Exists(path)) File.Delete(path);
            return Task.FromResult<object?>(new { styles = LoadJsonDir(_stylesDir) });
        });

        ipc.Register("autofilter.saveProfile", (payload, _) =>
        {
            if (!payload.HasValue) throw new ArgumentException("Empty profile payload");
            var obj = JsonNode.Parse(payload.Value.GetRawText())!.AsObject();
            var id = obj["id"]?.GetValue<string>() ?? $"profile_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            obj["id"] = id;
            File.WriteAllText(Path.Combine(_profilesDir, $"{SanitizeSlug(id)}.json"), obj.ToJsonString(ConfigStore.JsonOpts));
            return Task.FromResult<object?>(new { id, profiles = LoadJsonDir(_profilesDir) });
        });

        ipc.Register("autofilter.shuffleSounds", (_, _) =>
        {
            int seed = Random.Shared.Next(1000, 999999);
            _ctx.Config.GetModuleSection(Id)["soundSeed"] = seed;
            _ctx.Config.Save();
            return Task.FromResult<object?>(new { soundSeed = seed });
        });

        ipc.Register("autofilter.openCustomSounds", (_, _) =>
        {
            var dir = Path.Combine(_soundsDir, "custom");
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("autofilter.compileAndDeploy", (_, _) => Task.FromResult<object?>(CompileAndDeploy()));
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => new[]
    {
        new TrayMenuAction("Собрать и установить лутфильтр", () => { try { CompileAndDeploy(); } catch { } })
    };

    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Active, "Готов");

    private object CompileAndDeploy()
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        var profileId = cfg["activeProfile"]?.GetValue<string>() ?? "t15_strict";
        var styleId = cfg["activeFilterStyle"]?.GetValue<string>() ?? "obsidian_brass";
        var outFileName = cfg["outputFileName"]?.GetValue<string>() ?? "ExileCompanion.filter";
        var soundMode = cfg["soundMode"]?.GetValue<string>() ?? "random";
        var volume = Math.Clamp(cfg["soundVolume"]?.GetValue<int>() ?? 220, 0, 300);
        var fontOffset = Math.Clamp(cfg["fontScaleOffset"]?.GetValue<int>() ?? 0, -6, 8);
        var seed = cfg["soundSeed"]?.GetValue<int>() ?? 1337;
        var keepUnknown = cfg["keepUnknownNewPatchItems"]?.GetValue<bool>() ?? true;

        var profile = LoadSingleJson(_profilesDir, profileId) ?? LoadSingleJson(_profilesDir, "t15_strict")!;
        var style = LoadSingleJson(_stylesDir, styleId) ?? LoadSingleJson(_stylesDir, "obsidian_brass")!;
        var selectedThemes = cfg["selectedSoundThemes"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToHashSet() ?? new HashSet<string>();
        var singleTheme = cfg["singleSoundTheme"]?.GetValue<string>() ?? selectedThemes.FirstOrDefault() ?? "dota2";
        var tierSounds = cfg["tierSounds"]?.AsObject();

        var activeThemeSet = soundMode == "single_theme" ? new HashSet<string> { singleTheme } : selectedThemes;
        var soundPool = BuildSoundPool(activeThemeSet);
        var rng = new Random(seed);
        var usedSounds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string PickSound(string tier)
        {
            if (soundMode == "manual" && tierSounds is not null)
            {
                var manualFile = tierSounds[tier]?.GetValue<string>();
                if (!string.IsNullOrEmpty(manualFile))
                {
                    usedSounds.Add(manualFile);
                    return manualFile;
                }
            }
            if (soundPool.Count == 0) return "";
            var tierMatches = soundPool.Where(s => s.Tier.Equals(tier.TrimEnd('+'), StringComparison.OrdinalIgnoreCase)).ToList();
            var src = tierMatches.Count > 0 ? tierMatches : soundPool;
            var chosen = src[rng.Next(src.Count)];
            usedSounds.Add(chosen.File);
            return chosen.File;
        }

        var sb = new StringBuilder();
        var eco = _ctx.Economy.Current;
        var validBases = _ctx.Economy.ValidBaseTypesEn;
        bool IsValidBase(string bt) => !string.IsNullOrWhiteSpace(bt) && (validBases.Count == 0 || validBases.Contains(bt));

        sb.AppendLine($"# ============================================================");
        sb.AppendLine($"# PoE 2 Exile Companion — AutoFilter ({DateTime.Now:yyyy-MM-dd HH:mm})");
        sb.AppendLine($"# League: {eco.League} | 1 div = {eco.DivineToChaos:0.#} c = {eco.DivineToExalted:0.#} ex");
        sb.AppendLine($"# Profile: {profile["name"]} | Style: {style["name"]} | SoundMode: {soundMode}");
        sb.AppendLine($"# ============================================================");
        sb.AppendLine();

        int ruleCount = 0;

        void WriteShowBlock(string comment, IEnumerable<string> conditions, string tierKey, bool withSound = true)
        {
            ruleCount++;
            sb.AppendLine($"# {comment}");
            sb.AppendLine("Show");
            foreach (var c in conditions) sb.AppendLine($"    {c}");
            var t = style["tiers"]?[tierKey]?.AsObject() ?? style["tiers"]?["A"]?.AsObject()!;
            int fs = Math.Clamp((t["fontSize"]?.GetValue<int>() ?? 36) + fontOffset, 18, 45);
            sb.AppendLine($"    SetFontSize {fs}");
            sb.AppendLine($"    SetTextColor {FormatRgba(t["text"])}");
            sb.AppendLine($"    SetBorderColor {FormatRgba(t["border"])}");
            sb.AppendLine($"    SetBackgroundColor {FormatRgba(t["bg"])}");
            var beam = t["beam"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(beam))
            {
                bool temp = t["beamTemp"]?.GetValue<bool>() ?? false;
                sb.AppendLine(temp ? $"    PlayEffect {beam} Temp" : $"    PlayEffect {beam}");
            }
            if (t["icon"] is JsonObject ic)
            {
                sb.AppendLine($"    MinimapIcon {ic["size"]} {ic["color"]} {ic["shape"]}");
            }
            if (withSound)
            {
                var snd = PickSound(tierKey);
                if (!string.IsNullOrEmpty(snd))
                {
                    var flatName = "ec_" + Path.GetFileName(snd);
                    sb.AppendLine($"    CustomAlertSound \"{flatName}\" {volume}");
                }
            }
            sb.AppendLine();
        }

        // 2. Protected & Quest
        WriteShowBlock("Quest Items", new[] { "Class == \"Quest Items\"" }, "A", false);
        WriteShowBlock("Protected Jackpot Currency", new[]
        {
            "BaseType == \"Mirror of Kalandra\" \"Hinekora's Lock\" \"Divine Orb\" \"Perfect Jeweller's Orb\" \"Fracturing Orb\""
        }, "S+", true);
        WriteShowBlock("Wombgifts (Дары утробы — Breach Genesis Tree)", new[]
        {
            "BaseType \"Wombgift\""
        }, "A", true);
        WriteShowBlock("Trial Keys: Inscribed Ultimatum & Djinn Barya", new[]
        {
            "Class == \"Inscribed Ultimatum\" \"Trial Coins\""
        }, "A", true);
        WriteShowBlock("Sekhemas Relics", new[]
        {
            "Class == \"Relics\""
        }, "A", true);
        WriteShowBlock("High-Value Special Bases (Enriched Amulets, Refined Breach Ring, Veridical Chain — all rarities)", new[]
        {
            "BaseType \"Enriched\" \"Refined Breach Ring\" \"Veridical Chain\""
        }, "S", true);

        // 3. Dynamic Stackables from poe.ninja — DIRECTLY driven by user's Matrix 14x3!
        var th = profile["priceThresholds"]!.AsObject();
        double sDiv = th["tierSDiv"]?.GetValue<double>() ?? 1.0;
        double aChaos = th["tierAChaos"]?.GetValue<double>() ?? 10.0;
        var mat = cfg["categoryMatrix"]?.AsObject();

        string MapStackCategory(string ninjaCat) => ninjaCat switch
        {
            "Currency" => "currency",
            "Essences" => "essences",
            "Runes" or "SoulCores" or "Idols" => "runes",
            "UncutGems" or "LineageSupportGems" => "gems",
            _ => "league"
        };

        void WriteMatrixItemRule(string comment, string baseType, string styleTier, string displayMode, string customSound, bool show)
        {
            ruleCount++;
            sb.AppendLine($"# {comment}");
            sb.AppendLine(show ? "Show" : "Hide");
            sb.AppendLine($"    BaseType == \"{baseType}\"");
            var t = style["tiers"]?[styleTier]?.AsObject() ?? style["tiers"]?["A"]?.AsObject()!;
            int baseFs = t["fontSize"]?.GetValue<int>() ?? 36;
            int dmDelta = displayMode == "big" ? 5 : (displayMode == "compact" ? -5 : 0);
            int fs = show ? Math.Clamp(baseFs + fontOffset + dmDelta, 18, 45) : 18;
            sb.AppendLine($"    SetFontSize {fs}");
            sb.AppendLine($"    SetTextColor {FormatRgba(t["text"])}");
            sb.AppendLine($"    SetBorderColor {FormatRgba(t["border"])}");
            sb.AppendLine($"    SetBackgroundColor {FormatRgba(t["bg"])}");
            if (!show)
            {
                sb.AppendLine("    DisableDropSound");
                sb.AppendLine();
                return;
            }
            string? dmBeam = displayMode switch
            {
                "beam_gold" => "Yellow",
                "beam_red" => "Red",
                "beam_cyan" => "Cyan",
                "beam_green" => "Green",
                "beam_pink" => "Pink",
                _ => t["beam"]?.GetValue<string>()
            };
            if (!string.IsNullOrEmpty(dmBeam))
                sb.AppendLine($"    PlayEffect {dmBeam}");
            if (t["icon"] is JsonObject ic)
                sb.AppendLine($"    MinimapIcon {ic["size"]} {ic["color"]} {ic["shape"]}");

            if (customSound == "__none__")
            {
                sb.AppendLine("    DisableDropSound");
            }
            else if (customSound == "__default__")
            {
                // Leave PoE 2 default drop sound untouched
            }
            else
            {
                var snd = !string.IsNullOrWhiteSpace(customSound) ? customSound : PickSound(styleTier);
                if (!string.IsNullOrEmpty(snd))
                {
                    usedSounds.Add(snd);
                    var flatName = "ec_" + Path.GetFileName(snd);
                    sb.AppendLine($"    CustomAlertSound \"{flatName}\" {volume}");
                }
            }
            sb.AppendLine();
        }

        var seenStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in eco.Items.Where(i => !i.IsUnique && IsValidBase(i.BaseType)))
        {
            if (!seenStack.Add(it.BaseType)) continue;
            var matCatId = MapStackCategory(it.Category);
            var catNode = mat?[matCatId]?.AsObject();

            var expNode = catNode?["expensive"]?.AsObject();
            var medNode = catNode?["medium"]?.AsObject();
            var lowNode = catNode?["cheap"]?.AsObject();

            double expMin = expNode?["minValue"]?.GetValue<double>() ?? 25.0;
            double medMin = medNode?["minValue"]?.GetValue<double>() ?? 5.0;
            double lowMin = lowNode?["minValue"]?.GetValue<double>() ?? 0.0;

            JsonObject? chosenNode;
            string tierName;
            bool forceMediumCurrency = matCatId == "currency" && medMin <= 1.0 &&
                (it.BaseType.Equals("Chaos Orb", StringComparison.OrdinalIgnoreCase) ||
                 it.BaseType.Equals("Vaal Orb", StringComparison.OrdinalIgnoreCase));
            if (it.PriceChaos >= expMin) { chosenNode = expNode; tierName = "expensive"; }
            else if (it.PriceChaos >= medMin || forceMediumCurrency) { chosenNode = medNode; tierName = "medium"; }
            else if (it.PriceChaos >= lowMin) { chosenNode = lowNode; tierName = "cheap"; }
            else { chosenNode = null; tierName = "below"; }

            bool show = chosenNode?["show"]?.GetValue<bool>() ?? (matCatId == "currency");
            string stTier = chosenNode?["styleTier"]?.GetValue<string>() ?? (tierName == "expensive" ? "S" : tierName == "medium" ? "A" : "C");
            string dm = chosenNode?["displayMode"]?.GetValue<string>() ?? "normal";
            string customSnd = chosenNode?["soundFile"]?.GetValue<string>() ?? "";
            WriteMatrixItemRule($"Matrix [{matCatId}/{tierName}]: {it.BaseType} ({it.PriceChaos:0.##} c)", it.BaseType, stTier, dm, customSnd, show);
        }

        // 4. Dynamic Uniques — driven by Matrix 14x3 (MAX price per baseType protects multi-unique bases like Heavy Belt -> Headhunter!)
        var uMat = mat?["uniques"]?.AsObject();
        var uExp = uMat?["expensive"]?.AsObject();
        var uMed = uMat?["medium"]?.AsObject();
        var uLow = uMat?["cheap"]?.AsObject();
        double uExpMin = uExp?["minValue"]?.GetValue<double>() ?? 25.0;
        double uMedMin = uMed?["minValue"]?.GetValue<double>() ?? 5.0;
        bool uExpShow = uExp?["show"]?.GetValue<bool>() ?? true;
        bool uMedShow = uMed?["show"]?.GetValue<bool>() ?? true;
        bool uLowShow = uLow?["show"]?.GetValue<bool>() ?? false;

        var uniquesByBase = eco.Items.Where(i => i.IsUnique && IsValidBase(i.BaseType))
            .GroupBy(i => i.BaseType, StringComparer.OrdinalIgnoreCase)
            .Select(g => (BaseType: g.Key, MaxChaos: g.Max(x => x.PriceChaos)))
            .ToList();

        var uniqExp = uniquesByBase.Where(u => u.MaxChaos >= uExpMin).Select(u => u.BaseType).ToList();
        var uniqMed = uniquesByBase.Where(u => u.MaxChaos < uExpMin && u.MaxChaos >= uMedMin).Select(u => u.BaseType).ToList();
        var uniqLow = uniquesByBase.Where(u => u.MaxChaos < uMedMin).Select(u => u.BaseType).ToList();

        void WriteUniqueGroup(string label, List<string> bases, JsonObject? node, bool showDefault, string stDefault)
        {
            if (bases.Count == 0) return;
            bool show = node?["show"]?.GetValue<bool>() ?? showDefault;
            string st = node?["styleTier"]?.GetValue<string>() ?? stDefault;
            string dm = node?["displayMode"]?.GetValue<string>() ?? "normal";
            string snd = node?["soundFile"]?.GetValue<string>() ?? "";
            if (show)
            {
                WriteShowBlock(label, new[] { "Rarity Unique", $"BaseType == {string.Join(" ", bases.Select(x => $"\"{x}\""))}" }, st, true);
            }
            else
            {
                sb.AppendLine($"# Hide {label}");
                sb.AppendLine("Hide");
                sb.AppendLine("    Rarity Unique");
                sb.AppendLine($"    BaseType == {string.Join(" ", bases.Select(x => $"\"{x}\""))}");
                sb.AppendLine("    SetFontSize 18");
                sb.AppendLine("    DisableDropSound");
                sb.AppendLine();
            }
        }
        WriteUniqueGroup($"High-Value Uniques (>= {uExpMin} c, MAX per base)", uniqExp, uExp, uExpShow, "S");
        WriteUniqueGroup($"Mid-Value Uniques (>= {uMedMin} c, MAX per base)", uniqMed, uMed, uMedShow, "A");
        WriteUniqueGroup("Low-Value Uniques (explicitly hidden from Catch-All)", uniqLow, uLow, uLowShow, "C");

        // 5. Smart White Bases (2 thresholds: minChanceUniqueDiv AND minBaseValueChaos!)
        var wb = profile["whiteBases"]!.AsObject();
        if (wb["showChanceBases"]?.GetValue<bool>() ?? true)
        {
            double minChanceDiv = wb["minChanceUniqueDiv"]?.GetValue<double>() ?? 1.0;
            double minBaseChaos = wb["minBaseValueChaos"]?.GetValue<double>() ?? 5.0;
            var chanceBases = eco.Items
                .Where(i => i.IsUnique && i.IsChanceable && IsValidBase(i.BaseType) && (i.PriceDivine >= minChanceDiv || (i.PriceChaos * 0.008) >= minBaseChaos))
                .Select(i => i.BaseType).Distinct().ToList();
            if (chanceBases.Count > 0)
                WriteShowBlock($"Chanceable Bases (unique >= {minChanceDiv} div OR base >= {minBaseChaos} c)", new[] { "Rarity Normal", $"BaseType == {string.Join(" ", chanceBases.Select(x => $"\"{x}\""))}" }, "A", true);
        }
        if (wb["showExceptional"]?.GetValue<bool>() ?? true)
        {
            // Exceptional bases — ALL rarities (Normal / Magic / Rare), uncorrupted!
            WriteShowBlock("Exceptional Over-Quality >= 25 (all rarities)", new[] { "Corrupted False", "Rarity Normal Magic Rare", "Quality >= 25" }, "S", true);
            WriteShowBlock("Exceptional Over-Quality >= 21 (all rarities)", new[] { "Corrupted False", "Rarity Normal Magic Rare", "Quality >= 21" }, "A", true);
            WriteShowBlock("Exceptional 3+ Sockets (2H / Body Armours, all rarities)", new[]
            {
                "Corrupted False",
                "Rarity Normal Magic Rare",
                "Sockets >= 3",
                "Class == \"Body Armours\" \"Bows\" \"Crossbows\" \"Quarterstaves\" \"Staves\" \"Talismans\" \"Two Hand Maces\" \"Two Hand Swords\""
            }, "S", true);
            WriteShowBlock("Exceptional 2+ Sockets (1H / Armour / Focus / Shield, all rarities)", new[]
            {
                "Corrupted False",
                "Rarity Normal Magic Rare",
                "Sockets >= 2",
                "Class == \"Boots\" \"Bucklers\" \"Crest Shields\" \"Daggers\" \"Foci\" \"Gloves\" \"Helmets\" \"One Hand Maces\" \"One Hand Swords\" \"Sceptres\" \"Spears\" \"Targes\" \"Tower Shields\" \"Wands\""
            }, "A", true);
        }

        // 5b. Level 20 Granted Skills (Staves / Wands / Sceptres — ONLY ilvl 84+!) & Level 20 Uncut Gems
        bool highlightLvl20Skills = cfg["highlightLvl20SkillGear"]?.GetValue<bool>() ?? true;
        if (highlightLvl20Skills)
        {
            WriteShowBlock("Uncut Skill / Spirit Gems Level 20 (Jackpot)", new[]
            {
                "BaseType \"Uncut Skill Gem\" \"Uncut Spirit Gem\"",
                "GemLevel >= 20"
            }, "S+", true);

            // В PoE 2 ilvl 81 даёт лишь 18 ур. умения, ilvl 82–83 — 19 ур., и только ilvl 84+ гарантирует 20 ур. умения!
            // Показываем ВСЕ редкости (Normal/Magic/Rare), не только Tier 5!
            WriteShowBlock("Level 20 Granted Skill Gear (Staves / Wands / Sceptres ilvl 84+, all rarities)", new[]
            {
                "Class == \"Staves\" \"Wands\" \"Sceptres\"",
                "Rarity Normal Magic Rare",
                "ItemLevel >= 84"
            }, "S", true);
        }

        // 5b-2. Identified Top Explicit Mods (verified PoE 2 mod names from live OnlineFilters)
        bool highlightExplicitTop = cfg["highlightExplicitTopMods"]?.GetValue<bool>() ?? true;
        if (highlightExplicitTop)
        {
            WriteShowBlock("Identified Jackpot Mod: 35% Movement Speed Boots (Hellion's)", new[]
            {
                "Identified True",
                "Rarity Magic Rare",
                "Class == \"Boots\"",
                "HasExplicitMod >=1 \"Hellion's\""
            }, "S", true);
            WriteShowBlock("Identified Jackpot Mods: Top Caster / Phys / Spirit Rolls", new[]
            {
                "Identified True",
                "Rarity Magic Rare",
                "HasExplicitMod >=1 \"Runic\" \"of the Wizard\" \"of Inferno\" \"of Frostbite\" \"of Thunder\" \"of Armageddon\" \"of Grief\" \"Merciless\" \"Flaring\" \"of Many\" \"of the Sniper\" \"King's\" \"Empowering\""
            }, "S", true);
        }

        // 5c. Top Endgame Crafting Bases (ilvl 82+, Normal / Magic / Rare — not only Tier 5!)
        bool highlightTopBases = cfg["highlightTopEndgameBases"]?.GetValue<bool>() ?? true;
        if (highlightTopBases)
        {
            WriteShowBlock("Double-Corrupted Items (TwiceCorrupted)", new[] { "TwiceCorrupted True" }, "S", true);

            if (IsValidBase("Breach Ring"))
            {
                WriteShowBlock("Top Endgame Breach Ring (ilvl 82+, all rarities)", new[]
                {
                    "Corrupted False",
                    "Rarity Normal Magic Rare",
                    "ItemLevel >= 82",
                    "BaseType == \"Breach Ring\""
                }, "S", true);
            }

            var topJewelleryBases = new[]
            {
                "Stellar Amulet", "Solar Amulet", "Heavy Belt", "Amethyst Ring", "Prismatic Ring", "Sapphire Ring", "Gold Ring", "Unset Ring"
            }.Where(IsValidBase).ToList();
            if (topJewelleryBases.Count > 0)
            {
                WriteShowBlock("Top Endgame Jewellery Bases (ilvl 82+, all rarities)", new[]
                {
                    "Corrupted False",
                    "Mirrored False",
                    "Rarity Normal Magic Rare",
                    "ItemLevel >= 82",
                    $"BaseType == {string.Join(" ", topJewelleryBases.Select(x => $"\"{x}\""))}"
                }, "A", true);
            }

            var topEndgameGearBases = new[]
            {
                // Top Weapons & Quivers
                "Gemini Bow", "Warmonger Bow", "Obliterator Bow",
                "Desolate Crossbow", "Siege Crossbow",
                "Razor Quarterstaff", "Sinister Quarterstaff", "Bolting Quarterstaff",
                "Akoyan Spear", "Flying Spear",
                "Alpha Talisman", "Jade Talisman", "Maji Talisman", "Primed Quiver",
                // Top T1 Armour, Focus, Shields
                "Vile Robe", "Falconer's Jacket", "Sleek Jacket", "Slipstrike Vest", "Corsair Coat", "Soldier Cuirass", "Warlord Cuirass",
                "Ancestral Tiara", "Cryptic Crown", "Imperial Greathelm",
                "Sekhema Sandals", "Drakeskin Boots", "Tasalian Greaves",
                "Sirenscale Gloves", "Blacksteel Gauntlets",
                "Tasalian Focus", "Tawhoan Tower Shield"
            }.Where(IsValidBase).ToList();

            if (topEndgameGearBases.Count > 0)
            {
                WriteShowBlock("Top Endgame T1 Crafting Bases (ilvl 82+, Normal/Magic/Rare)", new[]
                {
                    "Corrupted False",
                    "Mirrored False",
                    "Rarity Normal Magic Rare",
                    "ItemLevel >= 82",
                    $"BaseType == {string.Join(" ", topEndgameGearBases.Select(x => $"\"{x}\""))}"
                }, "A", true);
            }

            var topFlasks = new[] { "Ultimate Life Flask", "Ultimate Mana Flask" }.Where(IsValidBase).ToList();
            if (topFlasks.Count > 0)
            {
                WriteShowBlock("Top Endgame Quality Flasks (ilvl 83+, Q15+)", new[]
                {
                    "Corrupted False",
                    "Mirrored False",
                    "Rarity Normal Magic",
                    "ItemLevel >= 83",
                    "Quality >= 15",
                    $"BaseType == {string.Join(" ", topFlasks.Select(x => $"\"{x}\""))}"
                }, "A", true);
            }

            WriteShowBlock("Top Quality Charms (ilvl 82+, Q18+)", new[]
            {
                "Corrupted False",
                "Mirrored False",
                "Rarity Normal Magic",
                "Class == \"Charms\"",
                "ItemLevel >= 82",
                "Quality >= 18"
            }, "A", true);

            var topCharms = new[] { "Amethyst Charm", "Golden Charm", "Stone Charm", "Thawing Charm", "Silver Charm" }.Where(IsValidBase).ToList();
            if (topCharms.Count > 0)
            {
                WriteShowBlock("Top Endgame Charms (ilvl 83+)", new[]
                {
                    "Corrupted False",
                    "Mirrored False",
                    "Rarity Normal Magic",
                    "Class == \"Charms\"",
                    "ItemLevel >= 83",
                    $"BaseType == {string.Join(" ", topCharms.Select(x => $"\"{x}\""))}"
                }, "B", false);
            }
        }

        var wl = wb["customCraftWhitelist"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(IsValidBase).ToList() ?? new();
        if (wl.Count > 0)
        {
            int minIlvl = wb["minCraftIlvl"]?.GetValue<int>() ?? 82;
            WriteShowBlock($"Custom Craft Whitelist (ilvl >= {minIlvl})", new[] { "Rarity Normal", $"ItemLevel >= {minIlvl}", $"BaseType == {string.Join(" ", wl.Select(x => $"\"{x}\""))}" }, "B", false);
        }

        // 6. Waystones, Tablets, Jewels, Sekhemas
        var ml = profile["mapsAndLeague"]!.AsObject();
        int minWs = ml["minWaystoneTier"]?.GetValue<int>() ?? 14;
        WriteShowBlock("Top Waystones T15+", new[] { "Class == \"Waystones\"", "WaystoneTier >= 15" }, "A", true);
        WriteShowBlock($"Waystones >= T{minWs}", new[] { "Class == \"Waystones\"", $"WaystoneTier >= {minWs}" }, "B", false);
        if (ml["showTablets"]?.GetValue<bool>() ?? true)
            WriteShowBlock("Precursor Tablets", new[] { "Class == \"Tablet\"" }, "A", true);
        if (ml["highlightSekhemas"]?.GetValue<bool>() ?? false)
            WriteShowBlock("Sekhemas Relics & Barya", new[] { "Class == \"Relics\" \"Trial Coins\"" }, "S", true);

        // 7. Rares (UnidentifiedItemTier — explicitly hide low-tier unidentified rares so they don't fall into Catch-All!)
        var rares = profile["rares"]!.AsObject();
        int minUnid = rares["minUnidentifiedTier"]?.GetValue<int>() ?? 4;
        var rMat = mat?["rares"]?.AsObject();
        var rExp = rMat?["expensive"]?.AsObject();
        var rMed = rMat?["medium"]?.AsObject();
        bool rExpShow = rExp?["show"]?.GetValue<bool>() ?? true;
        bool rMedShow = rMed?["show"]?.GetValue<bool>() ?? true;
        int rExpTier = Math.Clamp((int)(rExp?["minValue"]?.GetValue<double>() ?? 5), 1, 5);
        int rMedTier = Math.Clamp((int)(rMed?["minValue"]?.GetValue<double>() ?? minUnid), 1, 5);

        if (rExpShow)
            WriteShowBlock($"Top Unidentified Rares (Tier >= {Math.Max(minUnid, 5)})", new[] { "Rarity Rare", $"UnidentifiedItemTier >= {Math.Max(minUnid, 5)}" }, rExp?["styleTier"]?.GetValue<string>() ?? "A", true);
        if (rMedShow)
            WriteShowBlock($"High-Tier Unidentified Rares (Tier >= {minUnid})", new[] { "Rarity Rare", $"UnidentifiedItemTier >= {minUnid}" }, rMed?["styleTier"]?.GetValue<string>() ?? "B", false);

        // Explicitly hide all remaining low-tier unidentified rares (< minUnid) so Catch-All never turns them neon pink!
        sb.AppendLine($"# Hide Low-Tier Unidentified Rares (< Tier {minUnid})");
        sb.AppendLine("Hide");
        sb.AppendLine("    Rarity Rare");
        sb.AppendLine("    Identified False");
        sb.AppendLine("    SetFontSize 18");
        sb.AppendLine("    DisableDropSound");
        sb.AppendLine();

        // 8. Gold (3 configurable tiers by StackSize — ALL visible by default!)
        var goldMat = cfg["categoryMatrix"]?["gold"]?.AsObject();
        var gExp = goldMat?["expensive"]?.AsObject();
        var gMed = goldMat?["medium"]?.AsObject();
        var gLow = goldMat?["cheap"]?.AsObject();
        int goldHiMin = gExp?["minValue"]?.GetValue<int>() ?? 2000;
        int goldMidMin = gMed?["minValue"]?.GetValue<int>() ?? 500;
        bool goldHiShow = gExp?["show"]?.GetValue<bool>() ?? true;
        bool goldMidShow = gMed?["show"]?.GetValue<bool>() ?? true;
        bool goldLowShow = gLow?["show"]?.GetValue<bool>() ?? true;

        void WriteGoldRule(string label, int minAmt, int fsDelta, string txt, string brd, string bg, bool show)
        {
            sb.AppendLine($"# {label}");
            sb.AppendLine(show ? "Show" : "Hide");
            sb.AppendLine("    BaseType == \"Gold\"");
            if (minAmt > 1) sb.AppendLine($"    StackSize >= {minAmt}");
            sb.AppendLine($"    SetFontSize {Math.Clamp(fsDelta + fontOffset, 18, 45)}");
            sb.AppendLine($"    SetTextColor {txt}");
            sb.AppendLine($"    SetBorderColor {brd}");
            sb.AppendLine($"    SetBackgroundColor {bg}");
            if (!show) sb.AppendLine("    DisableDropSound");
            sb.AppendLine();
        }
        WriteGoldRule($"Gold Expensive (>= {goldHiMin})", goldHiMin, 36, "255 215 90 255", "255 185 40 255", "40 28 8 245", goldHiShow);
        WriteGoldRule($"Gold Medium (>= {goldMidMin})", goldMidMin, 31, "235 200 105 255", "180 140 60 220", "22 17 8 220", goldMidShow);
        WriteGoldRule("Gold Small (all piles)", 1, 25, "205 178 110 230", "110 90 45 160", "16 12 6 180", goldLowShow);

        // 9. Patch-safety unknown items (only genuinely unrecognized new-patch stackables reach here!)
        if (keepUnknown)
        {
            WriteShowBlock("Patch-Safety: Unrecognized New-Patch Stackables", new[] { "Class == \"Stackable Currency\" \"Omen\" \"Map Fragments\"" }, "B", true);
        }

        // 10. Catch-All Safety Rule (never silently miss an unknown item in a new patch!)
        bool enableCatchAll = cfg["enableCatchAll"]?.GetValue<bool>() ?? true;
        if (enableCatchAll)
        {
            sb.AppendLine("# Catch-All: Unmatched items (Debug / Safety)");
            sb.AppendLine("Show");
            sb.AppendLine("    Rarity Rare Unique");
            sb.AppendLine($"    SetFontSize {Math.Clamp(30 + fontOffset, 18, 45)}");
            sb.AppendLine("    SetTextColor 255 120 255 255");
            sb.AppendLine("    SetBorderColor 255 60 255 255");
            sb.AppendLine("    SetBackgroundColor 35 8 35 235");
            sb.AppendLine("    MinimapIcon 2 Pink Diamond");
            sb.AppendLine();
        }

        // 11. Final Hide
        sb.AppendLine("# Hide everything else");
        sb.AppendLine("Hide");
        sb.AppendLine("    SetFontSize 18");
        sb.AppendLine("    SetTextColor 140 140 140 160");
        sb.AppendLine("    SetBackgroundColor 0 0 0 120");
        sb.AppendLine("    DisableDropSound");

        var content = sb.ToString();
        ValidateFilter(content);

        // Deploy to PoE 2 folder
        var poe2Dir = Environment.ExpandEnvironmentVariables(_ctx.Config.GetSection("general")["poe2Folder"]?.GetValue<string>() ?? "");
        if (string.IsNullOrWhiteSpace(poe2Dir))
            poe2Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile 2");
        Directory.CreateDirectory(poe2Dir);

        var destFilter = Path.Combine(poe2Dir, outFileName);
        if (File.Exists(destFilter))
        {
            var backup = Path.Combine(_ctx.Config.BackupsDir, $"{Path.GetFileNameWithoutExtension(outFileName)}_{DateTime.Now:yyyyMMdd_HHmmss}.filter");
            try { File.Copy(destFilter, backup, true); } catch { }
        }

        // PoE 2 requires CustomAlertSound .mp3 files directly in the root Path of Exile 2 folder (no subfolders!)
        // Clean previous ec_*.mp3 & legacy AutoFilterSounds dir so folder stays tidy
        foreach (var oldMp3 in Directory.GetFiles(poe2Dir, "ec_*.mp3"))
        {
            try { File.Delete(oldMp3); } catch { }
        }
        var legacySub = Path.Combine(poe2Dir, "AutoFilterSounds");
        if (Directory.Exists(legacySub)) { try { Directory.Delete(legacySub, true); } catch { } }

        int copiedSounds = 0;
        foreach (var rel in usedSounds)
        {
            var srcPath = Path.Combine(_soundsDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var flatName = "ec_" + Path.GetFileName(rel);
            var dstPath = Path.Combine(poe2Dir, flatName);
            if (File.Exists(srcPath))
            {
                File.Copy(srcPath, dstPath, true);
                copiedSounds++;
            }
        }

        File.WriteAllText(destFilter, content, new UTF8Encoding(false));
        return new { ok = true, path = destFilter, rules = ruleCount, soundsCopied = copiedSounds, updatedAt = DateTime.Now.ToString("HH:mm:ss") };
    }

    private static void ValidateFilter(string content)
    {
        if (content.Contains("MapTier", StringComparison.Ordinal))
            throw new InvalidOperationException("FilterValidator: Обнаружен устаревший тег MapTier вместо WaystoneTier!");
        if (content.Contains("BaseType == \"\"", StringComparison.Ordinal))
            throw new InvalidOperationException("FilterValidator: Обнаружен пустой BaseType!");
    }

    private static JsonObject BuildDefaultCategoryMatrix()
    {
        static JsonObject Tier(bool show, double minVal, string styleTier, string displayMode = "normal") => new()
        {
            ["show"] = show,
            ["minValue"] = minVal,
            ["styleTier"] = styleTier,
            ["displayMode"] = displayMode,
            ["soundFile"] = ""
        };
        static JsonObject Cat(string name, string unit, JsonObject c, JsonObject m, JsonObject e) => new()
        {
            ["name"] = name,
            ["unit"] = unit,
            ["cheap"] = c,
            ["medium"] = m,
            ["expensive"] = e
        };
        return new JsonObject
        {
            ["currency"] = Cat("Валюта (Currency)", "c", Tier(true, 0, "C"), Tier(true, 1, "A"), Tier(true, 25, "S")),
            ["gold"] = Cat("Золото (Gold)", "шт", Tier(true, 1, "C"), Tier(true, 500, "B"), Tier(true, 2000, "A")),
            ["uniques"] = Cat("Уникальные (Uniques)", "c", Tier(false, 0, "C"), Tier(true, 5, "A"), Tier(true, 25, "S")),
            ["rares"] = Cat("Редкие вещи (Rare)", "ilvl", Tier(false, 0, "C"), Tier(true, 78, "B"), Tier(true, 82, "A")),
            ["white_bases"] = Cat("Белые базы / Сфера удачи", "c", Tier(false, 0, "C"), Tier(true, 5, "B"), Tier(true, 25, "A")),
            ["tablets"] = Cat("Плитки Предтеч (Tablets)", "c", Tier(true, 0, "B"), Tier(true, 5, "A"), Tier(true, 20, "S")),
            ["waystones"] = Cat("Камни пути (Waystones)", "T", Tier(false, 1, "C"), Tier(true, 13, "B"), Tier(true, 15, "A")),
            ["jewels"] = Cat("Самоцветы (Jewels)", "c", Tier(true, 0, "C"), Tier(true, 5, "A"), Tier(true, 25, "S")),
            ["gems"] = Cat("Камни умений (Gems / Uncut)", "ур", Tier(false, 1, "C"), Tier(true, 18, "B"), Tier(true, 20, "A")),
            ["runes"] = Cat("Руны и Ядра душ", "c", Tier(true, 0, "C"), Tier(true, 5, "A"), Tier(true, 25, "S")),
            ["essences"] = Cat("Эссенции (Essences)", "c", Tier(true, 0, "C"), Tier(true, 5, "B"), Tier(true, 20, "A")),
            ["league"] = Cat("Фрагменты / Ритуал / Разлом / Делириум", "c", Tier(true, 0, "C"), Tier(true, 5, "A"), Tier(true, 25, "S")),
            ["flasks"] = Cat("Фласки и Обереги", "Q", Tier(false, 0, "C"), Tier(true, 15, "B"), Tier(true, 20, "A")),
            ["quest"] = Cat("Квестовые и особые", "—", Tier(true, 0, "A"), Tier(true, 0, "A"), Tier(true, 0, "S"))
        };
    }

    private static string FormatRgba(JsonNode? node)
    {
        if (node is JsonArray arr && arr.Count >= 3)
        {
            int r = Math.Clamp(arr[0]?.GetValue<int>() ?? 255, 0, 255);
            int g = Math.Clamp(arr[1]?.GetValue<int>() ?? 255, 0, 255);
            int b = Math.Clamp(arr[2]?.GetValue<int>() ?? 255, 0, 255);
            int a = arr.Count >= 4 ? Math.Clamp(arr[3]?.GetValue<int>() ?? 255, 0, 255) : 255;
            return $"{r} {g} {b} {a}";
        }
        return "234 228 215 255";
    }

    private List<(string File, string Tier)> BuildSoundPool(HashSet<string> selectedThemes)
    {
        var list = new List<(string, string)>();
        var manifestPath = Path.Combine(_soundsDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                foreach (var th in doc.RootElement.GetProperty("themes").EnumerateArray())
                {
                    var tid = th.GetProperty("id").GetString() ?? "";
                    if (selectedThemes.Count > 0 && !selectedThemes.Contains(tid)) continue;
                    foreach (var s in th.GetProperty("sounds").EnumerateArray())
                    {
                        var f = s.GetProperty("file").GetString() ?? "";
                        var t = s.TryGetProperty("tier_hint", out var te) ? te.GetString() ?? "A" : "A";
                        if (f.Length > 0) list.Add((f, t));
                    }
                }
            }
            catch { }
        }
        return list;
    }

    private JsonNode LoadSoundManifest()
    {
        var manifestPath = Path.Combine(_soundsDir, "manifest.json");
        if (File.Exists(manifestPath))
            return JsonNode.Parse(File.ReadAllText(manifestPath)) ?? new JsonObject();
        return new JsonObject { ["themes"] = new JsonArray() };
    }

    private static JsonArray LoadJsonDir(string dir)
    {
        var arr = new JsonArray();
        if (!Directory.Exists(dir)) return arr;
        foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x))
        {
            try { arr.Add(JsonNode.Parse(File.ReadAllText(f))); } catch { }
        }
        return arr;
    }

    private static JsonObject? LoadSingleJson(string dir, string id)
    {
        var p = Path.Combine(dir, $"{SanitizeSlug(id)}.json");
        if (!File.Exists(p)) return null;
        return JsonNode.Parse(File.ReadAllText(p))?.AsObject();
    }

    private static string SanitizeSlug(string s) =>
        new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());

    private void EnsureBuiltInProfiles()
    {
        var builtIns = new Dictionary<string, string>
        {
            ["campaign"] = """{"id":"campaign","name":"1. Кампания (Акты 1–6)","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":3,"tierSDiv":0.5,"tierAChaos":3,"tierBChaos":0.5,"tierCChaos":0.01},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":5,"showExceptional":true,"customCraftWhitelist":[],"minCraftIlvl":1},"mapsAndLeague":{"minWaystoneTier":1,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":true},"rares":{"minUnidentifiedTier":1,"showHighIlvlJewellery":true,"jewelleryMinIlvl":1},"gold":{"minStackSize":1}}""",
            ["early_maps"] = """{"id":"early_maps","name":"2. Ранние карты (T1–T10)","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":4,"tierSDiv":0.8,"tierAChaos":5,"tierBChaos":1,"tierCChaos":0.1},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":3,"minBaseValueChaos":5.0,"showExceptional":true,"customCraftWhitelist":[],"minCraftIlvl":75},"mapsAndLeague":{"minWaystoneTier":1,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":true},"rares":{"minUnidentifiedTier":3,"showHighIlvlJewellery":true,"jewelleryMinIlvl":75},"gold":{"minStackSize":200}}""",
            ["t15_strict"] = """{"id":"t15_strict","name":"3. Фарм T15+ (Строгий)","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":5,"tierSDiv":1,"tierAChaos":5,"tierBChaos":0.5,"tierCChaos":0.05},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":1.0,"minBaseValueChaos":5.0,"showExceptional":true,"customCraftWhitelist":["Crescent Dagger","Siphoning Wand"],"minCraftIlvl":82},"mapsAndLeague":{"minWaystoneTier":14,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":false},"rares":{"minUnidentifiedTier":4,"showHighIlvlJewellery":true,"jewelleryMinIlvl":80},"gold":{"minStackSize":1000}}""",
            ["uber_strict"] = """{"id":"uber_strict","name":"4. Убер-строгий (Спидфарм)","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":5,"tierSDiv":1,"tierAChaos":15,"tierBChaos":5,"tierCChaos":2},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":10,"minBaseValueChaos":15.0,"showExceptional":true,"customCraftWhitelist":[],"minCraftIlvl":82},"mapsAndLeague":{"minWaystoneTier":15,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":false},"rares":{"minUnidentifiedTier":5,"showHighIlvlJewellery":false,"jewelleryMinIlvl":82},"gold":{"minStackSize":1500}}""",
            ["sekhemas_carry"] = """{"id":"sekhemas_carry","name":"Кэрри Сехем","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":5,"tierSDiv":1,"tierAChaos":15,"tierBChaos":5,"tierCChaos":2},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":30,"showExceptional":true,"customCraftWhitelist":[],"minCraftIlvl":82},"mapsAndLeague":{"minWaystoneTier":15,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":true},"rares":{"minUnidentifiedTier":5,"showHighIlvlJewellery":false,"jewelleryMinIlvl":82},"gold":{"minStackSize":2000}}""",
            ["craft_hunt"] = """{"id":"craft_hunt","name":"Крафт-охота","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":5,"tierSDiv":1,"tierAChaos":8,"tierBChaos":1.5,"tierCChaos":0.5},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":15,"showExceptional":true,"customCraftWhitelist":["Crescent Dagger","Siphoning Wand","Expert Dualstring Bow","Heavy Belt","Sapphire Ring"],"minCraftIlvl":81},"mapsAndLeague":{"minWaystoneTier":13,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":false},"rares":{"minUnidentifiedTier":3,"showHighIlvlJewellery":true,"jewelleryMinIlvl":80},"gold":{"minStackSize":800}}""",
            ["league_start"] = """{"id":"league_start","name":"Старт лиги (Мягкий)","isBuiltIn":true,"priceThresholds":{"tierSPlusDiv":3,"tierSDiv":0.5,"tierAChaos":5,"tierBChaos":1,"tierCChaos":0.1},"whiteBases":{"showChanceBases":true,"minChanceUniqueDiv":10,"showExceptional":true,"customCraftWhitelist":[],"minCraftIlvl":75},"mapsAndLeague":{"minWaystoneTier":1,"highlightT15Plus":true,"showTablets":true,"highlightSekhemas":true},"rares":{"minUnidentifiedTier":2,"showHighIlvlJewellery":true,"jewelleryMinIlvl":65},"gold":{"minStackSize":200}}"""
        };
        foreach (var (id, json) in builtIns)
        {
            var p = Path.Combine(_profilesDir, $"{id}.json");
            if (!File.Exists(p)) File.WriteAllText(p, json);
        }
    }

    private void EnsureBuiltInStyles()
    {
        var builtIns = new Dictionary<string, string>
        {
            ["obsidian_brass"] = """{"id":"obsidian_brass","name":"Обсидиан и Латунь","isBuiltIn":true,"tiers":{"S+":{"fontSize":45,"text":[180,20,20,255],"border":[212,168,83,255],"bg":[250,245,235,255],"beam":"Red","beamTemp":false,"icon":{"size":0,"color":"Red","shape":"Star"}},"S":{"fontSize":42,"text":[255,232,163,255],"border":[212,168,83,255],"bg":[92,22,22,245],"beam":"Yellow","beamTemp":false,"icon":{"size":0,"color":"Yellow","shape":"Star"}},"A":{"fontSize":38,"text":[234,228,215,255],"border":[212,168,83,235],"bg":[24,28,36,240],"beam":"Orange","beamTemp":false,"icon":{"size":1,"color":"Yellow","shape":"Circle"}},"B":{"fontSize":34,"text":[220,215,200,255],"border":[110,96,72,220],"bg":[16,18,22,225],"beam":"White","beamTemp":true,"icon":{"size":2,"color":"White","shape":"Circle"}},"C":{"fontSize":28,"text":[175,168,155,235],"border":[70,64,54,180],"bg":[12,14,18,190],"beam":null,"beamTemp":false,"icon":null}}}""",
            ["poe_classic"] = """{"id":"poe_classic","name":"Классика PoE","isBuiltIn":true,"tiers":{"S+":{"fontSize":45,"text":[255,0,0,255],"border":[255,0,0,255],"bg":[255,255,255,255],"beam":"Red","beamTemp":false,"icon":{"size":0,"color":"Red","shape":"Star"}},"S":{"fontSize":42,"text":[255,255,255,255],"border":[255,255,255,255],"bg":[240,90,35,255],"beam":"Orange","beamTemp":false,"icon":{"size":0,"color":"Orange","shape":"Star"}},"A":{"fontSize":38,"text":[0,0,0,255],"border":[0,0,0,255],"bg":[240,180,60,245],"beam":"Yellow","beamTemp":false,"icon":{"size":1,"color":"Yellow","shape":"Circle"}},"B":{"fontSize":34,"text":[250,220,140,255],"border":[180,150,80,220],"bg":[30,25,18,230],"beam":"White","beamTemp":true,"icon":null},"C":{"fontSize":28,"text":[200,190,170,220],"border":[90,85,75,180],"bg":[15,15,15,190],"beam":null,"beamTemp":false,"icon":null}}}""",
            ["cyberpunk_neon"] = """{"id":"cyberpunk_neon","name":"Киберпанк Неон","isBuiltIn":true,"tiers":{"S+":{"fontSize":45,"text":[10,12,24,255],"border":[255,40,140,255],"bg":[0,245,255,255],"beam":"Cyan","beamTemp":false,"icon":{"size":0,"color":"Cyan","shape":"Diamond"}},"S":{"fontSize":42,"text":[255,255,255,255],"border":[0,245,255,255],"bg":[140,20,120,245],"beam":"Pink","beamTemp":false,"icon":{"size":0,"color":"Pink","shape":"Star"}},"A":{"fontSize":38,"text":[0,245,255,255],"border":[0,200,220,235],"bg":[12,18,34,240],"beam":"Blue","beamTemp":false,"icon":{"size":1,"color":"Cyan","shape":"Circle"}},"B":{"fontSize":34,"text":[190,220,255,255],"border":[70,110,160,220],"bg":[12,16,28,220],"beam":null,"beamTemp":false,"icon":null},"C":{"fontSize":28,"text":[140,160,195,215],"border":[50,65,90,180],"bg":[10,12,20,185],"beam":null,"beamTemp":false,"icon":null}}}""",
            ["dark_minimal"] = """{"id":"dark_minimal","name":"Тёмный Минимализм","isBuiltIn":true,"tiers":{"S+":{"fontSize":44,"text":[15,15,15,255],"border":[255,255,255,255],"bg":[245,245,245,255],"beam":"White","beamTemp":false,"icon":{"size":0,"color":"White","shape":"Star"}},"S":{"fontSize":40,"text":[255,255,255,255],"border":[220,220,220,255],"bg":[35,38,44,250],"beam":"White","beamTemp":false,"icon":{"size":0,"color":"White","shape":"Diamond"}},"A":{"fontSize":36,"text":[225,228,232,255],"border":[130,136,145,230],"bg":[20,22,26,235],"beam":"Grey","beamTemp":true,"icon":{"size":1,"color":"White","shape":"Circle"}},"B":{"fontSize":32,"text":[185,190,196,240],"border":[80,85,92,200],"bg":[14,16,19,215],"beam":null,"beamTemp":false,"icon":null},"C":{"fontSize":26,"text":[140,145,152,210],"border":[55,58,64,170],"bg":[10,12,14,180],"beam":null,"beamTemp":false,"icon":null}}}""",
            ["toxic_venom"] = """{"id":"toxic_venom","name":"Токсичный Яд","isBuiltIn":true,"tiers":{"S+":{"fontSize":45,"text":[10,28,14,255],"border":[120,255,90,255],"bg":[210,255,160,255],"beam":"Green","beamTemp":false,"icon":{"size":0,"color":"Green","shape":"Star"}},"S":{"fontSize":42,"text":[215,255,180,255],"border":[80,220,100,255],"bg":[18,72,34,245],"beam":"Green","beamTemp":false,"icon":{"size":0,"color":"Green","shape":"Diamond"}},"A":{"fontSize":38,"text":[160,245,175,255],"border":[65,170,95,230],"bg":[12,32,20,235],"beam":"Green","beamTemp":true,"icon":{"size":1,"color":"Green","shape":"Circle"}},"B":{"fontSize":34,"text":[185,220,190,240],"border":[60,105,72,210],"bg":[12,20,15,220],"beam":null,"beamTemp":false,"icon":null},"C":{"fontSize":28,"text":[140,165,145,215],"border":[45,65,50,180],"bg":[10,14,12,185],"beam":null,"beamTemp":false,"icon":null}}}""",
            ["ultrawide_contrast"] = """{"id":"ultrawide_contrast","name":"Ultrawide Контраст","isBuiltIn":true,"tiers":{"S+":{"fontSize":45,"text":[170,15,15,255],"border":[255,205,70,255],"bg":[255,252,240,255],"beam":"Red","beamTemp":false,"icon":{"size":0,"color":"Red","shape":"Star"}},"S":{"fontSize":44,"text":[255,245,200,255],"border":[255,190,60,255],"bg":[120,24,24,255],"beam":"Yellow","beamTemp":false,"icon":{"size":0,"color":"Yellow","shape":"Star"}},"A":{"fontSize":40,"text":[255,240,190,255],"border":[235,175,65,255],"bg":[22,28,42,250],"beam":"Orange","beamTemp":false,"icon":{"size":1,"color":"Orange","shape":"Circle"}},"B":{"fontSize":36,"text":[235,232,225,255],"border":[140,125,95,235],"bg":[16,20,28,235],"beam":"White","beamTemp":true,"icon":null},"C":{"fontSize":30,"text":[195,190,180,230],"border":[90,85,75,200],"bg":[12,14,18,205],"beam":null,"beamTemp":false,"icon":null}}}"""
        };
        foreach (var (id, json) in builtIns)
        {
            var p = Path.Combine(_stylesDir, $"{id}.json");
            if (!File.Exists(p)) File.WriteAllText(p, json);
        }
    }

    public void Dispose() { }
}
