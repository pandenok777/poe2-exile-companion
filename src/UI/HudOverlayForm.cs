using System.Runtime.InteropServices;
using System.Text.Json;

namespace ExileCompanion.UI;

public sealed class HudOverlayForm : Form
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private readonly Control _uiInvoker;
    private Color _bg = ColorTranslator.FromHtml("#0E1014");
    private Color _border = ColorTranslator.FromHtml("#634F2E");
    private Color _text = ColorTranslator.FromHtml("#EAE4D7");
    private Color _muted = ColorTranslator.FromHtml("#968C7B");
    private Color _ok = ColorTranslator.FromHtml("#3FA676");
    private Color _warn = ColorTranslator.FromHtml("#D88A38");
    private Color _danger = ColorTranslator.FromHtml("#C94242");

    private bool _running;
    private bool _movable;
    private bool _dragging;
    private Point _dragCursorStart;
    private Point _dragFormStart;
    private int _hp = 100, _mp = 100, _threats;
    private bool _attached;
    private bool _pausedByOverlay;
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 5000 };

    public bool IsMovable => _movable;
    public event Action<int, int>? OnPositionChanged;

    public HudOverlayForm(Control uiInvoker)
    {
        _uiInvoker = uiInvoker;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Size = new Size(276, 58);
        Location = new Point(18, 150);
        Opacity = 0.92;
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); if (!_running && !_movable) Hide(); };

        // Direct WinForms drag — 100% reliable without HTCAPTION/NOACTIVATE quirks
        MouseDown += (_, e) =>
        {
            if (!_movable || e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragCursorStart = Cursor.Position;
            _dragFormStart = Location;
            Capture = true;
        };
        MouseMove += (_, _) =>
        {
            if (!_dragging) return;
            var cur = Cursor.Position;
            Location = new Point(_dragFormStart.X + (cur.X - _dragCursorStart.X), _dragFormStart.Y + (cur.Y - _dragCursorStart.Y));
        };
        MouseUp += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            Capture = false;
            OnPositionChanged?.Invoke(Location.X, Location.Y);
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080 /* WS_EX_TOOLWINDOW */ | 0x00000008 /* WS_EX_TOPMOST */;
            if (!_movable) cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => !_movable;

    private void RunOnUi(Action act)
    {
        if (_uiInvoker.IsDisposed) return;
        if (_uiInvoker.InvokeRequired) _uiInvoker.BeginInvoke(act);
        else act();
    }

    public void SetMovable(bool movable) => RunOnUi(() =>
    {
        _movable = movable;
        if (!Visible && _movable) Show();
        // RecreateHandle guarantees Windows DWM drops WS_EX_TRANSPARENT + WS_EX_NOACTIVATE cleanly even when Opacity < 1!
        if (IsHandleCreated)
        {
            var savedLoc = Location;
            RecreateHandle();
            Location = savedLoc;
        }
        Cursor = _movable ? Cursors.SizeAll : Cursors.Default;
        if (_movable)
        {
            _hideTimer.Stop();
            TopMost = true;
            BringToFront();
            Activate();
        }
        else if (!_running)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
        Invalidate();
    });

    public void ApplyThemeFromJson(string themeJsonPath) => RunOnUi(() =>
    {
        try
        {
            if (!File.Exists(themeJsonPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(themeJsonPath));
            if (!doc.RootElement.TryGetProperty("hud", out var hud)) return;
            _bg = ColorTranslator.FromHtml(hud.GetProperty("bgHex").GetString() ?? "#0E1014");
            _border = ColorTranslator.FromHtml(hud.GetProperty("borderHex").GetString() ?? "#634F2E");
            _text = ColorTranslator.FromHtml(hud.GetProperty("textHex").GetString() ?? "#EAE4D7");
            _muted = ColorTranslator.FromHtml(hud.GetProperty("mutedHex").GetString() ?? "#968C7B");
            _ok = ColorTranslator.FromHtml(hud.GetProperty("okHex").GetString() ?? "#3FA676");
            _warn = ColorTranslator.FromHtml(hud.GetProperty("warnHex").GetString() ?? "#D88A38");
            _danger = ColorTranslator.FromHtml(hud.GetProperty("dangerHex").GetString() ?? "#C94242");
            if (Visible) Invalidate();
        }
        catch { }
    });

    public void ApplyPosition(int x, int y, double opacity) => RunOnUi(() =>
    {
        if (!_dragging) Location = new Point(x, y);
        Opacity = Math.Clamp(opacity, 0.35, 1.0);
    });

    /// <summary>
    /// Auto-positions HUD directly above PoE 2's flasks bar & beside the Life Orb for ANY resolution (1080p, 1440p, 3440x1440, 4K).
    /// </summary>
    public void ApplyAutoPositionAboveFlasks(IntPtr poe2Hwnd, double opacity) => RunOnUi(() =>
    {
        if (_dragging) return;
        var scr = poe2Hwnd != IntPtr.Zero ? Screen.FromHandle(poe2Hwnd) : Screen.PrimaryScreen;
        var b = (scr ?? Screen.PrimaryScreen)!.Bounds;
        int h = b.Height;
        int x = b.Left + (int)Math.Round(h * 0.214);
        int y = b.Bottom - (int)Math.Round(h * 0.143) - Height;
        Location = new Point(x, y);
        Opacity = Math.Clamp(opacity, 0.35, 1.0);
    });

    public void UpdateState(bool running, int hp, int mp, int threats, bool attached, bool gameActive = true, bool pausedByOverlay = false) => RunOnUi(() =>
    {
        _running = running; _hp = hp; _mp = mp; _threats = threats; _attached = attached; _pausedByOverlay = pausedByOverlay;

        if (_movable)
        {
            _hideTimer.Stop();
            if (!Visible) Show();
            Invalidate();
            return;
        }

        if (!gameActive)
        {
            _hideTimer.Stop();
            if (Visible) Hide();
            return;
        }

        if (_running)
        {
            _hideTimer.Stop();
            if (!Visible) Show();
        }
        else
        {
            if (!Visible) Show();
            _hideTimer.Stop();
            _hideTimer.Start();
        }
        Invalidate();
    });

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_bg);
        using var borderPen = new Pen(_movable ? ColorTranslator.FromHtml("#D4A853") : _border, _movable ? 2 : 1);
        if (_movable) borderPen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        var stripeColor = _movable ? ColorTranslator.FromHtml("#D4A853") : !_running ? _danger : _pausedByOverlay ? _warn : _threats > 0 ? _warn : _ok;
        using var stripeBrush = new SolidBrush(stripeColor);
        g.FillRectangle(stripeBrush, 0, 0, 4, Height);

        using var fTitle = new Font("Consolas", 9.5f, FontStyle.Bold);
        using var fSub = new Font("Consolas", 8.5f, FontStyle.Regular);
        using var bText = new SolidBrush(_text);
        using var bMuted = new SolidBrush(_muted);

        string title = _movable ? "ТАЩИТЕ МЫШКОЙ (ЛКМ)" : !_running ? "ВЫКЛ [Ctrl+Q]" : _pausedByOverlay ? "ПАУЗА (прайс-чекер)" : _threats > 0 ? $"УГРОЗА: {_threats} моб." : $"HP {_hp}%  ·  MP {_mp}%";
        string sub = _movable ? "Потом нажмите «Закрепить HUD»" : !_running ? "Помощник на паузе" : _pausedByOverlay ? "Закройте попап для продолжения" : _attached ? "PoE 2 подключено · Активен" : "Ожидание PoE 2...";
        g.DrawString(title, fTitle, bText, 12, 10);
        g.DrawString(sub, fSub, bMuted, 12, 31);
    }
}
