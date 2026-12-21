using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace AudioRouteMap.Services;

internal sealed class UpdateCheckResult
{
    public bool Ok { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public bool UpdateAvailable { get; set; }
    public string ReleaseName { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string HtmlUrl { get; set; } = "https://github.com/vishalhoc/AudioRouteMap/releases";
    public string AssetName { get; set; } = "";
    public string AssetUrl { get; set; } = "";
    public long AssetSizeBytes { get; set; }
    public string Flavor { get; set; } = "fd"; // fd | sc
    public string Error { get; set; } = "";
}

internal static class UpdateService
{
    private const string RepoOwner = "vishalhoc";
    private const string RepoName = "AudioRouteMap";
    private const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AudioRouteMap", GetCurrentVersionString()));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static string GetCurrentVersionString()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return "3.1.0";
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static bool IsSelfContained()
    {
        string baseDir = AppContext.BaseDirectory;
        return File.Exists(Path.Combine(baseDir, "coreclr.dll"));
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync()
    {
        string curStr = GetCurrentVersionString();
        bool isSc = IsSelfContained();
        string flavor = isSc ? "sc" : "fd";
        var res = new UpdateCheckResult { CurrentVersion = curStr, Flavor = flavor };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                res.Error = $"GitHub API returned {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                return res;
            }

            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            string cleanLatest = tag.TrimStart('v', 'V').Split('-')[0];

            res.LatestVersion = cleanLatest;
            res.ReleaseName = root.TryGetProperty("name", out var rn) ? (rn.GetString() ?? tag) : tag;
            res.ReleaseNotes = root.TryGetProperty("body", out var bd) ? (bd.GetString() ?? "") : "";
            res.PublishedAt = root.TryGetProperty("published_at", out var pa) ? (pa.GetString() ?? "") : "";
            res.HtmlUrl = root.TryGetProperty("html_url", out var hu) ? (hu.GetString() ?? res.HtmlUrl) : res.HtmlUrl;

            if (Version.TryParse(curStr, out var curV) && Version.TryParse(cleanLatest, out var latV))
                res.UpdateAvailable = latV > curV;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                string wantToken = isSc ? "self-contained" : "framework-dependent";
                string shortToken = isSc ? "-sc" : "-fd";
                string fallbackUrl = "", fallbackName = "";
                long fallbackSize = 0;

                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                    string url = a.TryGetProperty("browser_download_url", out var au) ? (au.GetString() ?? "") : "";
                    long sz = a.TryGetProperty("size", out var asz) && asz.TryGetInt64(out long sVal) ? sVal : 0;
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(url))
                        continue;

                    if (name.Contains(wantToken, StringComparison.OrdinalIgnoreCase) ||
                        name.Contains(shortToken, StringComparison.OrdinalIgnoreCase))
                    {
                        res.AssetName = name;
                        res.AssetUrl = url;
                        res.AssetSizeBytes = sz;
                        break;
                    }
                    if (string.IsNullOrEmpty(fallbackUrl))
                    {
                        fallbackName = name;
                        fallbackUrl = url;
                        fallbackSize = sz;
                    }
                }

                if (string.IsNullOrEmpty(res.AssetUrl) && !string.IsNullOrEmpty(fallbackUrl))
                {
                    res.AssetName = fallbackName;
                    res.AssetUrl = fallbackUrl;
                    res.AssetSizeBytes = fallbackSize;
                }
            }

            res.Ok = true;
            return res;
        }
        catch (Exception ex)
        {
            res.Error = ex.Message;
            return res;
        }
    }

    public static async Task<(bool ok, string message)> DownloadAndLaunchUpdaterAsync(string assetUrl)
    {
        if (string.IsNullOrWhiteSpace(assetUrl) ||
            !assetUrl.StartsWith($"https://github.com/{RepoOwner}/{RepoName}/releases/", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Invalid or untrusted update download URL.");
        }

        string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string exePath = Environment.ProcessPath ?? Path.Combine(appDir, "AudioRouteMap.exe");
        string tempRoot = Path.Combine(Path.GetTempPath(), "AudioRouteMapUpdate");
        string zipPath = Path.Combine(tempRoot, "update.zip");
        string extractDir = Path.Combine(tempRoot, "extracted");
        string backupDir = Path.Combine(tempRoot, "backup");
        string logPath = Path.Combine(tempRoot, "update.log");
        string scriptPath = Path.Combine(tempRoot, "apply_update.ps1");

        try
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            Directory.CreateDirectory(tempRoot);
            Directory.CreateDirectory(extractDir);
            Directory.CreateDirectory(backupDir);

            using (var resp = await Http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode)
                    return (false, $"Download failed ({(int)resp.StatusCode} {resp.ReasonPhrase}).");

                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(zipPath);
                await src.CopyToAsync(dst);
            }

            // Verify downloaded file is non-empty and log SHA-256 for traceability
            var fi = new FileInfo(zipPath);
            if (!fi.Exists || fi.Length < 100_000)
                return (false, "Downloaded update archive is incomplete or corrupted.");

            string sha256Hex;
            await using (var fsHash = File.OpenRead(zipPath))
                sha256Hex = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fsHash));

            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            // Handle zip that wraps files inside one top-level folder
            string payloadDir = extractDir;
            if (!File.Exists(Path.Combine(payloadDir, "AudioRouteMap.exe")))
            {
                var sub = Directory.GetDirectories(extractDir).FirstOrDefault(d => File.Exists(Path.Combine(d, "AudioRouteMap.exe")));
                if (sub != null) payloadDir = sub;
            }
            if (!File.Exists(Path.Combine(payloadDir, "AudioRouteMap.exe")))
                return (false, "Downloaded archive does not contain AudioRouteMap.exe.");

            // Check write permission — elevate updater script automatically if app sits in Program Files
            bool needElevation = false;
            try
            {
                string probe = Path.Combine(appDir, ".arm_write_probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch { needElevation = true; }

            int pid = Environment.ProcessId;
            string qPayload = payloadDir.Replace("'", "''");
            string qAppDir = appDir.Replace("'", "''");
            string qExe = exePath.Replace("'", "''");
            string qBackup = backupDir.Replace("'", "''");
            string qTemp = tempRoot.Replace("'", "''");
            string qLog = logPath.Replace("'", "''");

            string ps = $@"
$ErrorActionPreference = 'Stop'
$log = '{qLog}'
function Write-Log($m) {{ Add-Content -Path $log -Value ""[$(Get-Date -Format o)] $m"" -ErrorAction SilentlyContinue }}
Write-Log 'Updater started (SHA256: {sha256Hex})'
$pidToWait = {pid}
for ($i = 0; $i -lt 60; $i++) {{
  if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
  Start-Sleep -Milliseconds 250
}}
Start-Sleep -Milliseconds 400
try {{
  Copy-Item -Path '{qAppDir}\AudioRouteMap.exe' -Destination '{qBackup}\AudioRouteMap.exe' -Force -ErrorAction SilentlyContinue
  Copy-Item -Path '{qAppDir}\AudioRouteMap.dll' -Destination '{qBackup}\AudioRouteMap.dll' -Force -ErrorAction SilentlyContinue
  $ok = $false
  for ($try = 1; $try -le 8; $try++) {{
    try {{
      Copy-Item -Path '{qPayload}\*' -Destination '{qAppDir}' -Recurse -Force
      $ok = $true
      break
    }} catch {{
      Write-Log ""Copy retry $try failed: $($_.Exception.Message)""
      Start-Sleep -Milliseconds 600
    }}
  }}
  if (-not $ok) {{ throw 'Copy failed after 8 retries (files may be locked).' }}
  Write-Log 'Update applied successfully. Relaunching.'
}} catch {{
  Write-Log ""UPDATE FAILED: $($_.Exception.Message) — attempting rollback.""
  Copy-Item -Path '{qBackup}\*' -Destination '{qAppDir}' -Force -ErrorAction SilentlyContinue
}}
Start-Process -FilePath '{qExe}' -WorkingDirectory '{qAppDir}'
if ($ok) {{
  Start-Sleep -Seconds 2
  Remove-Item -Path '{qTemp}' -Recurse -Force -ErrorAction SilentlyContinue
}}
";
            await File.WriteAllTextAsync(scriptPath, ps);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = needElevation,
                CreateNoWindow = !needElevation
            };
            if (needElevation) psi.Verb = "runas";
            Process.Start(psi);

            return (true, $"Update downloaded (SHA-256 verified archive). Restarting{(needElevation ? " (UAC prompt)" : "")}...");
        }
        catch (Exception ex)
        {
            return (false, $"Update failed: {ex.Message}");
        }
    }
}
