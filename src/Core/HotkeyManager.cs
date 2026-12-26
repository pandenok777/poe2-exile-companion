using System.Runtime.InteropServices;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Core;

public sealed record HotkeyStatus(string Owner, string Name, string Display, bool Registered);

public sealed class HotkeyManager : NativeWindow, IHotkeyRegistry, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly record struct Entry(int Id, string Owner, string Name, string Display, Action Callback);
    private readonly Dictionary<int, Entry> _entries = new();
    private readonly List<HotkeyStatus> _statuses = new();
    private int _nextId = 100;

    public IReadOnlyList<HotkeyStatus> Statuses => _statuses;
    public List<string> Conflicts => _statuses.Where(s => !s.Registered).Select(s => $"{s.Name} ({s.Display})").ToList();

    public HotkeyManager()
    {
        CreateHandle(new CreateParams
        {
            Caption = "ExileCompanionHotkeySink",
            Parent = HWND_MESSAGE
        });
    }

    public bool Register(string ownerModuleId, string name, uint modifiers, uint virtualKey, Action callback)
    {
        string disp = FormatHotkey(modifiers, virtualKey);
        int id = _nextId++;
        bool ok = RegisterHotKey(Handle, id, modifiers | 0x4000 /* MOD_NOREPEAT */, virtualKey);
        if (ok)
        {
            _entries[id] = new Entry(id, ownerModuleId, name, disp, callback);
        }
        _statuses.RemoveAll(s => s.Owner == ownerModuleId && s.Name == name);
        _statuses.Add(new HotkeyStatus(ownerModuleId, name, disp, ok));
        return ok;
    }

    public void UnregisterOwner(string ownerModuleId)
    {
        var toRemove = _entries.Values.Where(e => e.Owner == ownerModuleId).Select(e => e.Id).ToList();
        foreach (var id in toRemove)
        {
            UnregisterHotKey(Handle, id);
            _entries.Remove(id);
        }
        _statuses.RemoveAll(s => s.Owner == ownerModuleId);
    }

    public static string FormatHotkey(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & 2) != 0) parts.Add("Ctrl");
        if ((mods & 1) != 0) parts.Add("Alt");
        if ((mods & 4) != 0) parts.Add("Shift");
        var k = (Keys)vk;
        var kName = k.ToString();
        if (kName.Length == 2 && kName[0] == 'D' && char.IsDigit(kName[1])) kName = kName[1].ToString();
        parts.Add(kName);
        return string.Join("+", parts);
    }

    public static uint ParseVirtualKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return (uint)Keys.Q;
        var t = key.Trim();
        if (t.Length == 1 && char.IsDigit(t[0])) return (uint)(Keys.D0 + (t[0] - '0'));
        if (Enum.TryParse<Keys>(t, true, out var k) && k != Keys.None) return (uint)k;
        return (uint)char.ToUpperInvariant(t[0]);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _entries.TryGetValue(m.WParam.ToInt32(), out var entry))
        {
            try { entry.Callback(); } catch { }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var id in _entries.Keys.ToList())
            UnregisterHotKey(Handle, id);
        _entries.Clear();
        _statuses.Clear();
        DestroyHandle();
    }
}
