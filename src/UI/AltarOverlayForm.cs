namespace ExileCompanion.UI;

public sealed record AltarOverlayItem(string Name, string PriceText, string CurrencyKey, double PriceDiv, string Tag);

public sealed class AltarOverlayForm : Form
{
    private readonly Control _uiInvoker;
    private readonly List<AltarOverlayItem> _items = new();
    private string _status = "Ожидание Алтаря...";
    private bool _dragging;
    private Point _dragCursorStart;
    private Point _dragFormStart;

    public event Action<int, int>? OnPositionChanged;

    public AltarOverlayForm(Control uiInvoker)
    {
        _uiInvoker = uiInvoker;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Size = new Size(300, 260);
        Location = new Point(24, 180);
        Opacity = 0.90;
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

    public void UpdateItems(IReadOnlyList<AltarOverlayItem> items, string status, bool show) => RunOnUi(() =>
    {
        _items.Clear();
        _items.AddRange(items.Take(12));
        _status = status;
        int neededH = Math.Clamp(62 + Math.Max(1, _items.Count) * 24, 92, 370);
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

        using var fTitle = new Font("Consolas", 9.5f, FontStyle.Bold);
        using var fSub = new Font("Consolas", 8f, FontStyle.Regular);
        using var fRow = new Font("Consolas", 8.8f, FontStyle.Regular);
        using var fPrice = new Font("Consolas", 8.8f, FontStyle.Bold);
        using var bGold = new SolidBrush(ColorTranslator.FromHtml("#D4A853"));
        using var bText = new SolidBrush(ColorTranslator.FromHtml("#EAE4D7"));
        using var bMuted = new SolidBrush(ColorTranslator.FromHtml("#968C7B"));
        using var bOk = new SolidBrush(ColorTranslator.FromHtml("#3FA676"));

        g.DrawString("АЛТАРЬ · ТОП НАГРАД", fTitle, bGold, 10, 8);
        g.DrawString(_status, fSub, bMuted, 10, 26);

        if (_items.Count == 0)
        {
            g.DrawString("Список наград пока пуст", fRow, bMuted, 10, 50);
            return;
        }

        int y = 48;
        foreach (var it in _items)
        {
            string nm = it.Name.Length > 23 ? it.Name[..22] + "…" : it.Name;
            string pr = $"{it.PriceText} {it.CurrencyKey}";
            var priceBrush = it.Tag == "Топ" ? bGold : (it.Tag == "Продать" ? bOk : bMuted);
            g.DrawString(nm, fRow, it.Tag == "Мелочь" ? bMuted : bText, 10, y);
            var sz = g.MeasureString(pr, fPrice);
            g.DrawString(pr, fPrice, priceBrush, Width - sz.Width - 10, y);
            y += 22;
        }
    }
}
