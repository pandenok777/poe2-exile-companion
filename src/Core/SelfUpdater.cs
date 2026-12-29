using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ExileCompanion.Core;

public sealed record UpdateCheckResult(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string? ReleaseUrl,
    string? DownloadUrl,
    string? Changelog,
    string? Error = null);

public static class SelfUpdater
{
    public const string CurrentVersion = "2.14.2";
    public const string Repo = "pandenok777/poe2-exile-companion";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"ExileCompanion/{CurrentVersion}");
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            var raw = await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var tag = (root.TryGetProperty("tag_name", out var t) ? t.GetString() : "") ?? "";
            var latest = tag.TrimStart('v', 'V').Trim();
            var htmlUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() : $"https://github.com/{Repo}/releases/latest";
            var body = root.TryGetProperty("body", out var bd) ? bd.GetString() : "";

            string? dlUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(url)) continue;
                    if (name.Contains("update", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        dlUrl = url;
                        break;
                    }
                    if (dlUrl is null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        dlUrl = url;
                }
            }

            bool hasUpdate = !string.IsNullOrEmpty(latest) && CompareVersions(latest, CurrentVersion) > 0;
            return new UpdateCheckResult(hasUpdate, CurrentVersion, string.IsNullOrEmpty(latest) ? CurrentVersion : latest, htmlUrl, dlUrl, body);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, $"https://github.com/{Repo}/releases", null, null, ex.Message);
        }
    }

    public static async Task<(bool Ok, string Message)> DownloadAndLaunchUpdaterAsync(string downloadUrl, string appDir, CancellationToken ct = default)
    {
        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ExileCompanionUpdate");
            Directory.CreateDirectory(tempDir);
            var zipPath = Path.Combine(tempDir, "update.zip");
            var cmdPath = Path.Combine(tempDir, "updater.cmd");

            using (var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(zipPath);
                await resp.Content.CopyToAsync(fs, ct);
            }

            int pid = Environment.ProcessId;
            string cleanAppDir = appDir.TrimEnd('\\', '/');
            string exePath = Path.Combine(cleanAppDir, "ExileCompanion.exe");

            var script = $"""
                @echo off
                chcp 65001 >nul
                echo Waiting for ExileCompanion (PID {pid}) to exit...
                timeout /t 2 /nobreak >nul
                taskkill /F /PID {pid} >nul 2>&1
                timeout /t 1 /nobreak >nul
                rmdir /s /q "{cleanAppDir}\ExileCompanion.exe.WebView2" >nul 2>&1
                powershell -NoProfile -Command "Expand-Archive -LiteralPath '{zipPath}' -DestinationPath '{cleanAppDir}' -Force"
                del /f /q "{zipPath}" >nul 2>&1
                start "" "{exePath}"
                del /f /q "%~f0" >nul 2>&1
                """;
            File.WriteAllText(cmdPath, script, System.Text.Encoding.UTF8);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{cmdPath}\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return (true, "Обновление скачано, перезапускаю программу...");
        }
        catch (Exception ex)
        {
            return (false, $"Ошибка обновления: {ex.Message}");
        }
    }

    private static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.').Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
        var pb = b.Split('.').Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }
}
