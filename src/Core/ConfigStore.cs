using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExileCompanion.Core;

public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _appDir;
    private readonly string _configPath;
    private readonly string _offsetsPath;
    private readonly object _lock = new();
    private JsonObject _root = new();

    public string DataDir => Path.Combine(_appDir, "data");
    public string BackupsDir => Path.Combine(_appDir, "backups");
    public string ConfigPath => _configPath;
    public string OffsetsPath => _offsetsPath;

    public ConfigStore(string appDir)
    {
        _appDir = appDir;
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(BackupsDir);
        _configPath = Path.Combine(DataDir, "user_config.json");
        _offsetsPath = Path.Combine(DataDir, "offsets.json");
        LoadOrCreate();
    }

    private void LoadOrCreate()
    {
        lock (_lock)
        {
            if (File.Exists(_configPath))
            {
                try
                {
                    var text = File.ReadAllText(_configPath);
                    _root = JsonNode.Parse(text)?.AsObject() ?? CreateDefaultRoot();
                    EnsureDefaults(_root);
                    return;
                }
                catch
                {
                    var corrupted = Path.Combine(BackupsDir, $"corrupted_config_{DateTime.Now:yyyyMMdd_HHmmss}.json");
                    try { File.Copy(_configPath, corrupted, true); } catch { }
                }
            }

            _root = CreateDefaultRoot();
            TryAutoImportLegacyThreatPresser();
            SaveLocked();
        }
    }

    private static JsonObject CreateDefaultRoot()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var poe2Dir = Path.Combine(docs, "My Games", "Path of Exile 2");
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["general"] = new JsonObject
            {
                ["league"] = "Conquerors of Wraeclast",
                ["ownAccountName"] = "ZloyENOT777#0089",
                ["poe2Folder"] = poe2Dir,
                ["minimizeToTray"] = true,
                ["startWithWindows"] = false,
                ["autoSyncIntervalHours"] = 6
            },
            ["appearance"] = new JsonObject
            {
                ["mainTheme"] = "obsidian-brass",
                ["popupSkin"] = "obsidian-brass",
                ["hudTheme"] = "obsidian-brass",
                ["sidebarExpanded"] = false,
                ["windowWidth"] = 1220,
                ["windowHeight"] = 760
            },
            ["enabledModules"] = new JsonObject
            {
                ["threat"] = true,
                ["autofilter"] = true,
                ["pricechecker"] = true,
                ["settings"] = true
            },
            ["modules"] = new JsonObject
            {
                ["threat"] = new JsonObject
                {
                    ["threatEnabled"] = false,
                    ["scanIntervalMs"] = 500,
                    ["pressKey"] = "w",
                    ["pressIntervalMs"] = 333,
                    ["threatRadiusMeters"] = 3,
                    ["holdThreatKey"] = false,
                    ["threatHoldDurationSeconds"] = 2,
                    ["hpEnabled"] = true,
                    ["hpCheckIntervalMs"] = 1000,
                    ["hpThresholdPercent"] = 90,
                    ["hpKeys"] = "1",
                    ["hpPressIntervalMs"] = 150,
                    ["manaEnabled"] = true,
                    ["manaCheckIntervalMs"] = 1500,
                    ["manaThresholdPercent"] = 55,
                    ["manaKeys"] = "2",
                    ["manaPressIntervalMs"] = 150,
                    ["toggleHotkey"] = "Q",
                    ["toggleModifiers"] = 2,
                    ["onlyWhenGameActive"] = true,
                    ["hudX"] = 18,
                    ["hudY"] = 150,
                    ["hudOpacity"] = 0.92
                },
                ["autofilter"] = new JsonObject
                {
                    ["activeProfile"] = "t15_strict",
                    ["activeFilterStyle"] = "obsidian_brass",
                    ["outputFileName"] = "ExileCompanion.filter",
                    ["soundMode"] = "random",
                    ["selectedSoundThemes"] = new JsonArray("dota2", "warcraft3", "diablo2", "ru_memes", "casino", "simpsons"),
                    ["tierSounds"] = new JsonObject(),
                    ["soundVolume"] = 220,
                    ["soundSeed"] = 1337,
                    ["fontScaleOffset"] = 0,
                    ["keepUnknownNewPatchItems"] = true
                },
                ["pricechecker"] = new JsonObject
                {
                    ["hotkey"] = "D",
                    ["modifiers"] = 2,
                    ["openBrowserHotkey"] = "D",
                    ["openBrowserModifiers"] = 3,
                    ["fastSaleDiscountPercent"] = 15,
                    ["statMinMultiplier"] = 0.88,
                    ["autoHideOnMouseLeave"] = true,
                    ["pauseThreatWhileOpen"] = true,
                    ["excludeOwnAccount"] = true
                }
            }
        };
    }

    private static void EnsureDefaults(JsonObject root)
    {
        var def = CreateDefaultRoot();
        foreach (var kv in def)
        {
            if (root[kv.Key] is null)
                root[kv.Key] = kv.Value?.DeepClone();
        }
    }

    public bool TryAutoImportLegacyThreatPresser(string? customFolder = null)
    {
        var folder = customFolder ?? @"F:\poe2_threat_presser\publish_new";
        if (!Directory.Exists(folder)) return false;
        bool imported = false;

        var legacyCfg = Path.Combine(folder, "config.json");
        if (File.Exists(legacyCfg))
        {
            try
            {
                var doc = JsonNode.Parse(File.ReadAllText(legacyCfg))?.AsObject();
                if (doc is not null)
                {
                    var target = GetModuleSection("threat");
                    foreach (var kv in doc)
                    {
                        var camel = char.ToLowerInvariant(kv.Key[0]) + kv.Key[1..];
                        target[camel] = kv.Value?.DeepClone();
                    }
                    imported = true;
                }
            }
            catch { }
        }

        var legacyOff = Path.Combine(folder, "offsets.json");
        if (File.Exists(legacyOff) && (!File.Exists(_offsetsPath) || customFolder is not null))
        {
            try
            {
                File.Copy(legacyOff, _offsetsPath, true);
                imported = true;
            }
            catch { }
        }

        if (imported) SaveLocked();
        return imported;
    }

    public JsonObject GetRootSnapshot()
    {
        lock (_lock) return _root.DeepClone().AsObject();
    }

    public JsonObject GetSection(string name)
    {
        lock (_lock)
        {
            if (_root[name] is not JsonObject obj)
            {
                obj = new JsonObject();
                _root[name] = obj;
            }
            return obj;
        }
    }

    public JsonObject GetModuleSection(string moduleId)
    {
        lock (_lock)
        {
            var mods = GetSection("modules");
            if (mods[moduleId] is not JsonObject obj)
            {
                obj = new JsonObject();
                mods[moduleId] = obj;
            }
            return obj;
        }
    }

    public bool IsModuleEnabled(string moduleId, bool defaultVal = true)
    {
        lock (_lock)
        {
            var en = GetSection("enabledModules");
            return en[moduleId]?.GetValue<bool>() ?? defaultVal;
        }
    }

    public void SetModuleEnabled(string moduleId, bool enabled)
    {
        lock (_lock)
        {
            GetSection("enabledModules")[moduleId] = enabled;
            SaveLocked();
        }
    }

    public void UpdateSection(string section, JsonElement patch)
    {
        lock (_lock)
        {
            var target = GetSection(section);
            foreach (var prop in patch.EnumerateObject())
                target[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());
            SaveLocked();
        }
    }

    public void UpdateModuleSection(string moduleId, JsonElement patch)
    {
        lock (_lock)
        {
            var target = GetModuleSection(moduleId);
            foreach (var prop in patch.EnumerateObject())
                target[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());
            SaveLocked();
        }
    }

    public void Save()
    {
        lock (_lock) SaveLocked();
    }

    private void SaveLocked()
    {
        var tmp = _configPath + ".tmp";
        File.WriteAllText(tmp, _root.ToJsonString(JsonOpts));
        File.Move(tmp, _configPath, true);
    }
}
