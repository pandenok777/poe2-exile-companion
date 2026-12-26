using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using ExileCompanion.Economy;
using ExileCompanion.Modules.PriceChecker;
using ExileCompanion.Modules.Threat;
using ExileCompanion.UI;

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

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private ModuleContext _ctx = null!;
    private AltarOverlayForm? _overlay;
    private System.Threading.Timer? _scanTimer;
    private readonly List<AltarScanEntry> _history = new();
    private List<AltarOverlayItem> _lastMatches = new();
    private byte[]? _lastHash;
    private int _scanBusy;

    public void AttachOverlay(AltarOverlayForm overlay)
    {
        _overlay = overlay;
        _overlay.OnPositionChanged += (x, y) =>
        {
            if (_ctx is null) return;
            var cfg = _ctx.Config.GetModuleSection(Id);
            cfg["overlayX"] = x;
            cfg["overlayY"] = y;
            _ctx.Config.Save();
        };
    }

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _scanTimer = new System.Threading.Timer(_ => _ = AutoScanTickAsync(), null, 3000, 1000);
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("altar.getConfig", (_, _) => Task.FromResult<object?>(new
        {
            config = _ctx.Config.GetModuleSection(Id).DeepClone(),
            history = _history.Take(30).ToList(),
            lastMatches = _lastMatches,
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

        ipc.Register("altar.scanNow", async (_, _) =>
        {
            var items = await ScanAltarScreenAsync(force: true);
            return new { ok = true, count = items.Count, items };
        });

        ipc.Register("altar.toggleOverlayPreview", (_, _) =>
        {
            _overlay?.UpdateItems(new[]
            {
                new AltarOverlayItem("Astramentis", "42", "div", 42, "Топ"),
                new AltarOverlayItem("Divine Orb", "1", "div", 1, "Топ"),
                new AltarOverlayItem("Chaos Orb", "1", "c", 0.04, "Продать")
            }, "Предпросмотр (тащите ЛКМ)", show: true);
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("altar.hideOverlay", (_, _) =>
        {
            _overlay?.HideOverlay();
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
        hotkeys.Register(Id, "Сканер Алтаря", mods, HotkeyManager.ParseVirtualKey(key), () => _ = ScanAltarScreenAsync(force: true));
    }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus()
    {
        var auto = _ctx?.Config.GetModuleSection(Id)["autoScanEnabled"]?.GetValue<bool>() ?? false;
        return new ModuleStatusSnapshot(auto ? ModuleHealthState.Active : ModuleHealthState.Idle, auto ? "Авто-OCR" : "Ручной");
    }

    public void Dispose() => _scanTimer?.Dispose();

    private DateTime _lastTick = DateTime.MinValue;

    private async Task AutoScanTickAsync()
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        bool auto = cfg["autoScanEnabled"]?.GetValue<bool>() ?? false;
        if (!auto) return;

        bool poeFg = Win32Input.IsPoe2Foreground(new[] { "PathOfExileSteam", "PathOfExile" }, out _);
        if (!poeFg)
        {
            _overlay?.HideOverlay();
            return;
        }

        int intervalSec = Math.Clamp(cfg["scanIntervalSec"]?.GetValue<int>() ?? 2, 1, 15);
        if ((DateTime.UtcNow - _lastTick).TotalSeconds < intervalSec) return;
        _lastTick = DateTime.UtcNow;

        await ScanAltarScreenAsync(force: false);
    }

    private async Task<List<AltarOverlayItem>> ScanAltarScreenAsync(bool force)
    {
        if (Interlocked.Exchange(ref _scanBusy, 1) == 1) return _lastMatches;
        try
        {
            var poeHwnd = FindPoe2Window();
            if (poeHwnd == IntPtr.Zero || !GetWindowRect(poeHwnd, out var rect))
                return _lastMatches;

            int winW = rect.Right - rect.Left;
            int winH = rect.Bottom - rect.Top;
            if (winW < 640 || winH < 480) return _lastMatches;

            // Default Altar / Ritual window region (left-center of PoE 2 screen)
            int x = rect.Left + (int)(winW * 0.06);
            int y = rect.Top + (int)(winH * 0.12);
            int w = (int)(winW * 0.46);
            int h = (int)(winH * 0.72);

            using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(x, y, 0, 0, new Size(w, h));

            var hash = ComputeFrameHash(bmp);
            bool changed = _lastHash is null || HashDiff(hash, _lastHash) >= 12;
            if (!force && !changed) return _lastMatches;
            _lastHash = hash;

            var tmpPng = Path.Combine(Path.GetTempPath(), "ec_altar_scan.png");
            bmp.Save(tmpPng, ImageFormat.Png);

            var ocrText = await RunWindowsOcrAsync(tmpPng);
            try { File.Delete(tmpPng); } catch { }

            if (string.IsNullOrWhiteSpace(ocrText))
            {
                if (!force) _overlay?.HideOverlay();
                return _lastMatches;
            }

            var cfg = _ctx.Config.GetModuleSection(Id);
            double minChaos = cfg["minChaosFilter"]?.GetValue<double>() ?? 1.0;

            var found = MatchItemsFromText(ocrText, minChaos);
            _lastMatches = found;

            if (found.Count > 0 || force)
            {
                var status = changed ? $"Обновлено {DateTime.Now:HH:mm:ss} (реролл/скан)" : $"Скан {DateTime.Now:HH:mm:ss}";
                _overlay?.UpdateItems(found, status, show: found.Count > 0 || force);
            }
            else
            {
                _overlay?.HideOverlay();
            }

            return found;
        }
        catch
        {
            return _lastMatches;
        }
        finally
        {
            Interlocked.Exchange(ref _scanBusy, 0);
        }
    }

    private List<AltarOverlayItem> MatchItemsFromText(string ocrText, double minChaos)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<AltarOverlayItem>();
        var lower = ocrText.ToLowerInvariant();

        foreach (var it in _ctx.Economy.Current.Items.OrderByDescending(i => i.PriceDivine))
        {
            if (it.PriceChaos < minChaos) continue;
            if (it.Name.Length < 4) continue;
            if (!seen.Add(it.Name)) continue;

            bool hit = lower.Contains(it.Name.ToLowerInvariant());
            if (!hit && _ctx.Economy.EnToRuItem.TryGetValue(it.Name, out var ru) && ru.Length >= 4)
                hit = lower.Contains(ru.ToLowerInvariant());

            if (!hit) continue;

            string priceText, curKey;
            if (it.PriceDivine >= 0.95) { priceText = $"{it.PriceDivine:0.##}"; curKey = "div"; }
            else if (it.PriceChaos >= 1.0) { priceText = $"{it.PriceChaos:0.#}"; curKey = "c"; }
            else { priceText = $"{Math.Max(1, Math.Round(it.PriceDivine * Math.Max(1, _ctx.Economy.Current.DivineToExalted))):0}"; curKey = "ex"; }

            string tag = it.PriceDivine >= 1.0 ? "Топ" : (it.PriceChaos >= 5.0 ? "Продать" : "Мелочь");
            results.Add(new AltarOverlayItem(it.Name, priceText, curKey, Math.Round(it.PriceDivine, 3), tag));
            if (results.Count >= 10) break;
        }
        return results.OrderByDescending(r => r.PriceDiv).ToList();
    }

    private static async Task<string> RunWindowsOcrAsync(string pngPath)
    {
        try
        {
            string safe = pngPath.Replace("'", "''");
            string ps = $$"""
                Add-Type -AssemblyName System.Runtime.WindowsRuntime
                [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime] | Out-Null
                [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType=WindowsRuntime] | Out-Null
                [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime] | Out-Null
                $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
                function Await($op, $t) { $asTask.MakeGenericMethod($t).Invoke($null, @($op)).GetAwaiter().GetResult() }
                $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync('{{safe}}')) ([Windows.Storage.StorageFile])
                $stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
                $dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
                $bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
                $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
                if ($eng -eq $null) { return }
                $res = Await ($eng.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                Write-Output $res.Text
                """;
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{ps.Replace("\"", "\\\"")}\"")
            {
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return "";
            var txt = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return txt;
        }
        catch { return ""; }
    }

    private static byte[] ComputeFrameHash(Bitmap src)
    {
        using var small = new Bitmap(src, new Size(16, 16));
        var h = new byte[256];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                var c = small.GetPixel(x, y);
                h[y * 16 + x] = (byte)((c.R + c.G + c.B) / 3);
            }
        return h;
    }

    private static int HashDiff(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (int)(sum / a.Length);
    }

    private static IntPtr FindPoe2Window()
    {
        foreach (var nm in new[] { "PathOfExileSteam", "PathOfExile" })
            foreach (var p in Process.GetProcessesByName(nm))
                if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
        return IntPtr.Zero;
    }

    private AltarScanEntry EvaluateItemText(string raw)
    {
        var parsed = ItemTextParser.Parse(raw, _ctx.Economy, 0.88);
        var lookup = parsed.Rarity == "Unique" ? parsed.Name : parsed.BaseType;
        var cached = _ctx.Economy.FindExactItem(lookup, parsed.Rarity == "Unique");
        if (cached is null)
            return new AltarScanEntry(DateTime.Now.ToString("HH:mm:ss"), parsed.Name.Length > 0 ? parsed.Name : parsed.BaseType, parsed.CanonicalBaseEn, "—", "", 0, "Нет в кэше");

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
        return new AltarScanEntry(DateTime.Now.ToString("HH:mm:ss"), parsed.Name.Length > 0 ? parsed.Name : cached.Name, cached.BaseType, priceText, curKey, Math.Round(div, 3), tag);
    }
}
