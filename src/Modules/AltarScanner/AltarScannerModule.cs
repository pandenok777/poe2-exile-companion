using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using ExileCompanion.Modules.PriceChecker;

namespace ExileCompanion.Modules.AltarScanner;

public sealed record AltarScanEntry(
    string CheckedAt,
    string Name,
    string BaseType,
    string PriceText,
    string CurrencyKey,
    double PriceDiv,
    string Tag);

public sealed class AltarScannerModule : ICompanionModule
{
    public string Id => "altarscanner";
    public string DisplayName => "Сканер Алтаря";
    public string IconId => "sparkles";
    public int NavOrder => 45;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;
    private readonly List<AltarScanEntry> _history = new();

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("altar.getConfig", (_, _) => Task.FromResult<object?>(new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            history = _history.Take(30).ToList(),
            cacheCount = _ctx.Economy.Current.Items.Count
        }));

        ipc.Register("altar.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("altar.clearHistory", (_, _) =>
        {
            _history.Clear();
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("altar.searchLocal", (payload, _) =>
        {
            var q = payload?.TryGetProperty("query", out var qe) == true ? (qe.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(q))
                return Task.FromResult<object?>(new { items = Array.Empty<object>() });

            var matches = _ctx.Economy.Current.Items
                .Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || i.BaseType.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.PriceDivine)
                .Take(15)
                .Select(i => new
                {
                    name = i.Name,
                    baseType = i.BaseType,
                    category = i.Category,
                    priceDiv = Math.Round(i.PriceDivine, 3),
                    priceChaos = Math.Round(i.PriceChaos, 1),
                    tag = i.PriceDivine >= 1.0 ? "Топ" : (i.PriceChaos >= 5.0 ? "Продать" : "Пропустить")
                })
                .ToList();

            return Task.FromResult<object?>(new { items = matches });
        });

        ipc.Register("altar.checkClipboard", (_, _) =>
        {
            string? clip = null;
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (string.IsNullOrWhiteSpace(clip))
                return Task.FromResult<object?>(new { ok = false, message = "В буфере нет предмета (наведите в Алтаре и нажмите Ctrl+C)" });

            var entry = EvaluateItemText(clip);
            _history.Insert(0, entry);
            if (_history.Count > 30) _history.RemoveRange(30, _history.Count - 30);
            return Task.FromResult<object?>(new { ok = true, entry });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys)
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        var key = cfg["hotkey"]?.GetValue<string>() ?? "A";
        uint mods = (uint)(cfg["modifiers"]?.GetValue<int>() ?? 1 /* Alt */);
        hotkeys.Register(Id, "Сканер Алтаря", mods, HotkeyManager.ParseVirtualKey(key), () =>
        {
            string? clip = null;
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (string.IsNullOrWhiteSpace(clip)) return;
            var entry = EvaluateItemText(clip);
            _history.Insert(0, entry);
            if (_history.Count > 30) _history.RemoveRange(30, _history.Count - 30);
            _ctx.UiPush.Push("app.toast", new { type = entry.Tag == "Топ" ? "ok" : "info", message = $"Алтарь: {entry.Name} — {entry.PriceText} {entry.CurrencyKey} ({entry.Tag})" });
        });
    }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Active, "Кэш готов");

    public void Dispose() { }

    private AltarScanEntry EvaluateItemText(string raw)
    {
        var parsed = ItemTextParser.Parse(raw, _ctx.Economy, 0.88);
        var lookup = parsed.Rarity == "Unique" ? parsed.Name : parsed.BaseType;
        var cached = _ctx.Economy.FindExactItem(lookup, parsed.Rarity == "Unique");

        if (cached is null)
        {
            return new AltarScanEntry(
                DateTime.Now.ToString("HH:mm:ss"),
                parsed.Name.Length > 0 ? parsed.Name : parsed.BaseType,
                parsed.CanonicalBaseEn,
                "—", "", 0, "Нет в кэше");
        }

        double div = cached.PriceDivine;
        string priceText, curKey;
        if (div >= 0.95) { priceText = $"{div:0.##}"; curKey = "div"; }
        else
        {
            double c = div * Math.Max(1, _ctx.Economy.Current.DivineToChaos);
            if (c >= 1.0) { priceText = $"{c:0.#}"; curKey = "c"; }
            else { priceText = $"{Math.Max(1, Math.Round(div * Math.Max(1, _ctx.Economy.Current.DivineToExalted))):0}"; curKey = "ex"; }
        }

        string tag = div >= 1.0 ? "Топ" : (cached.PriceChaos >= 5.0 ? "Продать" : "Пропустить");
        return new AltarScanEntry(
            DateTime.Now.ToString("HH:mm:ss"),
            parsed.Name.Length > 0 ? parsed.Name : cached.Name,
            cached.BaseType,
            priceText, curKey, Math.Round(div, 3), tag);
    }
}
