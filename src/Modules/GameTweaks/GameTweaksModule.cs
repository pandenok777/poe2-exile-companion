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
            var ggpxPath = FindGgpxEditor();
            var ggpxBackupDir = FindGgpxBackupDir();
            int ggpxBackupCount = !string.IsNullOrEmpty(ggpxBackupDir) ? Directory.GetDirectories(ggpxBackupDir).Length : 0;
            return Task.FromResult<object?>(new
            {
                config = cfg.DeepClone(),
                gameDirFound = !string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir),
                hasBackup,
                gameRunning,
                iniPath = GetProductionIniPath(),
                ggpxFound = !string.IsNullOrEmpty(ggpxPath),
                ggpxPath = ggpxPath ?? "",
                ggpxBackupCount
            });
        });

        ipc.Register("gametweaks.openGgpxBackup", (_, _) =>
        {
            var dir = FindGgpxBackupDir();
            if (string.IsNullOrEmpty(dir))
                return Task.FromResult<object?>(new { ok = false, message = "Папка бэкапов GgpXeditUI не найдена." });
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            return Task.FromResult<object?>(new { ok = true, message = "Открыта папка бэкапов GGPK. Оригиналы восстанавливаются через GgpXeditUI (при закрытой PoE 2)." });
        });

        ipc.Register("gametweaks.launchGgpx", (_, _) =>
        {
            if (IsGameRunning())
                return Task.FromResult<object?>(new { ok = false, message = "Закройте PoE 2 перед запуском GgpXeditUI!" });
            var exe = FindGgpxEditor();
            if (string.IsNullOrEmpty(exe))
                return Task.FromResult<object?>(new { ok = false, message = "GgpXeditUI.exe не найден (проверьте путь к Ассистенту ПОЕ кинтаро)." });
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
            return Task.FromResult<object?>(new { ok = true, message = "Запущен GgpXeditUI.exe для применения GGPK-патчей." });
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
            var lines = File.ReadAllLines(ini).ToList();
            var applied = new List<string>();
            if (cfg["optVsync"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "vsync", "false"); applied.Add("VSync Off"); }
            if (cfg["optShadows"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "shadow_type", "Low"); applied.Add("Тени Low"); }
            if (cfg["optGi"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "global_illumination_detail", "Off"); applied.Add("GI Off"); }
            if (cfg["optBloom"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "bloom_strength", "0.00"); applied.Add("Bloom 0"); }
            if (cfg["optDynRes"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "dynamic_resolution_fps", "60"); applied.Add("DynRes 60"); }
            if (cfg["optWater"]?.GetValue<bool>() ?? false) { SetIniValue(lines, "DISPLAY", "water_detail", "Low"); applied.Add("Вода Low"); }
            if (cfg["optLights"]?.GetValue<bool>() ?? false) { SetIniValue(lines, "DISPLAY", "lights_detail", "Low"); applied.Add("Свет Low"); }
            File.WriteAllLines(ini, lines);

            cfg["lastAppliedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _ctx.Config.Save();
            var summary = applied.Count > 0 ? string.Join(", ", applied) : "ничего не выбрано";
            return Task.FromResult<object?>(new { ok = true, message = $"Применено: {summary} (бэкап сохранён)." });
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

    private static string? FindGgpxBackupDir()
    {
        var userDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var candidates = new[]
        {
            Path.Combine(userDocs, "Ассистент ПОЕ кинтаро", "backup"),
            @"C:\Users\Dmitry\Documents\Ассистент ПОЕ кинтаро\backup"
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static string? FindGgpxEditor()
    {
        var userDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var candidates = new[]
        {
            Path.Combine(userDocs, "Ассистент ПОЕ кинтаро", "dependencies", "ggpxeditor", "GgpXeditUI.exe"),
            @"C:\Users\Dmitry\Documents\Ассистент ПОЕ кинтаро\dependencies\ggpxeditor\GgpXeditUI.exe"
        };
        return candidates.FirstOrDefault(File.Exists);
    }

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
