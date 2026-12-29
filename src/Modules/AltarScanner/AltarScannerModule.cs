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
    private RitualIconMatcher _iconMatcher = null!;
    private System.Threading.Timer? _scanTimer;
    private readonly List<AltarScanEntry> _history = new();
    private List<AltarOverlayItem> _lastMatches = new();
    private byte[]? _lastHash;
    private int _scanBusy;
    private int _hdrMissStreak;
    private bool _pinnedPreview;
    private string _activeEngineStatus = "Ожидание...";

    private static readonly string[] AltarBlacklistHeaders =
    {
        "тайник", "вкладки тайника", "премиум", "обмен валюты", "торгов", "покупатель",
        "stash", "currency exchange", "merchant", "passive skill", "атлас", "atlas"
    };

    private static readonly string[] AltarUniqueHeaders =
    {
        "поднести дань", "дань хозяину", "подношения ритуала", "алтарь ритуала", "осталось дани",
        "ritual favours", "ritual altar", "defer item", "tribute remaining"
    };

    private static readonly string[] AltarPairKeywords =
    {
        "дары", "дани", "дань", "хозяину", "отложить", "переброс", "подношени",
        "favours", "tribute", "defer", "reroll"
    };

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
        _iconMatcher = new RitualIconMatcher(ctx.Config.DataDir);
        _ = Task.Run(() => _iconMatcher.SyncIconsAsync(ctx.Economy.Current, 160));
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
            activeEngineStatus = _activeEngineStatus,
            iconCount = _iconMatcher.LoadedCount,
            cacheCount = _ctx.Economy.Current.Items.Count
        }));

        ipc.Register("altar.syncIcons", async (_, ct) =>
        {
            int n = await _iconMatcher.SyncIconsAsync(_ctx.Economy.Current, 180, ct);
            return new { ok = true, count = n, message = $"Загружено иконок для матчинга: {n}" };
        });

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

        ipc.Register("altar.dumpRitualOffsets", (payload, _) =>
        {
            if (!_ctx.IsAdmin)
                return Task.FromResult<object?>(new { ok = false, message = "Нужны права Администратора!" });
            try
            {
                var hint = payload?.TryGetProperty("hint", out var he) == true ? (he.GetString() ?? "").Trim() : "";
                if (!string.IsNullOrEmpty(hint) && _ctx.Economy.RuToEnItem.TryGetValue(hint, out var enHint))
                    hint = enHint;
                var offsets = Offsets.Load(_ctx.Config.OffsetsPath);
                using var mem = new GameMemory(offsets);
                var report = mem.DumpRitualOffsetsCandidateReport(hint);
                var outPath = Path.Combine(_ctx.Config.DataDir, "ritual_offsets_dump.txt");
                File.WriteAllText(outPath, report, Encoding.UTF8);
                return Task.FromResult<object?>(new { ok = true, path = outPath, lines = report.Split('\n').Length, message = $"Дамп сохранён ({(string.IsNullOrEmpty(hint) ? "общий" : $"по '{hint}'")}) → data/ritual_offsets_dump.txt" });
            }
            catch (Exception ex)
            {
                return Task.FromResult<object?>(new { ok = false, message = $"Ошибка дампа: {ex.Message}" });
            }
        });

        ipc.Register("altar.toggleOverlayPreview", (_, _) =>
        {
            _pinnedPreview = true;
            _overlay?.UpdateItems(new[]
            {
                new AltarOverlayItem("[ТЕСТ] Divine Orb", "1", "div", 1, "Топ"),
                new AltarOverlayItem("[ТЕСТ] Chaos Orb", "10", "c", 0.4, "Продать"),
                new AltarOverlayItem("[ТЕСТ] Exalted Orb", "5", "ex", 0.02, "Мелочь")
            }, "ТЕСТ (тащите ЛКМ · не закроется само)", show: true);
            return Task.FromResult<object?>(new { ok = true });
        });

        ipc.Register("altar.hideOverlay", (_, _) =>
        {
            _pinnedPreview = false;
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

    public void Dispose()
    {
        _scanTimer?.Dispose();
        _iconMatcher?.Dispose();
    }

    private List<AltarOverlayItem> MatchAltarGridByIcons(RECT rect, int winW, int winH)
    {
        try
        {
            if (_iconMatcher.LoadedCount == 0) return new();
            // Ritual 'Дары' 8x7 item grid region inside PoE 2 window
            int gx = rect.Left + (int)(winW * 0.25);
            int gy = rect.Top + (int)(winH * 0.25);
            int gw = Math.Max(64, (int)(winW * 0.27));
            int gh = Math.Max(64, (int)(winH * 0.56));
            using var gridBmp = new Bitmap(gw, gh, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(gridBmp))
                g.CopyFromScreen(gx, gy, 0, 0, new Size(gw, gh));

            var hits = _iconMatcher.MatchGrid(gridBmp, cols: 8, rows: 7, minScore: 0.72f);
            var eco = _ctx.Economy.Current;
            return hits.Select(h =>
            {
                string pt, ck;
                if (h.PriceDiv >= 0.95) { pt = $"{h.PriceDiv:0.##}"; ck = "div"; }
                else if (h.PriceChaos >= 1.0) { pt = $"{h.PriceChaos:0.#}"; ck = "c"; }
                else { pt = $"{Math.Max(1, Math.Round(h.PriceDiv * Math.Max(1, eco.DivineToExalted))):0}"; ck = "ex"; }
                string tag = h.PriceDiv >= 1.0 ? "Топ" : (h.PriceChaos >= 5.0 ? "Продать" : "Мелочь");
                return new AltarOverlayItem($"{h.Name} ({(int)(h.Score * 100)}%)", pt, ck, Math.Round(h.PriceDiv, 3), tag);
            }).ToList();
        }
        catch { return new(); }
    }

    private DateTime _lastTick = DateTime.MinValue;

    private async Task AutoScanTickAsync()
    {
        var cfg = _ctx.Config.GetModuleSection(Id);
        bool auto = cfg["autoScanEnabled"]?.GetValue<bool>() ?? false;
        if (!auto) return;

        bool poeFg = Win32Input.IsPoe2Foreground(new[] { "PathOfExileSteam", "PathOfExile" }, out _);
        if (!poeFg)
        {
            if (!_pinnedPreview) _overlay?.HideOverlay();
            return;
        }
        _pinnedPreview = false;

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

            var cfg = _ctx.Config.GetModuleSection(Id);
            var scanMode = cfg["scanMode"]?.GetValue<string>() ?? "auto"; // auto | memory | ocr

            // 1. Try memory mode first if enabled ("auto" or "memory")
            if (scanMode is "auto" or "memory")
            {
                var (memOk, memOpen, memItems, memNote) = TryReadAltarFromMemory();
                // PoE 2 keeps '6 690 дани' cached in RAM even after closing 'Дары', so ALWAYS verify window visibility!
                if (memOk && memOpen)
                {
                    bool screenVisible = force;
                    if (!force)
                    {
                        try
                        {
                            // Check top plaque ("Дары" / "дани") AND bottom button ("Поднести дань Хозяину")
                            // so rerolls or opened Inventory shifting the window never cause a false hide.
                            int vx = rect.Left + (int)(winW * 0.14), vy = rect.Top + (int)(winH * 0.04);
                            int vw = (int)(winW * 0.48), vh = (int)(winH * 0.30);
                            using var hdrBmp = new Bitmap(vw, vh, PixelFormat.Format24bppRgb);
                            using (var g = Graphics.FromImage(hdrBmp)) g.CopyFromScreen(vx, vy, 0, 0, new Size(vw, vh));
                            var tmpHdr = Path.Combine(Path.GetTempPath(), "ec_altar_hdr.png");
                            hdrBmp.Save(tmpHdr, ImageFormat.Png);
                            var hdrTxt = await RunWindowsOcrAsync(tmpHdr);
                            try { File.Delete(tmpHdr); } catch { }

                            bool hasHeader = !string.IsNullOrWhiteSpace(hdrTxt) &&
                                (hdrTxt.Contains("Дары", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("дани", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("дань", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("Поднести", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("Хозяину", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("Favours", StringComparison.OrdinalIgnoreCase) ||
                                 hdrTxt.Contains("Tribute", StringComparison.OrdinalIgnoreCase));

                            if (!hasHeader)
                            {
                                // Fallback: check bottom button bar ("Поднести дань Хозяину")
                                int bx = rect.Left + (int)(winW * 0.22), by = rect.Top + (int)(winH * 0.76);
                                int bw = (int)(winW * 0.44), bh = (int)(winH * 0.14);
                                using var botBmp = new Bitmap(bw, bh, PixelFormat.Format24bppRgb);
                                using (var g = Graphics.FromImage(botBmp)) g.CopyFromScreen(bx, by, 0, 0, new Size(bw, bh));
                                var tmpBot = Path.Combine(Path.GetTempPath(), "ec_altar_bot.png");
                                botBmp.Save(tmpBot, ImageFormat.Png);
                                var botTxt = await RunWindowsOcrAsync(tmpBot);
                                try { File.Delete(tmpBot); } catch { }
                                hasHeader = !string.IsNullOrWhiteSpace(botTxt) &&
                                    (botTxt.Contains("Поднести", StringComparison.OrdinalIgnoreCase) ||
                                     botTxt.Contains("дань", StringComparison.OrdinalIgnoreCase) ||
                                     botTxt.Contains("Хозяину", StringComparison.OrdinalIgnoreCase) ||
                                     botTxt.Contains("Defer", StringComparison.OrdinalIgnoreCase) ||
                                     botTxt.Contains("Tribute", StringComparison.OrdinalIgnoreCase));
                            }

                            if (hasHeader)
                            {
                                _hdrMissStreak = 0;
                                screenVisible = true;
                            }
                            else
                            {
                                _hdrMissStreak++;
                                // Keep tooltip visible across 1 transient miss (e.g. reroll animation), hide after 2 misses
                                screenVisible = _hdrMissStreak < 2 && _lastMatches.Count > 0;
                            }
                        }
                        catch { screenVisible = false; }
                    }
                    else
                    {
                        _hdrMissStreak = 0;
                    }
                    _activeEngineStatus = screenVisible
                        ? (memItems.Count > 0 ? $"Память (прямой список: {memItems.Count})" : $"Память + Иконки ({_iconMatcher.LoadedCount})")
                        : "Окно Дары закрыто";
                    if (screenVisible)
                    {
                        var shown = memItems.Count > 0 ? memItems : MatchAltarGridByIcons(rect, winW, winH);
                        _lastMatches = shown;
                        var subtitle = memItems.Count > 0 ? memNote : $"{memNote} · иконок: {shown.Count}";
                        _overlay?.UpdateItems(shown, subtitle, show: true);
                        return shown;
                    }
                    else
                    {
                        _lastMatches = new List<AltarOverlayItem>();
                        _overlay?.HideOverlay();
                        return _lastMatches;
                    }
                }
                if (memOk && !memOpen)
                {
                    _activeEngineStatus = "Память: Дары закрыто";
                    _lastMatches = new List<AltarOverlayItem>();
                    _overlay?.HideOverlay();
                    return _lastMatches;
                }
                if (scanMode == "memory")
                {
                    _activeEngineStatus = $"Память: {memNote}";
                    if (force) _overlay?.UpdateItems(Array.Empty<AltarOverlayItem>(), _activeEngineStatus, show: true);
                    else _overlay?.HideOverlay();
                    return new List<AltarOverlayItem>();
                }
                _activeEngineStatus = $"Фолбэк OCR ({memNote})";
            }
            else
            {
                _activeEngineStatus = "OCR (детект окна Алтаря)";
            }

            double rx = Math.Clamp(cfg["regionX"]?.GetValue<double>() ?? 18.0, 0, 80) / 100.0;
            double ry = Math.Clamp(cfg["regionY"]?.GetValue<double>() ?? 6.0, 0, 80) / 100.0;
            double rw = Math.Clamp(cfg["regionW"]?.GetValue<double>() ?? 36.0, 10, 95) / 100.0;
            double rh = Math.Clamp(cfg["regionH"]?.GetValue<double>() ?? 82.0, 10, 95) / 100.0;
            bool alwaysShow = cfg["alwaysShowOverlay"]?.GetValue<bool>() ?? true;

            int x = rect.Left + (int)(winW * rx);
            int y = rect.Top + (int)(winH * ry);
            int w = Math.Min(winW - (x - rect.Left), (int)(winW * rw));
            int h = Math.Min(winH - (y - rect.Top), (int)(winH * rh));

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

            int wordCount = string.IsNullOrWhiteSpace(ocrText)
                ? 0
                : ocrText.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;

            bool altarDetected = !string.IsNullOrWhiteSpace(ocrText) && IsAltarWindowText(ocrText);

            // CRITICAL FIX: Never pop up in Hideout / on maps when the Ritual/Altar window isn't actually open!
            if (!altarDetected && !force)
            {
                _lastMatches = new List<AltarOverlayItem>();
                _overlay?.HideOverlay();
                return _lastMatches;
            }

            if (string.IsNullOrWhiteSpace(ocrText))
            {
                _overlay?.UpdateItems(Array.Empty<AltarOverlayItem>(), $"Скан {DateTime.Now:HH:mm:ss} · 0 слов (Алтарь не найден)", show: force);
                return new List<AltarOverlayItem>();
            }

            double minChaos = cfg["minChaosFilter"]?.GetValue<double>() ?? 0.0;

            var found = MatchItemsFromText(ocrText, minChaos);
            _lastMatches = found;

            var status = altarDetected
                ? $"Алтарь {DateTime.Now:HH:mm:ss} · {wordCount} слов · {found.Count} топ"
                : $"Ручной скан {DateTime.Now:HH:mm:ss} · {wordCount} слов · окна Алтаря не видно";
            if (found.Count > 0 || altarDetected && alwaysShow || force)
                _overlay?.UpdateItems(found, status, show: true);
            else
                _overlay?.HideOverlay();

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

    private static bool IsAltarWindowText(string ocrText)
    {
        var low = ocrText.ToLowerInvariant();
        if (AltarBlacklistHeaders.Any(b => low.Contains(b, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (AltarUniqueHeaders.Any(u => low.Contains(u, StringComparison.OrdinalIgnoreCase)))
            return true;
        int pairHits = AltarPairKeywords.Count(k => low.Contains(k, StringComparison.OrdinalIgnoreCase));
        return pairHits >= 2;
    }

    private (bool Ok, bool IsOpen, List<AltarOverlayItem> Items, string Note) TryReadAltarFromMemory()
    {
        if (!_ctx.IsAdmin) return (false, false, new(), "нужны права Админа");
        var offsets = Offsets.Load(_ctx.Config.OffsetsPath);

        try
        {
            using var mem = new GameMemory(offsets);
            mem.Attach();
            if (!mem.Attached || mem.GameStateAddress == 0)
                return (false, false, new(), "PoE 2 не подключена");

            long inGameState = mem.ReadPtrRaw(mem.GameStateAddress + offsets.GameState_States + offsets.InGameStateIndex * offsets.GameState_StateStride);
            if (inGameState <= 0x10000) return (false, false, new(), "не в игре");

            // Self-healing RitualWindow lookup:
            // InGameState + 0x308 = InGameUI Elements root -> vec(0x48)[80] = RitualWindow
            // Verified by child[9]+0x98 == "layby_pay_button" or child[15]+0x98 == "tribute_button"
            static bool IsHeap(long p) => p >= 0x10000000000L && p <= 0x7FFFFFFFFFFFL;

            bool IsRitualWindow(long el)
            {
                if (!IsHeap(el)) return false;
                long cs = mem.ReadPtrRaw(el + 0x10);
                long ce = mem.ReadPtrRaw(el + 0x18);
                long cnt = (ce - cs) / 8;
                if (!IsHeap(cs) || cnt < 10 || cnt > 40) return false;
                for (int j = 0; j < cnt; j++)
                {
                    long ch = mem.ReadPtrRaw(cs + j * 8);
                    if (!IsHeap(ch)) continue;
                    long namePtr = mem.ReadPtrRaw(ch + 0x98);
                    if (!IsHeap(namePtr)) continue;
                    var nm = mem.ReadUtf16Raw(namePtr, 28);
                    if (nm == "layby_pay_button" || nm == "tribute_button") return true;
                }
                return false;
            }

            long uiElementsRoot = mem.ReadPtrRaw(inGameState + 0x308);
            if (!IsHeap(uiElementsRoot))
                return (false, false, new(), "UI-корень (IGS+0x308) не найден");

            long vecBeg = mem.ReadPtrRaw(uiElementsRoot + 0x48);
            long vecEnd = mem.ReadPtrRaw(uiElementsRoot + 0x50);
            long rootCount = (vecEnd - vecBeg) / 8;
            if (!IsHeap(vecBeg) || rootCount <= 0 || rootCount > 400)
                return (false, false, new(), "вектор элементов UI пуст");

            long ritualWin = 0;
            if (rootCount > 80)
            {
                long cand80 = mem.ReadPtrRaw(vecBeg + 80 * 8);
                if (IsRitualWindow(cand80)) ritualWin = cand80;
            }
            if (ritualWin == 0)
            {
                for (int i = 0; i < rootCount; i++)
                {
                    long cand = mem.ReadPtrRaw(vecBeg + i * 8);
                    if (IsRitualWindow(cand)) { ritualWin = cand; break; }
                }
            }
            if (ritualWin == 0)
                return (true, false, new(), "Окно Дары не создано");

            // Find RitualGrid child (normally child[13], verified by slots having entity+0x08+0x08 starting with "Metadata/Items/")
            long rwBeg = mem.ReadPtrRaw(ritualWin + 0x10);
            long rwEnd = mem.ReadPtrRaw(ritualWin + 0x18);
            long rwCount = (rwEnd - rwBeg) / 8;
            if (!IsHeap(rwBeg) || rwCount <= 0 || rwCount > 40)
                return (true, false, new(), "Сетка Даров пуста");

            long gridEl = 0;
            bool LooksLikeItemGrid(long el, out long gBeg, out long gCnt)
            {
                gBeg = 0; gCnt = 0;
                if (!IsHeap(el)) return false;
                gBeg = mem.ReadPtrRaw(el + 0x10);
                long gEnd = mem.ReadPtrRaw(el + 0x18);
                gCnt = (gEnd - gBeg) / 8;
                if (!IsHeap(gBeg) || gCnt <= 0 || gCnt > 64) return false;
                long slot0 = mem.ReadPtrRaw(gBeg);
                if (!IsHeap(slot0)) return false;
                long ent0 = mem.ReadPtrRaw(slot0 + 0x4E0);
                if (!IsHeap(ent0)) return false;
                long det0 = mem.ReadPtrRaw(ent0 + 0x08);
                if (!IsHeap(det0)) return false;
                var mp = mem.ReadUtf16Raw(mem.ReadPtrRaw(det0 + 0x08), 64);
                return mp.StartsWith("Metadata/Items/", StringComparison.OrdinalIgnoreCase);
            }

            long gridBeg = 0, gridCnt = 0;
            if (rwCount > 13 && LooksLikeItemGrid(mem.ReadPtrRaw(rwBeg + 13 * 8), out gridBeg, out gridCnt))
                gridEl = mem.ReadPtrRaw(rwBeg + 13 * 8);
            else
            {
                for (int i = 0; i < rwCount; i++)
                {
                    long ch = mem.ReadPtrRaw(rwBeg + i * 8);
                    if (LooksLikeItemGrid(ch, out gridBeg, out gridCnt)) { gridEl = ch; break; }
                }
            }

            if (gridEl == 0 || gridCnt == 0)
                return (true, false, new(), "Сетка наград не найдена");

            // Build art-path -> EconomyItem map for 100% exact Unique identification (distinguishes Bristleboar vs The Wanderer on Leather Vest!)
            var uniqueByArt = BuildUniqueArtMap();

            // Read all items directly from memory: slot -> +0x4E0 entity -> details path + Base/RenderItem/Mods components
            var items = new List<AltarOverlayItem>();
            for (int i = 0; i < Math.Min(gridCnt, 40); i++)
            {
                long slot = mem.ReadPtrRaw(gridBeg + i * 8);
                if (!IsHeap(slot)) continue;
                long ent = mem.ReadPtrRaw(slot + 0x4E0);
                if (!IsHeap(ent)) continue;

                long det = mem.ReadPtrRaw(ent + 0x08);
                string metaPath = IsHeap(det) ? mem.ReadUtf16Raw(mem.ReadPtrRaw(det + 0x08), 110) : "";

                // Resolve entity components by name (Base, RenderItem, Mods, ...)
                var comps = IsHeap(det) ? mem.ResolveComponents(ent, det) : new Dictionary<string, long>();

                string ruName = "";
                if (comps.TryGetValue("Base", out long baseComp) && IsHeap(baseComp))
                {
                    long baseInfo = mem.ReadPtrRaw(baseComp + 0x10);
                    if (IsHeap(baseInfo))
                    {
                        long namePtr = mem.ReadPtrRaw(baseInfo + 0x30);
                        if (IsHeap(namePtr)) ruName = mem.ReadUtf16Raw(namePtr, 64).Trim();
                    }
                }
                if (string.IsNullOrEmpty(ruName))
                {
                    long compsBeg = mem.ReadPtrRaw(ent + 0x10);
                    if (IsHeap(compsBeg))
                    {
                        long comp0 = mem.ReadPtrRaw(compsBeg);
                        if (IsHeap(comp0))
                        {
                            long baseInfo = mem.ReadPtrRaw(comp0 + 0x10);
                            if (IsHeap(baseInfo))
                            {
                                long namePtr = mem.ReadPtrRaw(baseInfo + 0x30);
                                if (IsHeap(namePtr)) ruName = mem.ReadUtf16Raw(namePtr, 64).Trim();
                            }
                        }
                    }
                }

                // Read RenderItem art path ("Art/2DItems/...") to identify exact Unique item vs non-unique gear
                string artPath = "";
                if (comps.TryGetValue("RenderItem", out long renderComp) && IsHeap(renderComp))
                {
                    for (int off = 0x18; off <= 0x50; off += 8)
                    {
                        long p = mem.ReadPtrRaw(renderComp + off);
                        if (!IsHeap(p)) continue;
                        var s = mem.ReadUtf16Raw(p, 128);
                        if (s.StartsWith("Art/2DItems/", StringComparison.OrdinalIgnoreCase) ||
                            s.StartsWith("Art\\2DItems\\", StringComparison.OrdinalIgnoreCase))
                        {
                            artPath = s;
                            break;
                        }
                    }
                }

                string normArt = NormalizeArtPath(artPath);
                bool isUniqueArt = normArt.Contains("/uniques/", StringComparison.OrdinalIgnoreCase);

                string enName = "";
                if (!string.IsNullOrEmpty(ruName) && _ctx.Economy.RuToEnItem.TryGetValue(ruName, out var mappedEn))
                    enName = mappedEn;

                AltarOverlayItem? priced = null;
                string displayLabel = !string.IsNullOrEmpty(ruName)
                    ? ruName
                    : (!string.IsNullOrEmpty(enName) ? enName : ExtractItemNameFromPath(metaPath));

                // 1) Exact Unique match via RenderItem art path (100% immune to shared-base false positives!)
                if (!string.IsNullOrEmpty(normArt) && uniqueByArt.TryGetValue(normArt, out var exactUniq))
                {
                    priced = FormatEconomyItem(exactUniq);
                    var ruUniq = _ctx.Economy.EnToRuItem.TryGetValue(exactUniq.Name, out var mappedRu) ? mappedRu : exactUniq.Name;
                    displayLabel = ruUniq;
                }
                else if (isUniqueArt)
                {
                    // Unique item whose art wasn't in our art map: only price if base has a SINGLE unique (never blindly take MAX of a multi-unique base!)
                    var lookupBase = !string.IsNullOrEmpty(enName) ? enName : ExtractItemNameFromPath(metaPath);
                    var uniqMatches = _ctx.Economy.Current.Items
                        .Where(x => x.IsUnique && x.BaseType.Equals(lookupBase, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (uniqMatches.Count == 1)
                    {
                        priced = FormatEconomyItem(uniqMatches[0]);
                        var ruUniq = _ctx.Economy.EnToRuItem.TryGetValue(uniqMatches[0].Name, out var mappedRu) ? mappedRu : uniqMatches[0].Name;
                        displayLabel = ruUniq;
                    }
                    else
                    {
                        displayLabel = $"{displayLabel} (уник)";
                    }
                }
                else
                {
                    // 2) Non-unique item (currency, omen, tablet, splinter, normal/magic/rare gear):
                    // NEVER match IsUnique entries! (Fixes rare Leather Vest / Fine Belt inheriting unique prices!)
                    if (!string.IsNullOrEmpty(enName))
                        priced = MatchNonUniqueByCleanName(enName);
                    if ((priced is null || priced.PriceDiv <= 0) && !string.IsNullOrEmpty(ruName))
                    {
                        var tryRu = MatchNonUniqueByCleanName(ruName);
                        if (tryRu is not null && tryRu.PriceDiv > 0) priced = tryRu;
                    }
                    if ((priced is null || priced.PriceDiv <= 0) && !string.IsNullOrEmpty(metaPath))
                    {
                        var tryMeta = MatchNonUniqueByCleanName(ExtractItemNameFromPath(metaPath));
                        if (tryMeta is not null && tryMeta.PriceDiv > 0) priced = tryMeta;
                    }
                }

                if (string.IsNullOrWhiteSpace(displayLabel)) continue;

                if (priced is not null && priced.PriceDiv > 0)
                    items.Add(new AltarOverlayItem(displayLabel, priced.PriceText, priced.CurrencyKey, priced.PriceDiv, priced.Tag));
                else
                    items.Add(new AltarOverlayItem(displayLabel, "—", "", 0, isUniqueArt ? "Уник" : "База"));
            }

            // Optional Tribute string from legacy IGS+0x5C0 pointer if available
            string tributeLabel = "";
            if (offsets.Ritual_UiStateOffset != 0 && offsets.Ritual_ItemsVectorOffset != 0)
            {
                long tRoot = mem.ReadPtrRaw(inGameState + offsets.Ritual_UiStateOffset);
                if (IsHeap(tRoot))
                {
                    long tBeg = mem.ReadPtrRaw(tRoot + offsets.Ritual_ItemsVectorOffset);
                    long tEnd = mem.ReadPtrRaw(tRoot + offsets.Ritual_ItemsVectorOffset + 8);
                    long tCnt = (tEnd - tBeg) / 8;
                    if (IsHeap(tBeg) && tCnt > 0 && tCnt <= 200)
                    {
                        for (int i = 0; i < Math.Min(tCnt, 40); i++)
                        {
                            long ch = mem.ReadPtrRaw(tBeg + i * 8);
                            if (!IsHeap(ch)) continue;
                            long inner = mem.ReadPtrRaw(ch + offsets.Ritual_WindowIsVisible);
                            if (!IsHeap(inner)) continue;
                            var txt = mem.ReadUtf16Raw(mem.ReadPtrRaw(inner + 0xB8), 40);
                            if (!string.IsNullOrWhiteSpace(txt) &&
                                (txt.Contains("дани", StringComparison.OrdinalIgnoreCase) || txt.Contains("tribute", StringComparison.OrdinalIgnoreCase)))
                            {
                                tributeLabel = txt + " · ";
                                break;
                            }
                        }
                    }
                }
            }

            var sorted = items.OrderByDescending(x => x.PriceDiv).ThenBy(x => x.Name).ToList();
            if (sorted.Count > 0)
                _ctx.Events.Publish(new AltarDetectedEvent(sorted.Count, sorted[0].PriceDiv));
            return (true, true, sorted, $"Дары · {tributeLabel}{sorted.Count} поз. (из памяти)");
        }
        catch (Exception ex)
        {
            return (false, false, new(), ex.Message);
        }
    }

    private static string ExtractItemNameFromPath(string path)
    {
        var s = path.Split('|', 2)[0].Replace('\\', '/');
        var file = s.Split('/').LastOrDefault() ?? "";
        if (file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        // Split CamelCase: "RubyRing" -> "Ruby Ring", "FeatheredTiara" -> "Feathered Tiara"
        var spaced = System.Text.RegularExpressions.Regex.Replace(file, @"(?<!^)([A-Z])", " $1").Trim();
        return spaced;
    }

    private static string NormalizeArtPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var s = path.Trim().Replace('\\', '/');
        if (s.StartsWith("Art/", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        if (s.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        if (s.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.Trim('/').ToLowerInvariant();
    }

    private Dictionary<string, PriceItem> BuildUniqueArtMap()
    {
        var map = new Dictionary<string, PriceItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in _ctx.Economy.Current.Items)
        {
            if (!it.IsUnique || string.IsNullOrWhiteSpace(it.IconUrl)) continue;
            var art = ExtractArtPathFromIconUrl(it.IconUrl);
            if (string.IsNullOrEmpty(art)) continue;
            if (!map.TryGetValue(art, out var prev) || it.PriceDivine < prev.PriceDivine)
            {
                // Keep exact match (if duplicate art exists across foil/normal, prefer non-inflated entry)
                map[art] = it;
            }
        }
        return map;
    }

    private static string ExtractArtPathFromIconUrl(string url)
    {
        try
        {
            const string marker = "/gen/image/";
            int idx = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + marker.Length;
            int end = url.IndexOf('/', start);
            if (end <= start) return "";
            string b64 = url[start..end].Replace('-', '+').Replace('_', '/');
            int pad = b64.Length % 4;
            if (pad > 0) b64 += new string('=', 4 - pad);
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            int fIdx = json.IndexOf("\"f\":\"", StringComparison.Ordinal);
            if (fIdx < 0) return "";
            int fStart = fIdx + 5;
            int fEnd = json.IndexOf('"', fStart);
            if (fEnd <= fStart) return "";
            var rawF = json[fStart..fEnd].Replace("\\/", "/");
            return NormalizeArtPath(rawF);
        }
        catch { return ""; }
    }

    private AltarOverlayItem FormatEconomyItem(PriceItem top)
    {
        var eco = _ctx.Economy.Current;
        string priceText, curKey;
        if (top.PriceDivine >= 0.95) { priceText = $"{top.PriceDivine:0.##}"; curKey = "div"; }
        else if (top.PriceChaos >= 1.0) { priceText = $"{top.PriceChaos:0.#}"; curKey = "c"; }
        else { priceText = $"{Math.Max(1, Math.Round(top.PriceDivine * Math.Max(1, eco.DivineToExalted))):0}"; curKey = "ex"; }
        string tag = top.PriceDivine >= 1.0 ? "Топ" : (top.PriceChaos >= 5.0 ? "Продать" : "Мелочь");
        return new AltarOverlayItem(top.Name, priceText, curKey, Math.Round(top.PriceDivine, 3), tag);
    }

    private AltarOverlayItem? MatchNonUniqueByCleanName(string spacedName)
    {
        var eco = _ctx.Economy.Current;
        var hits = eco.Items.Where(i =>
            !i.IsUnique &&
            (i.Name.Equals(spacedName, StringComparison.OrdinalIgnoreCase) ||
             i.BaseType.Equals(spacedName, StringComparison.OrdinalIgnoreCase))).ToList();

        if (hits.Count == 0)
            return new AltarOverlayItem(spacedName, "—", "", 0, "База");

        var top = hits.OrderByDescending(x => x.PriceDivine).First();
        return FormatEconomyItem(top);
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
            if (results.Count >= 12) break;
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
