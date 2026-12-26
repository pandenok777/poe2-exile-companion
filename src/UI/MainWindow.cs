using System.Diagnostics;
using System.Text.Json;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ExileCompanion.UI;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _ni = new();
    private readonly Dictionary<ModuleHealthState, Icon> _icons = new();
    private readonly MainWindow _main;

    public TrayManager(MainWindow main, string iconsDir, ModuleRegistry registry, Action onExit)
    {
        _main = main;
        LoadIcon(ModuleHealthState.Idle, Path.Combine(iconsDir, "tray_idle.ico"));
        LoadIcon(ModuleHealthState.Active, Path.Combine(iconsDir, "tray_active.ico"));
        LoadIcon(ModuleHealthState.Warning, Path.Combine(iconsDir, "tray_threat.ico"));
        LoadIcon(ModuleHealthState.Error, Path.Combine(iconsDir, "tray_paused.ico"));

        _ni.Icon = _icons.GetValueOrDefault(ModuleHealthState.Idle) ?? SystemIcons.Application;
        _ni.Text = "PoE 2 Exile Companion";
        _ni.Visible = true;
        _ni.DoubleClick += (_, _) => _main.RestoreFromTray();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть Exile Companion", null, (_, _) => _main.RestoreFromTray());
        menu.Items.Add(new ToolStripSeparator());
        foreach (var mod in registry.Modules)
        {
            foreach (var act in mod.GetTrayActions())
                menu.Items.Add(act.Label, null, (_, _) => act.Execute());
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => onExit());
        _ni.ContextMenuStrip = menu;
    }

    private void LoadIcon(ModuleHealthState st, string path)
    {
        if (File.Exists(path)) _icons[st] = new Icon(path);
    }

    public void SetState(ModuleHealthState st)
    {
        if (_icons.TryGetValue(st, out var ic)) _ni.Icon = ic;
    }

    public void Dispose()
    {
        _ni.Visible = false;
        _ni.Dispose();
        foreach (var ic in _icons.Values) ic.Dispose();
    }
}

public sealed class MainWindow : Form, IUiPushChannel
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly IpcRouter _ipc;
    private readonly string _wwwroot;
    private readonly string _soundsDir;
    private bool _webReady;
    public bool AllowRealClose { get; set; }

    public event Action<int, int>? OnWindowResized;

    public MainWindow(IpcRouter ipc, string appDir, int initialWidth = 1360, int initialHeight = 820)
    {
        _ipc = ipc;
        _wwwroot = Path.Combine(appDir, "wwwroot");
        _soundsDir = Path.Combine(appDir, "sounds");

        Text = "PoE 2 Exile Companion";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(Math.Max(1100, initialWidth), Math.Max(680, initialHeight));
        MinimumSize = new Size(1060, 640);
        Padding = new Padding(5); // 5px resize grip frame around WebView2
        BackColor = ColorTranslator.FromHtml("#1B1F27");

        ResizeEnd += (_, _) =>
        {
            if (WindowState == FormWindowState.Normal)
                OnWindowResized?.Invoke(Width, Height);
        };

        var icoPath = Path.Combine(appDir, "assets", "icons", "app.ico");
        if (File.Exists(icoPath)) Icon = new Icon(icoPath);

        Controls.Add(_web);
        FormClosing += (_, e) =>
        {
            if (!AllowRealClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        _ = InitWebViewAsync();
    }

    private async Task InitWebViewAsync()
    {
        await _web.EnsureCoreWebView2Async();
        try { await _web.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); } catch { }
        _web.CoreWebView2.SetVirtualHostNameToFolderMapping("app.local", _wwwroot, CoreWebView2HostResourceAccessKind.Allow);
        if (Directory.Exists(_soundsDir))
            _web.CoreWebView2.SetVirtualHostNameToFolderMapping("sounds.local", _soundsDir, CoreWebView2HostResourceAccessKind.Allow);

        _web.CoreWebView2.WebMessageReceived += async (_, e) =>
        {
            var resp = await _ipc.DispatchAsync(e.WebMessageAsJson);
            _web.CoreWebView2.PostWebMessageAsJson(resp);
        };
        _web.CoreWebView2.NavigationCompleted += (_, _) => _webReady = true;
        _web.CoreWebView2.Navigate($"https://app.local/index.html?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    }

    public void Push(string eventName, object? data)
    {
        if (!_webReady || IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Push(eventName, data)); return; }
        var msg = JsonSerializer.Serialize(new { @event = eventName, data }, ConfigStore.JsonOpts);
        _web.CoreWebView2.PostWebMessageAsJson(msg);
    }

    public void ReloadUi()
    {
        if (InvokeRequired) { BeginInvoke(ReloadUi); return; }
        if (_webReady) _web.CoreWebView2.Reload();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private readonly System.Windows.Forms.Timer _dragTimer = new() { Interval = 15 };
    private Point _dragOrigin;
    private Point _dragCursorStart;

    public void StartWindowDrag()
    {
        if (InvokeRequired) { BeginInvoke(StartWindowDrag); return; }
        _dragOrigin = Location;
        _dragCursorStart = Cursor.Position;
        _dragTimer.Tick -= OnDragTick;
        _dragTimer.Tick += OnDragTick;
        _dragTimer.Start();
    }
    private void OnDragTick(object? sender, EventArgs e)
    {
        if ((GetAsyncKeyState(0x01) & 0x8000) == 0) { _dragTimer.Stop(); return; }
        var cur = Cursor.Position;
        Location = new Point(_dragOrigin.X + (cur.X - _dragCursorStart.X), _dragOrigin.Y + (cur.Y - _dragCursorStart.Y));
    }
    public void MoveWindowDrag(int dx, int dy) { }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x0084;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        base.WndProc(ref m);
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32()));
            const int g = 10;
            bool left = pt.X <= g, right = pt.X >= ClientSize.Width - g;
            bool top = pt.Y <= g, bottom = pt.Y >= ClientSize.Height - g;
            if (left && top) m.Result = (IntPtr)HTTOPLEFT;
            else if (right && top) m.Result = (IntPtr)HTTOPRIGHT;
            else if (left && bottom) m.Result = (IntPtr)HTBOTTOMLEFT;
            else if (right && bottom) m.Result = (IntPtr)HTBOTTOMRIGHT;
            else if (left) m.Result = (IntPtr)HTLEFT;
            else if (right) m.Result = (IntPtr)HTRIGHT;
            else if (top) m.Result = (IntPtr)HTTOP;
            else if (bottom) m.Result = (IntPtr)HTBOTTOM;
        }
    }

    public void RestoreFromTray()
    {
        if (InvokeRequired) { BeginInvoke(RestoreFromTray); return; }
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }
}
