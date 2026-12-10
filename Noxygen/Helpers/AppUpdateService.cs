using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Noxygen.Services;

public sealed class AppUpdateInfo
{
    public bool IsUpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string InstallerDownloadUrl { get; init; } = string.Empty;
    public string InstallerFileName { get; init; } = string.Empty;
    public string ReleasePageUrl { get; init; } = string.Empty;
}

public sealed class AppUpdateService
{
    private const string GitHubOwner = "hxdd7";
    private const string GitHubRepo = "Noxygen";

    // Prevents rapid repeated automatic startup checks across launches/re-checks
    private static readonly TimeSpan StartupCheckCooldown = TimeSpan.FromMinutes(10);

    private static readonly HttpClient _httpClient = CreateHttpClient();
    private static readonly SemaphoreSlim _checkLock = new(1, 1);
    private static readonly string UpdatesFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Noxygen",
        "Updates");

    private static bool _hasCheckedStartupThisSession;
    private static DateTimeOffset _lastCheckUtc = DateTimeOffset.MinValue;

    public static AppUpdateInfo? LatestCachedUpdate { get; private set; }
    public static event Action<AppUpdateInfo>? UpdateAvailable;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NoxygenUpdater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentAppVersionString()
    {
        var raw = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(raw))
        {
            int plusIndex = raw.IndexOf('+');
            if (plusIndex > 0)
            {
                raw = raw[..plusIndex];
            }
        }
        else
        {
            raw = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
        }

        Version current = ParseCleanVersion(raw);
        return current.Build > 0
            ? $"{current.Major}.{current.Minor}.{current.Build}"
            : $"{current.Major}.{current.Minor}.0";
    }

    /// <summary>
    /// Runs at most once per app session on startup (respecting cooldown).
    /// </summary>
    public async Task<AppUpdateInfo?> CheckForUpdatesOnStartupAsync(
        bool raiseEventIfAvailable = true,
        CancellationToken cancellationToken = default)
    {
        if (_hasCheckedStartupThisSession)
        {
            return LatestCachedUpdate;
        }

        if (DateTimeOffset.UtcNow - _lastCheckUtc < StartupCheckCooldown)
        {
            return LatestCachedUpdate;
        }

        _hasCheckedStartupThisSession = true;
        return await CheckForUpdatesAsync(raiseEventIfAvailable, cancellationToken);
    }

    /// <summary>
    /// Runs on explicit user button click (no background polling or retry loop).
    /// </summary>
    public async Task<AppUpdateInfo> CheckForUpdatesAsync(
        bool raiseEventIfAvailable = false,
        CancellationToken cancellationToken = default)
    {
        await _checkLock.WaitAsync(cancellationToken);
        try
        {
            _lastCheckUtc = DateTimeOffset.UtcNow;

            string currentVersionStr = GetCurrentAppVersionString();
            Version currentVersion = ParseCleanVersion(currentVersionStr);

            string apiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";
            using var response = await _httpClient.GetAsync(apiUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            string releaseName = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
            string body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? string.Empty : string.Empty;

            string latestVersionStr = NormalizeVersionTag(!string.IsNullOrWhiteSpace(tagName) ? tagName : releaseName);
            Version latestVersion = ParseCleanVersion(latestVersionStr);

            string installerUrl = string.Empty;
            string installerName = string.Empty;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var aName) ? aName.GetString() ?? string.Empty : string.Empty;
                    string downloadUrl = asset.TryGetProperty("browser_download_url", out var aUrl) ? aUrl.GetString() ?? string.Empty : string.Empty;

                    if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        installerName = assetName;
                        installerUrl = downloadUrl;
                        break;
                    }
                }
            }

            bool isNewer = latestVersion > currentVersion;

            var info = new AppUpdateInfo
            {
                IsUpdateAvailable = isNewer,
                CurrentVersion = currentVersionStr,
                LatestVersion = string.IsNullOrWhiteSpace(latestVersionStr) ? currentVersionStr : latestVersionStr,
                ReleaseNotes = body,
                InstallerDownloadUrl = installerUrl,
                InstallerFileName = installerName,
                ReleasePageUrl = htmlUrl
            };

            if (isNewer)
            {
                LatestCachedUpdate = info;
                if (raiseEventIfAvailable)
                {
                    UpdateAvailable?.Invoke(info);
                }
            }

            return info;
        }
        finally
        {
            _checkLock.Release();
        }
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateInfo updateInfo,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(updateInfo.InstallerDownloadUrl))
        {
            throw new InvalidOperationException("No Windows installer (.exe) asset was found on the latest GitHub release.");
        }

        Directory.CreateDirectory(UpdatesFolder);

        foreach (var oldFile in Directory.GetFiles(UpdatesFolder, "*.exe"))
        {
            try { File.Delete(oldFile); } catch { }
        }

        string safeFileName = string.IsNullOrWhiteSpace(updateInfo.InstallerFileName)
            ? $"Noxygen_Setup_{updateInfo.LatestVersion}.exe"
            : string.Join("_", updateInfo.InstallerFileName.Split(Path.GetInvalidFileNameChars()));

        string destinationPath = Path.Combine(UpdatesFolder, safeFileName);
        string tempPath = destinationPath + ".download";

        using var response = await _httpClient.GetAsync(
            updateInfo.InstallerDownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using (var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalRead += bytesRead;

                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    progress?.Report(Math.Clamp((double)totalRead / totalBytes.Value * 100.0, 0, 100));
                }
            }
        }

        File.Move(tempPath, destinationPath, overwrite: true);
        progress?.Report(100.0);
        return destinationPath;
    }

    public static void LaunchInstallerAndExit(string installerPath, bool silent = false)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            throw new FileNotFoundException("Downloaded installer could not be found.", installerPath);
        }

        string arguments = silent
            ? "/VERYSILENT /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS /NORESTART"
            : "/CLOSEAPPLICATIONS /NORESTART";

        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = arguments,
            UseShellExecute = true
        });

        if (App.Current is App app)
        {
            app.ExitAppCompletely();
        }
        else
        {
            Process.GetCurrentProcess().Kill();
        }
    }

    private static string NormalizeVersionTag(string rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag)) return "0.0.0";

        string trimmed = rawTag.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[1..];
        }

        int dashIndex = trimmed.IndexOf('-');
        if (dashIndex > 0)
        {
            trimmed = trimmed[..dashIndex];
        }

        return trimmed;
    }

    private static Version ParseCleanVersion(string versionText)
    {
        string normalized = NormalizeVersionTag(versionText);
        var parts = normalized
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out int n) ? n : 0)
            .ToList();

        int major = parts.Count > 0 ? parts[0] : 0;
        int minor = parts.Count > 1 ? parts[1] : 0;
        int build = parts.Count > 2 ? parts[2] : 0;
        int revision = parts.Count > 3 ? parts[3] : 0;

        return new Version(major, minor, build, revision);
    }
}