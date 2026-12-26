using System.Drawing.Imaging;
using ExileCompanion.Economy;

namespace ExileCompanion.Modules.AltarScanner;

public sealed record IconTemplate(string Name, string Category, double PriceDiv, double PriceChaos, float[] Signature);
public sealed record IconMatchHit(string Name, double PriceDiv, double PriceChaos, float Score);

public sealed class RitualIconMatcher : IDisposable
{
    private const int SigSize = 12;
    private readonly string _iconDir;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly List<IconTemplate> _templates = new();
    private readonly object _lock = new();

    public int LoadedCount { get { lock (_lock) return _templates.Count; } }

    public RitualIconMatcher(string dataDir)
    {
        _iconDir = Path.Combine(dataDir, "item_icons");
        Directory.CreateDirectory(_iconDir);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ExileCompanion/2.12");
    }

    public async Task<int> SyncIconsAsync(EconomySnapshot eco, int maxIcons = 160, CancellationToken ct = default)
    {
        var candidates = eco.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.IconUrl) && i.PriceChaos >= 1.0)
            .OrderByDescending(i => i.PriceDivine)
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(maxIcons)
            .ToList();

        var loaded = new List<IconTemplate>();
        foreach (var item in candidates)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var url = item.IconUrl!.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? item.IconUrl!
                    : "https://web.poecdn.com" + (item.IconUrl!.StartsWith("/") ? item.IconUrl! : "/" + item.IconUrl!);
                var safeName = Sanitize(item.Name) + ".png";
                var localPath = Path.Combine(_iconDir, safeName);

                if (!File.Exists(localPath))
                {
                    if (url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) continue; // System.Drawing skips webp
                    var bytes = await _http.GetByteArrayAsync(url, ct);
                    if (bytes.Length < 100) continue;
                    await File.WriteAllBytesAsync(localPath, bytes, ct);
                }

                using var bmp = new Bitmap(localPath);
                var sig = ComputeSignature(bmp);
                if (sig is not null)
                    loaded.Add(new IconTemplate(item.Name, item.Category, item.PriceDivine, item.PriceChaos, sig));
            }
            catch { }
        }

        lock (_lock)
        {
            _templates.Clear();
            _templates.AddRange(loaded);
        }
        return loaded.Count;
    }

    public List<IconMatchHit> MatchGrid(Bitmap gridBmp, int cols = 8, int rows = 7, float minScore = 0.72f)
    {
        List<IconTemplate> snap;
        lock (_lock) snap = _templates.ToList();
        if (snap.Count == 0) return new();

        int cellW = Math.Max(1, gridBmp.Width / cols);
        int cellH = Math.Max(1, gridBmp.Height / rows);
        var hits = new Dictionary<string, IconMatchHit>(StringComparer.OrdinalIgnoreCase);

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var rect = new Rectangle(c * cellW + 4, r * cellH + 4, Math.Max(8, cellW - 8), Math.Max(8, cellH - 8));
                if (rect.Right > gridBmp.Width || rect.Bottom > gridBmp.Height) continue;
                using var cell = gridBmp.Clone(rect, PixelFormat.Format24bppRgb);
                if (!HasItemVisual(cell)) continue;

                var sig = ComputeSignature(cell);
                if (sig is null) continue;

                IconTemplate? best = null;
                float bestScore = minScore;
                foreach (var tpl in snap)
                {
                    float sc = CosineSim(sig, tpl.Signature);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        best = tpl;
                    }
                }

                if (best is not null)
                {
                    if (!hits.TryGetValue(best.Name, out var prev) || bestScore > prev.Score)
                        hits[best.Name] = new IconMatchHit(best.Name, best.PriceDiv, best.PriceChaos, bestScore);
                }
            }
        }

        return hits.Values.OrderByDescending(h => h.PriceDiv).ThenByDescending(h => h.Score).Take(12).ToList();
    }

    private static bool HasItemVisual(Bitmap cell)
    {
        // Check brightness variance — empty Ritual grid slots are dark uniform tiles
        long sum = 0, sumSq = 0;
        int n = 0;
        for (int y = 0; y < cell.Height; y += 4)
            for (int x = 0; x < cell.Width; x += 4)
            {
                var p = cell.GetPixel(x, y);
                int l = (p.R + p.G + p.B) / 3;
                sum += l;
                sumSq += l * l;
                n++;
            }
        if (n == 0) return false;
        double mean = (double)sum / n;
        double variance = (double)sumSq / n - mean * mean;
        return variance > 420 && mean > 18;
    }

    private static float[]? ComputeSignature(Bitmap src)
    {
        try
        {
            using var small = new Bitmap(src, new Size(SigSize, SigSize));
            var vec = new float[SigSize * SigSize * 3];
            double mean = 0;
            int idx = 0;
            for (int y = 0; y < SigSize; y++)
                for (int x = 0; x < SigSize; x++)
                {
                    var p = small.GetPixel(x, y);
                    vec[idx++] = p.R;
                    vec[idx++] = p.G;
                    vec[idx++] = p.B;
                    mean += p.R + p.G + p.B;
                }
            mean /= vec.Length;
            double norm = 0;
            for (int i = 0; i < vec.Length; i++)
            {
                vec[i] = (float)(vec[i] - mean);
                norm += vec[i] * vec[i];
            }
            norm = Math.Sqrt(norm);
            if (norm < 1e-3) return null;
            for (int i = 0; i < vec.Length; i++) vec[i] = (float)(vec[i] / norm);
            return vec;
        }
        catch { return null; }
    }

    private static float CosineSim(float[] a, float[] b)
    {
        float dot = 0;
        for (int i = 0; i < a.Length; i++) dot += a[i] * b[i];
        return dot;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    public void Dispose() => _http.Dispose();
}
