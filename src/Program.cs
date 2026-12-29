using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using ExileCompanion.Modules.AltarScanner;
using ExileCompanion.Modules.AutoFilter;
using ExileCompanion.Modules.CampaignTracker;
using ExileCompanion.Modules.FarmTracker;
using ExileCompanion.Modules.GameTweaks;
using ExileCompanion.Modules.PriceChecker;
using ExileCompanion.Modules.RegexHelper;
using ExileCompanion.Modules.Settings;
using ExileCompanion.Modules.Threat;
using ExileCompanion.UI;

namespace ExileCompanion;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var appDir = AppContext.BaseDirectory;
        bool isAdmin = CheckIsAdmin();
        var config = new ConfigStore(appDir);
        var economy = new EconomySyncService(config);
        var events = new SimpleEventBus();
        var ipc = new IpcRouter();
        var hotkeys = new HotkeyManager();
        var registry = new ModuleRegistry();

        var appearance = config.GetSection("appearance");
        int winW = appearance["windowWidth"]?.GetValue<int>() ?? 1360;
        int winH = appearance["windowHeight"]?.GetValue<int>() ?? 820;
        var mainWindow = new MainWindow(ipc, appDir, winW, winH);
        mainWindow.OnWindowResized += (w, h) =>
        {
            var appSec = config.GetSection("appearance");
            appSec["windowWidth"] = w;
            appSec["windowHeight"] = h;
            config.Save();
        };
        _ = mainWindow.Handle; // ensure UI STA handle exists immediately for BeginInvoke
        var hud = new HudOverlayForm(mainWindow);
        var initialPopupSkin = appearance["popupSkin"]?.GetValue<string>() ?? "obsidian-brass";
        var initialHudTheme = appearance["hudTheme"]?.GetValue<string>() ?? "obsidian-brass";
        hud.ApplyThemeFromJson(Path.Combine(appDir, "wwwroot", "themes", initialHudTheme, "theme.json"));

        var pcCfg = config.GetModuleSection("pricechecker");
        Point? savedPcPos = pcCfg["popupX"] is not null && pcCfg["popupY"] is not null
            ? new Point(pcCfg["popupX"]!.GetValue<int>(), pcCfg["popupY"]!.GetValue<int>())
            : null;
        var priceOverlay = new PriceOverlayWindow(mainWindow, ipc, Path.Combine(appDir, "wwwroot"), initialPopupSkin, savedPcPos);

        var ctx = new ModuleContext
        {
            AppDir = appDir,
            IsAdmin = isAdmin,
            Config = config,
            Economy = economy,
            Events = events,
            UiPush = mainWindow,
            Log = msg => { /* log sink */ }
        };

        // Register all built-in modules (extensible: add new ICompanionModule here!)
        var threatMod = new ThreatModule();
        threatMod.AttachHud(hud);
        var autoFilterMod = new AutoFilterModule();
        var priceMod = new PriceCheckerModule();
        priceMod.AttachOverlay(priceOverlay);
        var tweaksMod = new GameTweaksModule();
        var altarOverlay = new AltarOverlayForm(mainWindow);
        var altarMod = new AltarScannerModule();
        altarMod.AttachOverlay(altarOverlay);
        var regexMod = new RegexHelperModule();
        var farmMod = new FarmTrackerModule();
        var campCfg = config.GetModuleSection("campaign");
        Point? savedCampPos = campCfg["overlayX"] is not null && campCfg["overlayY"] is not null
            ? new Point(campCfg["overlayX"]!.GetValue<int>(), campCfg["overlayY"]!.GetValue<int>())
            : null;
        var campOverlay = new CampaignOverlayForm(mainWindow, savedCampPos);
        var campMod = new CampaignTrackerModule();
        campMod.AttachOverlay(campOverlay);
        var settingsMod = new SettingsModule();

        registry.RegisterBuiltIn(threatMod);
        registry.RegisterBuiltIn(autoFilterMod);
        registry.RegisterBuiltIn(priceMod);
        registry.RegisterBuiltIn(regexMod);
        registry.RegisterBuiltIn(tweaksMod);
        registry.RegisterBuiltIn(altarMod);
        registry.RegisterBuiltIn(farmMod);
        registry.RegisterBuiltIn(campMod);
        registry.RegisterBuiltIn(settingsMod);

        foreach (var mod in registry.Modules)
        {
            mod.InitializeAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
            mod.RegisterIpcHandlers(ipc);
            if (config.IsModuleEnabled(mod.Id, mod.EnabledByDefault))
                mod.RegisterHotkeys(hotkeys);
        }

        // CLI --test / --selftest mode
        if (args.Contains("--test", StringComparer.OrdinalIgnoreCase))
        {
            threatMod.RunDiagnosticScan();
            return;
        }
        if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            var report = Task.Run(() => priceMod.RunSelfTestAsync()).GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(appDir, "selftest_report.txt"), report, System.Text.Encoding.UTF8);
            Environment.Exit(0);
            return;
        }

        // Register Core App IPC commands
        ipc.Register("app.init", (_, _) => Task.FromResult<object?>(new
        {
            version = SelfUpdater.CurrentVersion,
            isAdmin,
            hotkeyConflicts = hotkeys.Conflicts,
            hotkeyStatuses = hotkeys.Statuses,
            config = config.GetRootSnapshot(),
            themes = ListThemes(Path.Combine(appDir, "wwwroot", "themes")),
            modules = registry.Modules.Select(m => new
            {
                m.Id, m.DisplayName, m.IconId, m.NavOrder, m.RequiresAdmin,
                enabled = config.IsModuleEnabled(m.Id, m.EnabledByDefault),
                status = m.GetStatus()
            }).ToList(),
            economy = new
            {
                economy.Current.League,
                economy.Current.UpdatedAtUtc,
                economy.Current.DivineToChaos,
                economy.Current.DivineToExalted,
                economy.Current.AvailableLeagues,
                itemCount = economy.Current.Items.Count
            }
        }));

        ipc.Register("app.windowAction", (payload, _) =>
        {
            var act = payload?.GetProperty("action").GetString();
            mainWindow.BeginInvoke(() =>
            {
                if (act == "min") mainWindow.WindowState = FormWindowState.Minimized;
                else if (act == "max") mainWindow.WindowState = mainWindow.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                else if (act == "close") mainWindow.Hide();
                else if (act == "dragStart") mainWindow.StartWindowDrag();
                else if (act == "dragMove")
                {
                    int dx = payload?.GetProperty("dx").GetInt32() ?? 0;
                    int dy = payload?.GetProperty("dy").GetInt32() ?? 0;
                    mainWindow.MoveWindowDrag(dx, dy);
                }
            });
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("app.setAppearance", (payload, _) =>
        {
            if (payload.HasValue) config.UpdateSection("appearance", payload.Value);
            var appSec = config.GetSection("appearance");
            var pSkin = appSec["popupSkin"]?.GetValue<string>() ?? "obsidian-brass";
            var hTheme = appSec["hudTheme"]?.GetValue<string>() ?? "obsidian-brass";
            priceOverlay.SetSkin(pSkin);
            hud.ApplyThemeFromJson(Path.Combine(appDir, "wwwroot", "themes", hTheme, "theme.json"));
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("app.reloadUi", (_, _) =>
        {
            mainWindow.ReloadUi();
            priceOverlay.ReloadSkin();
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("app.openFolder", (payload, _) =>
        {
            var kind = payload?.GetProperty("kind").GetString() ?? "app";
            var target = kind switch
            {
                "themes" => Path.Combine(appDir, "wwwroot", "themes"),
                "data" => config.DataDir,
                "sounds" => Path.Combine(appDir, "sounds", "custom"),
                _ => appDir
            };
            Directory.CreateDirectory(target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("app.getHotkeys", (_, _) => Task.FromResult<object?>(new { statuses = hotkeys.Statuses, conflicts = hotkeys.Conflicts }));

        ipc.Register("app.toggleModule", (payload, _) =>
        {
            var id = payload?.GetProperty("id").GetString() ?? "";
            bool en = payload?.GetProperty("enabled").GetBoolean() ?? true;
            config.SetModuleEnabled(id, en);
            var mod = registry.Get(id);
            if (mod is not null)
            {
                if (en) mod.RegisterHotkeys(hotkeys);
                else hotkeys.UnregisterOwner(id);
            }
            return Task.FromResult<object?>(new { id, enabled = en });
        });

        ipc.Register("app.restartAsAdmin", (_, _) =>
        {
            var exe = Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                mainWindow.AllowRealClose = true;
                Application.Exit();
            }
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("data.syncAll", async (_, ct) =>
        {
            var snap = await economy.SyncAllAsync((pct, msg) =>
                mainWindow.Push("data.syncProgress", new { percent = pct, message = msg }), ct);
            return new { snap.League, snap.DivineToChaos, snap.DivineToExalted, itemCount = snap.Items.Count, snap.UpdatedAtUtc };
        });

        ipc.Register("app.checkUpdate", async (_, ct) => await SelfUpdater.CheckForUpdateAsync(ct));

        ipc.Register("app.installUpdate", async (payload, ct) =>
        {
            var dlUrl = payload?.TryGetProperty("downloadUrl", out var u) == true ? u.GetString() : null;
            if (string.IsNullOrWhiteSpace(dlUrl)) return new { ok = false, message = "Нет ссылки на архив обновления" };
            var (ok, msg) = await SelfUpdater.DownloadAndLaunchUpdaterAsync(dlUrl, appDir, ct);
            if (ok)
            {
                mainWindow.BeginInvoke(() =>
                {
                    mainWindow.AllowRealClose = true;
                    Application.Exit();
                });
            }
            return new { ok, message = msg };
        });

        var tray = new TrayManager(mainWindow, Path.Combine(appDir, "assets", "icons"), registry, () =>
        {
            mainWindow.AllowRealClose = true;
            Application.Exit();
        });
        threatMod.OnTrayStateChanged += st => tray.SetState(st);

        Application.Run(mainWindow);

        tray.Dispose();
        hotkeys.Dispose();
        registry.Dispose();
    }

    private static bool CheckIsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static List<JsonElement> ListThemes(string themesDir)
    {
        var list = new List<JsonElement>();
        if (!Directory.Exists(themesDir)) return list;
        foreach (var dir in Directory.GetDirectories(themesDir))
        {
            var meta = Path.Combine(dir, "theme.json");
            if (!File.Exists(meta)) continue;
            try { list.Add(JsonDocument.Parse(File.ReadAllText(meta)).RootElement.Clone()); } catch { }
        }
        return list;
    }
}
