using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.UI;

namespace ExileCompanion.Modules.Threat;

public static class Win32Input
{
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public INPUTUNION u; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public HARDWAREINPUT hi; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);

    public static bool TryParseKey(string token, out Keys key)
    {
        key = Keys.None;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var t = token.Trim();
        if (t.Length == 1 && char.IsDigit(t[0]))
        {
            key = Keys.D0 + (t[0] - '0');
            return true;
        }
        if (t.Equals("Space", StringComparison.OrdinalIgnoreCase)) { key = Keys.Space; return true; }
        return Enum.TryParse(t, true, out key) && Enum.IsDefined(typeof(Keys), key) && key != Keys.None;
    }

    public static List<Keys> ParseKeyList(string? text)
    {
        var list = new List<Keys>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var p in text.Split(new[] { ',', ';', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (TryParseKey(p, out var k)) list.Add(k);
        return list;
    }

    private static bool IsExtendedKey(Keys key) => key is Keys.Insert or Keys.Delete or Keys.Home or Keys.End
        or Keys.PageUp or Keys.PageDown or Keys.Left or Keys.Right or Keys.Up or Keys.Down
        or Keys.RControlKey or Keys.RMenu or Keys.Divide;

    public static void SendKey(Keys key, bool keyUp)
    {
        ushort vk = (ushort)(key & Keys.KeyCode);
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        uint ext = IsExtendedKey(key) ? KEYEVENTF_EXTENDEDKEY : 0;
        uint flags = scan != 0 ? (KEYEVENTF_SCANCODE | ext) : ext;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        var input = new[]
        {
            new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION
                {
                    ki = new KEYBDINPUT { wVk = scan != 0 ? (ushort)0 : vk, wScan = scan, dwFlags = flags }
                }
            }
        };
        SendInput(1, input, Marshal.SizeOf<INPUT>());
    }

    public static void PressKey(Keys key)
    {
        SendKey(key, false);
        Thread.Sleep(18);
        SendKey(key, true);
    }

    public static void SendHardwareCopyChord(bool withAlt, uint triggerVk)
    {
        static INPUT ScanInput(ushort scan, bool up) => new()
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION { ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0u) } }
        };

        // Wait briefly for user to release trigger key (e.g. 'D') and modifiers (e.g. Alt in Alt+D)
        for (int i = 0; i < 16; i++)
        {
            bool trigDown = (GetAsyncKeyState((int)triggerVk) & 0x8000) != 0;
            bool altDown = (GetAsyncKeyState(0x12 /* VK_MENU */) & 0x8000) != 0;
            if (!trigDown && (!withAlt || !altDown)) break;
            Thread.Sleep(10);
        }

        // Hardware scan codes: LCtrl = 0x1D, LAlt = 0x38, C = 0x2E
        ushort trigScan = (ushort)MapVirtualKey(triggerVk, 0);
        var release = new List<INPUT> { ScanInput(0x38, true), ScanInput(0x1D, true) };
        if (trigScan != 0) release.Add(ScanInput(trigScan, true));
        SendInput((uint)release.Count, release.ToArray(), Marshal.SizeOf<INPUT>());
        Thread.Sleep(20);

        var down = new List<INPUT> { ScanInput(0x1D, false) };
        if (withAlt) down.Add(ScanInput(0x38, false));
        down.Add(ScanInput(0x2E, false));
        SendInput((uint)down.Count, down.ToArray(), Marshal.SizeOf<INPUT>());
        Thread.Sleep(30);

        var up = new List<INPUT> { ScanInput(0x2E, true) };
        if (withAlt) up.Add(ScanInput(0x38, true));
        up.Add(ScanInput(0x1D, true));
        SendInput((uint)up.Count, up.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static bool IsProcessWindowActive(int targetPid)
    {
        if (targetPid <= 0) return false;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint fgPid);
        return fgPid == (uint)targetPid;
    }

    public static bool IsPoe2Foreground(IEnumerable<string> processNames, out int pid)
    {
        pid = 0;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint upid);
        pid = (int)upid;
        try
        {
            using var p = Process.GetProcessById(pid);
            return processNames.Any(n => p.ProcessName.Equals(n, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }
}

public sealed class ThreatModule : ICompanionModule
{
    public string Id => "threat";
    public string DisplayName => "Помощник";
    public string IconId => "threat";
    public int NavOrder => 10;
    public bool RequiresAdmin => true;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;
    private IHotkeyRegistry? _hotkeys;
    private Offsets _offsets = new();
    private GameMemory _mem = null!;
    private ThreatScanner _scanner = null!;
    private System.Threading.Timer? _loopTimer;
    private HudOverlayForm? _hud;

    private bool _running;
    private bool _pausedByOverlay;
    private int _hpPct = 100;
    private int _manaPct = 100;
    private int _threatCount;
    private int _threatKeyIdx;
    private Keys? _heldThreatKey;
    private DateTime _holdUntilUtc = DateTime.MinValue;
    private DateTime _lastThreatScan = DateTime.MinValue;
    private DateTime _lastThreatPress = DateTime.MinValue;
    private DateTime _lastHpCheck = DateTime.MinValue;
    private DateTime _lastManaCheck = DateTime.MinValue;
    private bool _hpBusy;
    private bool _manaBusy;
    private int _hudAutoPositionedForPid;
    private readonly List<string> _logs = new();
    private readonly object _memLock = new();

    public event Action<ModuleHealthState>? OnTrayStateChanged;

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        ReloadOffsets();

        _ctx.Events.Subscribe<PriceOverlayOpenedEvent>(e =>
        {
            var pause = _ctx.Config.GetModuleSection("pricechecker")["pauseThreatWhileOpen"]?.GetValue<bool>() ?? true;
            if (pause)
            {
                _pausedByOverlay = e.IsOpen;
                if (e.IsOpen) ReleaseHeldThreatKey();
            }
        });

        _loopTimer = new System.Threading.Timer(_ => Tick(), null, 400, 120);
        UpdateHudPosition();
        return Task.CompletedTask;
    }

    public void AttachHud(HudOverlayForm hud)
    {
        _hud = hud;
        _hud.OnPositionChanged += (x, y) =>
        {
            if (_ctx is null) return;
            var cfg = _ctx.Config.GetModuleSection(Id);
            cfg["hudAutoPosition"] = false;
            cfg["hudX"] = x;
            cfg["hudY"] = y;
            _ctx.Config.Save();
        };
    }

    public void ReloadOffsets()
    {
        lock (_memLock)
        {
            _mem?.Dispose();
            _offsets = Offsets.Load(_ctx.Config.OffsetsPath);
            _mem = new GameMemory(_offsets);
            _scanner = new ThreatScanner(_offsets, _mem);
        }
    }

    private void AddLog(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        lock (_logs)
        {
            _logs.Insert(0, line);
            if (_logs.Count > 60) _logs.RemoveAt(_logs.Count - 1);
        }
        _ctx.UiPush.Push("threat.log", new { line });
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("threat.getConfig", (_, _) =>
        {
            List<string> logCopy;
            lock (_logs) logCopy = new List<string>(_logs);
            return Task.FromResult<object?>(new
            {
                config = _ctx.Config.GetModuleSection(Id).DeepClone(),
                running = _running,
                isAdmin = _ctx.IsAdmin,
                attachedPid = _mem.ProcessId,
                memoryStatus = _mem.Status,
                hpPct = _hpPct,
                manaPct = _manaPct,
                threatCount = _threatCount,
                logs = logCopy
            });
        });

        ipc.Register("threat.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            UpdateHudPosition();
            if (_hotkeys is not null)
            {
                _hotkeys.UnregisterOwner(Id);
                RegisterHotkeys(_hotkeys);
            }
            if (!(_ctx.Config.GetModuleSection(Id)["holdThreatKey"]?.GetValue<bool>() ?? false))
                ReleaseHeldThreatKey();
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("threat.toggle", (_, _) =>
        {
            Toggle();
            return Task.FromResult<object?>(new { running = _running });
        });

        ipc.Register("threat.toggleHudMove", (_, _) =>
        {
            bool next = !(_hud?.IsMovable ?? false);
            _hud?.SetMovable(next);
            return Task.FromResult<object?>(new { movable = next });
        });

        ipc.Register("threat.resetHudAuto", (_, _) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            cfg["hudAutoPosition"] = true;
            _ctx.Config.Save();
            _hud?.SetMovable(false);
            UpdateHudPosition();
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("threat.testScan", (_, _) => Task.FromResult<object?>(RunDiagnosticScan()));

        ipc.Register("threat.importLegacy", (payload, _) =>
        {
            string? folder = payload.HasValue && payload.Value.TryGetProperty("folder", out var f) ? f.GetString() : null;
            bool ok = _ctx.Config.TryAutoImportLegacyThreatPresser(folder);
            ReloadOffsets();
            if (_hotkeys is not null) { _hotkeys.UnregisterOwner(Id); RegisterHotkeys(_hotkeys); }
            return Task.FromResult<object?>(new { imported = ok, config = _ctx.Config.GetModuleSection(Id).DeepClone() });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys)
    {
        _hotkeys = hotkeys;
        var cfg = _ctx.Config.GetModuleSection(Id);
        var key = cfg["toggleHotkey"]?.GetValue<string>() ?? "Q";
        uint mods = (uint)(cfg["toggleModifiers"]?.GetValue<int>() ?? 2);
        hotkeys.Register(Id, "Помощник", mods, HotkeyManager.ParseVirtualKey(key), Toggle);
    }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => new[]
    {
        new TrayMenuAction("Помощник (Вкл / Выкл)", Toggle, () => _running),
        new TrayMenuAction("Перемещать / Закрепить HUD", () => _hud?.SetMovable(!(_hud?.IsMovable ?? false)), () => _hud?.IsMovable ?? false),
        new TrayMenuAction("HUD: Авто-позиция (над фласками)", () =>
        {
            _ctx.Config.GetModuleSection(Id)["hudAutoPosition"] = true;
            _ctx.Config.Save();
            _hud?.SetMovable(false);
            UpdateHudPosition();
        })
    };

    public ModuleStatusSnapshot GetStatus()
    {
        if (!_ctx.IsAdmin) return new ModuleStatusSnapshot(ModuleHealthState.Error, "Нужны права Админа");
        if (!_running) return new ModuleStatusSnapshot(ModuleHealthState.Idle, "Выключен");
        if (_threatCount > 0) return new ModuleStatusSnapshot(ModuleHealthState.Warning, $"Угроза: {_threatCount}");
        return new ModuleStatusSnapshot(ModuleHealthState.Active, _mem.Attached ? $"PID {_mem.ProcessId}" : "Ожидание PoE 2");
    }

    public void Toggle()
    {
        if (!_ctx.IsAdmin)
        {
            _ctx.UiPush.Push("app.toast", new { type = "warn", message = "Для Помощника нужны права Администратора!" });
            return;
        }
        _running = !_running;
        if (!_running) ReleaseHeldThreatKey();
        AddLog(_running ? "Помощник ВКЛЮЧЁН" : "Помощник ВЫКЛЮЧЕН");
        UpdateHudPosition();
        NotifyState(showHud: true);
    }

    private void ReleaseHeldThreatKey()
    {
        if (_heldThreatKey.HasValue)
        {
            Win32Input.SendKey(_heldThreatKey.Value, keyUp: true);
            _heldThreatKey = null;
        }
        _holdUntilUtc = DateTime.MinValue;
    }

    private void NotifyState(bool showHud)
    {
        var st = GetStatus();
        OnTrayStateChanged?.Invoke(st.State);
        _ctx.UiPush.Push("threat.stateChanged", new { running = _running, attachedPid = _mem.ProcessId, state = st.State.ToString().ToLowerInvariant() });
        if (showHud || _running)
        {
            bool poeActive = _mem.Attached && Win32Input.IsProcessWindowActive(_mem.ProcessId);
            _hud?.UpdateState(_running, _hpPct, _manaPct, _threatCount, _mem.Attached, poeActive, _pausedByOverlay);
        }
    }

    private void UpdateHudPosition()
    {
        if (_ctx is null || _hud is null) return;
        var cfg = _ctx.Config.GetModuleSection(Id);
        double op = cfg["hudOpacity"]?.GetValue<double>() ?? 0.92;
        bool autoPos = cfg["hudAutoPosition"]?.GetValue<bool>() ?? true;
        if (autoPos)
        {
            IntPtr hwnd = IntPtr.Zero;
            if (_mem.ProcessId > 0)
            {
                try { using var p = Process.GetProcessById(_mem.ProcessId); hwnd = p.MainWindowHandle; } catch { }
            }
            _hud?.ApplyAutoPositionAboveFlasks(hwnd, op);
        }
        else
        {
            int x = cfg["hudX"]?.GetValue<int>() ?? 18;
            int y = cfg["hudY"]?.GetValue<int>() ?? 150;
            _hud?.ApplyPosition(x, y, op);
        }
    }

    private void Tick()
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        var now = DateTime.UtcNow;

        bool hpEn = cfg["hpEnabled"]?.GetValue<bool>() ?? false;
        bool mpEn = cfg["manaEnabled"]?.GetValue<bool>() ?? false;
        bool thEn = cfg["threatEnabled"]?.GetValue<bool>() ?? false;
        int scanMs = Math.Clamp(cfg["scanIntervalMs"]?.GetValue<int>() ?? 500, 100, 30000);
        int hpChkMs = Math.Clamp(cfg["hpCheckIntervalMs"]?.GetValue<int>() ?? 250, 50, 30000);
        int mpChkMs = Math.Clamp(cfg["manaCheckIntervalMs"]?.GetValue<int>() ?? 300, 50, 30000);

        PlayerVitalsResult? vitals = null;
        lock (_memLock)
        {
            if (_ctx.IsAdmin) _mem.Attach();
            if (_mem.Attached && _mem.GameStateAddress != 0)
            {
                vitals = _scanner.ReadPlayerVitals();
                if (vitals.Ok)
                {
                    _hpPct = (int)Math.Round(vitals.HpPercent);
                    _manaPct = (int)Math.Round(vitals.ManaPercent);
                }

                if (thEn && (now - _lastThreatScan).TotalMilliseconds >= scanMs)
                {
                    _lastThreatScan = now;
                    double rad = cfg["threatRadiusMeters"]?.GetValue<double>() ?? 3;
                    var sc = _scanner.Scan(rad);
                    int prev = _threatCount;
                    _threatCount = sc.Ok ? sc.ThreatCount : 0;
                    if (_threatCount > 0 && prev == 0)
                        AddLog($"Угроза ({_threatCount}): {string.Join(", ", sc.ThreatSamples)}");
                }
                else if (!thEn)
                {
                    _threatCount = 0;
                }
            }
        }

        _ctx.UiPush.Push("threat.vitalsTick", new
        {
            running = _running,
            attachedPid = _mem.ProcessId,
            memoryStatus = _mem.Status,
            hpPct = _hpPct,
            manaPct = _manaPct,
            threatCount = _threatCount
        });

        if (_mem.Attached && _mem.ProcessId > 0 && _mem.ProcessId != _hudAutoPositionedForPid)
        {
            _hudAutoPositionedForPid = _mem.ProcessId;
            if (cfg["hudAutoPosition"]?.GetValue<bool>() ?? true)
                UpdateHudPosition();
        }

        bool poeActiveNow = _mem.Attached && Win32Input.IsProcessWindowActive(_mem.ProcessId);
        if (_running) _hud?.UpdateState(true, _hpPct, _manaPct, _threatCount, _mem.Attached, poeActiveNow, _pausedByOverlay);
        else if (!poeActiveNow && !(_hud?.IsMovable ?? false)) _hud?.UpdateState(false, _hpPct, _manaPct, _threatCount, _mem.Attached, false, false);

        if (!_running || _pausedByOverlay || !_ctx.IsAdmin || !_mem.Attached)
        {
            ReleaseHeldThreatKey();
            return;
        }

        bool onlyActive = cfg["onlyWhenGameActive"]?.GetValue<bool>() ?? true;
        if (onlyActive && !Win32Input.IsProcessWindowActive(_mem.ProcessId))
        {
            ReleaseHeldThreatKey();
            return;
        }

        // Release held threat key if hold timer expired
        if (_heldThreatKey.HasValue && now >= _holdUntilUtc)
            ReleaseHeldThreatKey();

        // 1. Auto-HP
        int hpThr = cfg["hpThresholdPercent"]?.GetValue<int>() ?? 90;
        if (hpEn && vitals is { Ok: true, HpCurrent: > 0 } && _hpPct < hpThr && !_hpBusy && (now - _lastHpCheck).TotalMilliseconds >= hpChkMs)
        {
            _lastHpCheck = now;
            var keys = Win32Input.ParseKeyList(cfg["hpKeys"]?.GetValue<string>());
            int pressGap = Math.Clamp(cfg["hpPressIntervalMs"]?.GetValue<int>() ?? 150, 30, 10000);
            if (keys.Count > 0)
            {
                AddLog($"HP {_hpPct}% < {hpThr}% → [{cfg["hpKeys"]}]");
                _ = RunSequenceAsync(keys, pressGap, isHp: true);
            }
        }

        // 2. Auto-Mana
        int mpThr = cfg["manaThresholdPercent"]?.GetValue<int>() ?? 55;
        if (mpEn && vitals is { Ok: true, HpCurrent: > 0, ManaTotal: > 0 } && _manaPct < mpThr && !_manaBusy && (now - _lastManaCheck).TotalMilliseconds >= mpChkMs)
        {
            _lastManaCheck = now;
            var keys = Win32Input.ParseKeyList(cfg["manaKeys"]?.GetValue<string>());
            int pressGap = Math.Clamp(cfg["manaPressIntervalMs"]?.GetValue<int>() ?? 150, 30, 10000);
            if (keys.Count > 0)
            {
                AddLog($"MP {_manaPct}% < {mpThr}% → [{cfg["manaKeys"]}]");
                _ = RunSequenceAsync(keys, pressGap, isHp: false);
            }
        }

        // 3. Threat Presser (Tap or Hold)
        if (thEn && _threatCount > 0)
        {
            bool hold = cfg["holdThreatKey"]?.GetValue<bool>() ?? false;
            var keys = Win32Input.ParseKeyList(cfg["pressKey"]?.GetValue<string>());
            if (keys.Count > 0)
            {
                if (hold)
                {
                    int holdSec = Math.Clamp(cfg["threatHoldDurationSeconds"]?.GetValue<int>() ?? 2, 1, 60);
                    _holdUntilUtc = now.AddSeconds(holdSec);
                    if (!_heldThreatKey.HasValue)
                    {
                        var k = keys[_threatKeyIdx++ % keys.Count];
                        _heldThreatKey = k;
                        Win32Input.SendKey(k, keyUp: false);
                    }
                    else
                    {
                        // Keep-alive keydown while holding
                        Win32Input.SendKey(_heldThreatKey.Value, keyUp: false);
                    }
                }
                else
                {
                    int pressMs = Math.Clamp(cfg["pressIntervalMs"]?.GetValue<int>() ?? 333, 50, 10000);
                    if ((now - _lastThreatPress).TotalMilliseconds >= pressMs)
                    {
                        _lastThreatPress = now;
                        var k = keys[_threatKeyIdx++ % keys.Count];
                        _ = Task.Run(() => Win32Input.PressKey(k));
                    }
                }
            }
        }
    }

    private async Task RunSequenceAsync(List<Keys> keys, int gapMs, bool isHp)
    {
        if (isHp) _hpBusy = true; else _manaBusy = true;
        try
        {
            for (int i = 0; i < keys.Count; i++)
            {
                if (!_running) break;
                var k = keys[i];
                await Task.Run(() => Win32Input.PressKey(k));
                if (i + 1 < keys.Count) await Task.Delay(gapMs);
            }
        }
        finally
        {
            if (isHp) _hpBusy = false; else _manaBusy = false;
        }
    }

    public object RunDiagnosticScan()
    {
        lock (_memLock)
        {
            if (_ctx.IsAdmin) _mem.Attach();
            var v = _mem.Attached ? _scanner.ReadPlayerVitals() : new PlayerVitalsResult { Error = _mem.Status };
            var sc = _mem.Attached ? _scanner.Scan(3) : new ThreatScanResult { Error = _mem.Status };
            var sb = new StringBuilder();
            sb.AppendLine($"ExileCompanion Diagnostic ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
            sb.AppendLine($"Admin: {_ctx.IsAdmin} | Memory: {_mem.Status}");
            sb.AppendLine($"Vitals: Ok={v.Ok} HP={v.HpCurrent}/{v.HpTotal} ({v.HpPercent:0.#}%) MP={v.ManaCurrent}/{v.ManaTotal} ({v.ManaPercent:0.#}%) Err={v.Error}");
            sb.AppendLine($"Threats: Ok={sc.Ok} AreaLv={sc.AreaLevel} Entities={sc.EntitiesVisited} Count={sc.ThreatCount} Err={sc.Error}");
            AddLog(v.Ok ? $"Тест ОК: HP {v.HpCurrent}/{v.HpTotal} ({v.HpPercent:0}%), MP {v.ManaPercent:0}%, угроз {sc.ThreatCount}" : $"Тест: {v.Error}");
            try { File.WriteAllText(Path.Combine(_ctx.AppDir, "test_scan.txt"), sb.ToString()); } catch { }
            return new { isAdmin = _ctx.IsAdmin, pid = _mem.ProcessId, vitalsOk = v.Ok, hp = v.HpCurrent, mp = v.ManaCurrent, report = sb.ToString() };
        }
    }

    public void Dispose()
    {
        ReleaseHeldThreatKey();
        _loopTimer?.Dispose();
        lock (_memLock) _mem?.Dispose();
    }
}
