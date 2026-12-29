namespace ExileCompanion.UI;

public sealed record CampaignOverlayModel(
    string ActTitle,
    string ZoneName,
    string LayoutHint,
    string TimerText,
    string ProgressText,
    IReadOnlyList<string> ActiveSteps);

public sealed class CampaignOverlayForm : Form
{
    private readonly Control _uiInvoker;
    private CampaignOverlayModel? _model;
    private bool _dragging;
    private Point _dragCursorStart;
    private Point _dragFormStart;

    public event Action<int, int>? OnPositionChanged;

    public CampaignOverlayForm(Control uiInvoker, Point? initialPos = null)
    {
        _uiInvoker = uiInvoker;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Size = new Size(320, 210);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = initialPos ?? new Point(Math.Max(20, wa.Right - 344), 110);
        Opacity = 0.88;
        BackColor = ColorTranslator.FromHtml("#0E1014");

        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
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

    protected override bool ShowWithoutActivation => true;

    private void RunOnUi(Action act)
    {
        if (_uiInvoker.IsDisposed) return;
        if (_uiInvoker.InvokeRequired) _uiInvoker.BeginInvoke(act);
        else act();
    }

    public void UpdateModel(CampaignOverlayModel model, double opacity, bool show) => RunOnUi(() =>
    {
        _model = model;
        Opacity = Math.Clamp(opacity, 0.45, 1.0);
        int lines = Math.Max(1, Math.Min(6, model.ActiveSteps.Count));
        int hintH = string.IsNullOrWhiteSpace(model.LayoutHint) ? 0 : 34;
        int neededH = Math.Clamp(72 + hintH + lines * 22, 115, 290);
        if (Height != neededH) Height = neededH;

        if (show)
        {
            if (!Visible) Show();
            Invalidate();
        }
        else if (Visible)
        {
            Hide();
        }
    });

    public void HideOverlay() => RunOnUi(() => { if (Visible) Hide(); });

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ColorTranslator.FromHtml("#0E1014"));
        using var borderPen = new Pen(ColorTranslator.FromHtml("#D4A853"), 1);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        using var fTitle = new Font("Consolas", 9.2f, FontStyle.Bold);
        using var fSub = new Font("Consolas", 8f, FontStyle.Regular);
        using var fHint = new Font("Consolas", 8.2f, FontStyle.Italic);
        using var fRow = new Font("Consolas", 8.5f, FontStyle.Regular);
        using var bGold = new SolidBrush(ColorTranslator.FromHtml("#D4A853"));
        using var bCyan = new SolidBrush(ColorTranslator.FromHtml("#38BDF8"));
        using var bText = new SolidBrush(ColorTranslator.FromHtml("#EAE4D7"));
        using var bMuted = new SolidBrush(ColorTranslator.FromHtml("#968C7B"));

        if (_model is null)
        {
            g.DrawString("КАМПАНИЯ · Ожидание PoE 2...", fTitle, bGold, 10, 10);
            return;
        }

        g.DrawString($"{_model.ActTitle}  [{_model.ProgressText}]", fTitle, bGold, 10, 8);
        var tSz = g.MeasureString(_model.TimerText, fSub);
        g.DrawString(_model.TimerText, fSub, bMuted, Width - tSz.Width - 10, 9);

        g.DrawString($"Зона: {_model.ZoneName}", fSub, bText, 10, 28);

        int y = 48;
        if (!string.IsNullOrWhiteSpace(_model.LayoutHint))
        {
            var rect = new RectangleF(10, y, Width - 20, 32);
            g.DrawString($"→ {_model.LayoutHint}", fHint, bCyan, rect);
            y += 36;
        }

        foreach (var step in _model.ActiveSteps.Take(6))
        {
            string s = step.Length > 38 ? step[..37] + "…" : step;
            g.DrawString("• " + s, fRow, bText, 10, y);
            y += 21;
        }
    }
}
