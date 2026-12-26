using System.Text.Json;
using ExileCompanion.Core;
using ExileCompanion.Modules.PriceChecker;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ExileCompanion.UI;

public sealed class PriceOverlayWindow : Form
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    private readonly Control _uiInvoker;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly IpcRouter _ipc;
    private readonly string _wwwroot;
    private readonly System.Windows.Forms.Timer _dragTimer = new() { Interval = 15 };
    private string _popupSkin;
    private bool _initStarted;
    private bool _ready;
    private bool _pinned;
    private Point _dragOrigin;
    private Point _dragCursorStart;
    private Point? _savedPosition;
    private DateTime _ignoreDeactivateUntil = DateTime.MinValue;
    private PriceCheckResult? _pending;

    public event Action<int, int>? OnPositionSaved;
    public event Action? OnHidden;

    public PriceOverlayWindow(Control uiInvoker, IpcRouter ipc, string wwwroot, string initialSkin, Point? savedPosition = null)
    {
        _uiInvoker = uiInvoker;
        _ipc = ipc;
        _wwwroot = wwwroot;
        _popupSkin = initialSkin;
        _savedPosition = savedPosition;

        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(406, 560);
        BackColor = ColorTranslator.FromHtml("#0B0C0E");
        Controls.Add(_web);

        Deactivate += (_, _) =>
        {
            if (!_pinned && DateTime.UtcNow >= _ignoreDeactivateUntil)
                HideOverlay();
        };
    }

    private void RunOnUi(Action act)
    {
        if (_uiInvoker.IsDisposed) return;
        if (_uiInvoker.InvokeRequired) _uiInvoker.BeginInvoke(act);
        else act();
    }

    private async Task EnsureInitAsync()
    {
        if (_initStarted) return;
        _initStarted = true;
        await _web.EnsureCoreWebView2Async();
        try { await _web.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); } catch { }
        _web.CoreWebView2.SetVirtualHostNameToFolderMapping("app.local", _wwwroot, CoreWebView2HostResourceAccessKind.Allow);
        _web.CoreWebView2.WebMessageReceived += async (_, e) =>
        {
            var resp = await _ipc.DispatchAsync(e.WebMessageAsJson);
            _web.CoreWebView2.PostWebMessageAsJson(resp);
        };
        _web.CoreWebView2.NavigationCompleted += (_, _) =>
        {
            _ready = true;
            if (_pending is not null) PushResult(_pending);
        };
        _web.CoreWebView2.Navigate($"https://app.local/pricecheck.html?skin={Uri.EscapeDataString(_popupSkin)}&v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    }

    public void SetSkin(string skinId) => RunOnUi(() =>
    {
        _popupSkin = skinId;
        if (_ready) _web.CoreWebView2.Navigate($"https://app.local/pricecheck.html?skin={Uri.EscapeDataString(_popupSkin)}&v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    });

    public void ReloadSkin() => SetSkin(_popupSkin);
    public void SetPinned(bool pinned) => _pinned = pinned;

    public void ResetSavedPosition() => RunOnUi(() =>
    {
        _savedPosition = null;
        OnPositionSaved?.Invoke(-1, -1);
    });

    public void StartDrag() => RunOnUi(() =>
    {
        _pinned = true;
        _ignoreDeactivateUntil = DateTime.UtcNow.AddSeconds(10);
        _dragOrigin = Location;
        _dragCursorStart = Cursor.Position;
        _dragTimer.Tick -= OnDragTick;
        _dragTimer.Tick += OnDragTick;
        _dragTimer.Start();
    });

    private void OnDragTick(object? sender, EventArgs e)
    {
        if ((GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) == 0)
        {
            _dragTimer.Stop();
            _savedPosition = Location;
            OnPositionSaved?.Invoke(Location.X, Location.Y);
            return;
        }
        var cur = Cursor.Position;
        Location = new Point(_dragOrigin.X + (cur.X - _dragCursorStart.X), _dragOrigin.Y + (cur.Y - _dragCursorStart.Y));
    }

    public void MoveDrag(int dx, int dy) { }

    public void ShowResult(Point cursor, PriceCheckResult res) => RunOnUi(() =>
    {
        _pending = res;
        _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(900);

        // NEVER jump or reset window position if already open OR if user previously dragged it!
        if (!Visible)
        {
            var anchor = _savedPosition ?? new Point(cursor.X + 18, cursor.Y + 18);
            var area = Screen.FromPoint(anchor).WorkingArea;
            int x = Math.Clamp(anchor.X, area.Left + 12, Math.Max(area.Left + 12, area.Right - Width - 12));
            int y = Math.Clamp(anchor.Y, area.Top + 12, Math.Max(area.Top + 12, area.Bottom - Height - 12));
            Location = new Point(x, y);
            TopMost = true;
            Show();
            BringToFront();
            Activate();
        }
        _ = EnsureInitAsync();
        if (_ready) PushResult(res);
    });

    public void HideOverlay() => RunOnUi(() =>
    {
        _pinned = false;
        if (Visible) Hide();
        OnHidden?.Invoke();
    });

    private void PushResult(PriceCheckResult res)
    {
        var msg = JsonSerializer.Serialize(new { @event = "pricecheck.result", data = res }, ConfigStore.JsonOpts);
        _web.CoreWebView2.PostWebMessageAsJson(msg);
    }
}
