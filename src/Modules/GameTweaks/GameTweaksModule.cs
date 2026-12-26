using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Modules.GameTweaks;

public sealed class GameTweaksModule : ICompanionModule
{
    public string Id => "gametweaks";
    public string DisplayName => "Оптимизация PoE 2";
    public string IconId => "sliders";
    public int NavOrder => 40;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;
    private string _backupDir = "";

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _backupDir = Path.Combine(ctx.Config.DataDir, "gametweaks_backup");
        Directory.CreateDirectory(_backupDir);

        var cfg = _ctx.Config.GetModuleSection(Id);
        if (string.IsNullOrWhiteSpace(cfg["poe2GameDir"]?.GetValue<string>()))
        {
            var detected = DetectPoe2InstallDir();
            if (!string.IsNullOrEmpty(detected))
            {
                cfg["poe2GameDir"] = detected;
                _ctx.Config.Save();
            }
        }
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("gametweaks.getConfig", (_, _) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            var gameDir = cfg["poe2GameDir"]?.GetValue<string>() ?? "";
            bool hasBackup = Directory.Exists(_backupDir) && Directory.GetFiles(_backupDir, "*", SearchOption.AllDirectories).Length > 0;
            bool gameRunning = IsGameRunning();
            return Task.FromResult<object?>(new
            {
                config = cfg.DeepClone(),
                gameDirFound = !string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir),
                hasBackup,
                gameRunning,
                iniPath = GetProductionIniPath()
            });
        });

        ipc.Register("gametweaks.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("gametweaks.detectDir", (_, _) =>
        {
            var dir = DetectPoe2InstallDir();
            if (!string.IsNullOrEmpty(dir))
            {
                _ctx.Config.GetModuleSection(Id)["poe2GameDir"] = dir;
                _ctx.Config.Save();
            }
            return Task.FromResult<object?>(new { found = !string.IsNullOrEmpty(dir), path = dir ?? "" });
        });

        ipc.Register("gametweaks.applyIniPreset", (_, _) =>
        {
            if (IsGameRunning())
                return Task.FromResult<object?>(new { ok = false, message = "Закройте PoE 2 перед применением настроек!" });

            var ini = GetProductionIniPath();
            if (!File.Exists(ini))
                return Task.FromResult<object?>(new { ok = false, message = $"Не найден {ini}" });

            var bak = Path.Combine(_backupDir, "poe2_production_Config.ini.bak");
            if (!File.Exists(bak)) File.Copy(ini, bak, overwrite: true);

            var cfg = _ctx.Config.GetModuleSection(Id);
            bool fpsBoost = cfg["fpsBoostIni"]?.GetValue<bool>() ?? true;
            var lines = File.ReadAllLines(ini).ToList();
            if (fpsBoost)
            {
                SetIniValue(lines, "DISPLAY", "vsync", "false");
                SetIniValue(lines, "DISPLAY", "shadow_type", "Low");
                SetIniValue(lines, "DISPLAY", "global_illumination_detail", "Off");
                SetIniValue(lines, "DISPLAY", "bloom_strength", "0.00");
                SetIniValue(lines, "DISPLAY", "dynamic_resolution_fps", "60");
            }
            File.WriteAllLines(ini, lines);

            cfg["lastAppliedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _ctx.Config.Save();
            return Task.FromResult<object?>(new { ok = true, message = "FPS-пресет применён к poe2_production_Config.ini (бэкап сохранён)." });
        });

        ipc.Register("gametweaks.restoreBackup", (_, _) =>
        {
            var bak = Path.Combine(_backupDir, "poe2_production_Config.ini.bak");
            var ini = GetProductionIniPath();
            if (!File.Exists(bak))
                return Task.FromResult<object?>(new { ok = false, message = "Резервная копия ещё не создана." });

            File.Copy(bak, ini, overwrite: true);
            return Task.FromResult<object?>(new { ok = true, message = "Оригинальный poe2_production_Config.ini восстановлен." });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Idle, "Готов");

    public void Dispose() { }

    private string GetProductionIniPath()
    {
        var poeDir = _ctx.Config.GetSection("general")["poe2Folder"]?.GetValue<string>()
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile 2");
        return Path.Combine(poeDir, "poe2_production_Config.ini");
    }

    private static bool IsGameRunning() =>
        Process.GetProcessesByName("PathOfExileSteam").Length > 0 ||
        Process.GetProcessesByName("PathOfExile").Length > 0;

    private static string? DetectPoe2InstallDir()
    {
        var candidates = new[]
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2",
            @"D:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"F:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2"
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static void SetIniValue(List<string> lines, string section, string key, string value)
    {
        int secIdx = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (secIdx < 0)
        {
            lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }
        int endIdx = lines.FindIndex(secIdx + 1, l => l.TrimStart().StartsWith("["));
        if (endIdx < 0) endIdx = lines.Count;
        for (int i = secIdx + 1; i < endIdx; i++)
        {
            if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return;
            }
        }
        lines.Insert(secIdx + 1, $"{key}={value}");
    }
}
