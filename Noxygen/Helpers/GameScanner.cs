using Microsoft.Win32;
using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Noxygen.Helpers;

public class GameScanner
{
    private static readonly Dictionary<string, (string Title, string ExeName)> KnownRiotProducts =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["valorant"] = ("VALORANT", "VALORANT-Win64-Shipping.exe"),
            ["league_of_legends"] = ("League of Legends", "League of Legends.exe"),
            ["bacon"] = ("Legends of Runeterra", "LoR.exe"),
            ["lion"] = ("2XKO", "Lion-Win64-Shipping.exe")
        };

    public List<Game> ScanAll()
    {
        var games = new List<Game>();

        Debug.WriteLine("---> [SCANNER START]");

        try { games.AddRange(ScanSteamGames()); } catch (Exception ex) { Debug.WriteLine($"Steam Scan Failure: {ex.Message}"); }
        try { games.AddRange(ScanEpicGames()); } catch (Exception ex) { Debug.WriteLine($"Epic Scan Failure: {ex.Message}"); }
        try { games.AddRange(ScanGogGames()); } catch (Exception ex) { Debug.WriteLine($"GOG Scan Failure: {ex.Message}"); }
        try { games.AddRange(ScanRiotGames()); } catch (Exception ex) { Debug.WriteLine($"Riot Scan Failure: {ex.Message}"); }
        try { games.AddRange(ScanRockstarGames()); } catch (Exception ex) { Debug.WriteLine($"Rockstar Scan Failure: {ex.Message}"); }
        try { games.AddRange(ScanUbisoftGames()); } catch (Exception ex) { Debug.WriteLine($"Ubisoft Scan Failure: {ex.Message}"); }

        var uniqueGames = games
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
            .GroupBy(g => g.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        Debug.WriteLine($"---> [SCANNER COMPLETE] Total Unique Games: {uniqueGames.Count}");
        return uniqueGames;
    }

    #region Steam Detection
    private List<Game> ScanSteamGames()
    {
        var games = new List<Game>();

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                     ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");

        if (key?.GetValue("SteamPath") is not string steamPath || !Directory.Exists(steamPath))
            return games;

        var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        var libraryPaths = new HashSet<string> { Path.Combine(steamPath, "steamapps") };

        if (File.Exists(vdfPath))
        {
            try
            {
                var vdfContent = File.ReadAllText(vdfPath);
                var matches = Regex.Matches(vdfContent, @"""path""\s+""([^""]+)""");
                foreach (Match match in matches)
                {
                    var path = match.Groups[1].Value.Replace(@"\\", @"\");
                    var appsPath = Path.Combine(path, "steamapps");
                    if (Directory.Exists(appsPath))
                        libraryPaths.Add(appsPath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[STEAM VDF PARSE ERROR]: {ex.Message}");
            }
        }

        foreach (var libPath in libraryPaths)
        {
            if (!Directory.Exists(libPath)) continue;

            foreach (var manifestFile in Directory.GetFiles(libPath, "appmanifest_*.acf"))
            {
                try
                {
                    var content = File.ReadAllText(manifestFile);

                    var nameMatch = Regex.Match(content, @"""name""\s+""([^""]+)""");
                    var dirMatch = Regex.Match(content, @"""installdir""\s+""([^""]+)""");

                    var appIdMatch = Regex.Match(content, @"""appid""\s+""?(\d+)""?");
                    string appId = appIdMatch.Success ? appIdMatch.Groups[1].Value.Trim() : string.Empty;

                    if (string.IsNullOrEmpty(appId) || !long.TryParse(appId, out _))
                    {
                        var fileMatch = Regex.Match(Path.GetFileName(manifestFile), @"appmanifest_(\d+)\.acf");
                        if (fileMatch.Success) appId = fileMatch.Groups[1].Value;
                    }

                    if (nameMatch.Success && dirMatch.Success)
                    {
                        string title = nameMatch.Groups[1].Value;

                        if (title.StartsWith("Steamworks") ||
                            title.StartsWith("Proton") ||
                            title.EndsWith("Server") ||
                            title.EndsWith("Dedicated Server") ||
                            title.Contains("Test Server"))
                            continue;

                        string folderName = dirMatch.Groups[1].Value;
                        string fullPath = Path.Combine(libPath, "common", folderName);

                        if (!Directory.Exists(fullPath)) continue;

                        if (games.Exists(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        string exePath = FindPrimaryExecutable(fullPath, title);

                        string coverUrl = !string.IsNullOrEmpty(appId)
                            ? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg"
                            : string.Empty;

                        games.Add(new Game
                        {
                            Title = title,
                            SteamId = appId,
                            InstallPath = fullPath,
                            ExecutablePath = exePath,
                            CoverArtUrl = coverUrl,
                            InstalledSizeGb = CalculateDirectorySizeGb(fullPath),
                            Launcher = "Steam"
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[STEAM MANIFEST ERROR]: {ex.Message}");
                }
            }
        }

        return games;
    }
    #endregion

    #region Epic Games Detection
    private List<Game> ScanEpicGames()
    {
        var games = new List<Game>();
        string epicManifestDir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";

        if (!Directory.Exists(epicManifestDir)) return games;

        foreach (var manifestFile in Directory.GetFiles(epicManifestDir, "*.item"))
        {
            try
            {
                var json = File.ReadAllText(manifestFile);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string title = root.TryGetProperty("DisplayName", out var nameProp) ? nameProp.GetString() ?? "" : "";
                string installPath = root.TryGetProperty("InstallLocation", out var pathProp) ? pathProp.GetString() ?? "" : "";
                string launchExe = root.TryGetProperty("LaunchExecutable", out var exeProp) ? exeProp.GetString() ?? "" : "";

                if (!string.IsNullOrEmpty(installPath) && Directory.Exists(installPath))
                {
                    string fullExePath = !string.IsNullOrEmpty(launchExe) ? Path.Combine(installPath, launchExe) : string.Empty;
                    if (string.IsNullOrEmpty(fullExePath) || !File.Exists(fullExePath))
                    {
                        fullExePath = FindPrimaryExecutable(installPath, title);
                    }

                    games.Add(new Game
                    {
                        Title = title,
                        InstallPath = installPath,
                        ExecutablePath = fullExePath,
                        InstalledSizeGb = CalculateDirectorySizeGb(installPath),
                        Launcher = "Epic Games"
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[EPIC MANIFEST ERROR]: {ex.Message}");
            }
        }

        return games;
    }
    #endregion

    #region GOG Galaxy Detection
    private List<Game> ScanGogGames()
    {
        var games = new List<Game>();
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");

        if (key == null) return games;

        foreach (var subKeyName in key.GetSubKeyNames())
        {
            try
            {
                using var gameKey = key.OpenSubKey(subKeyName);
                if (gameKey == null) continue;

                string title = gameKey.GetValue("gameName") as string ?? "";
                string path = gameKey.GetValue("path") as string ?? "";
                string exeName = gameKey.GetValue("exe") as string ?? "";

                if (!string.IsNullOrEmpty(title) && Directory.Exists(path))
                {
                    string fullExePath = !string.IsNullOrEmpty(exeName) ? Path.Combine(path, exeName) : string.Empty;
                    if (string.IsNullOrEmpty(fullExePath) || !File.Exists(fullExePath))
                    {
                        fullExePath = FindPrimaryExecutable(path, title);
                    }

                    games.Add(new Game
                    {
                        Title = title,
                        InstallPath = path,
                        ExecutablePath = fullExePath,
                        InstalledSizeGb = CalculateDirectorySizeGb(path),
                        Launcher = "GOG Galaxy"
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[GOG REGISTRY ERROR]: {ex.Message}");
            }
        }

        return games;
    }
    #endregion

    #region Riot Games Detection
    private List<Game> ScanRiotGames()
    {
        var games = new List<Game>();
        string metadataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games",
            "Metadata");

        if (Directory.Exists(metadataRoot))
        {
            foreach (var productDir in Directory.GetDirectories(metadataRoot))
            {
                try
                {
                    string folderName = Path.GetFileName(productDir);
                    if (string.Equals(folderName, "Riot Client", StringComparison.OrdinalIgnoreCase) ||
                        folderName.EndsWith(".pbe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string productKey = folderName.EndsWith(".live", StringComparison.OrdinalIgnoreCase)
                        ? folderName[..^5]
                        : folderName;

                    string yamlPath = Path.Combine(productDir, $"{folderName}.product_settings.yaml");
                    if (!File.Exists(yamlPath))
                        continue;

                    string? installPath = ExtractYamlInstallPath(File.ReadAllText(yamlPath));
                    if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                        continue;

                    double sizeGb = CalculateDirectorySizeGb(installPath);
                    if (sizeGb <= 0.0)
                        continue;

                    string title;
                    string? preferredExe = null;
                    if (KnownRiotProducts.TryGetValue(productKey, out var known))
                    {
                        title = known.Title;
                        preferredExe = known.ExeName;
                    }
                    else
                    {
                        title = productKey.Replace('_', ' ').Trim();
                    }

                    string exePath = string.Empty;
                    if (!string.IsNullOrWhiteSpace(preferredExe))
                    {
                        string directExe = Path.Combine(installPath, preferredExe);
                        if (File.Exists(directExe))
                        {
                            exePath = directExe;
                        }
                    }

                    if (string.IsNullOrEmpty(exePath))
                    {
                        exePath = FindPrimaryExecutable(installPath, title);
                    }

                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                        continue;

                    string exeName = Path.GetFileName(exePath);
                    if (exeName.StartsWith("RiotClient", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (games.Exists(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    games.Add(new Game
                    {
                        Title = title,
                        AppId = productKey,
                        InstallPath = installPath,
                        ExecutablePath = exePath,
                        InstalledSizeGb = sizeGb,
                        Launcher = "Riot Client"
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[RIOT METADATA ERROR]: {ex.Message}");
                }
            }
        }

        return games;
    }

    private static string? ExtractYamlInstallPath(string yamlContent)
    {
        var match = Regex.Match(
            yamlContent,
            @"^\s*product_install_full_path\s*:\s*""?([^""\r\n]+)""?\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        if (!match.Success)
            return null;

        string raw = match.Groups[1].Value.Trim().Replace('/', '\\');
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }
    #endregion

    #region Rockstar Games Detection
    private List<Game> ScanRockstarGames()
    {
        var games = new List<Game>();

        var registryRoots = new[]
        {
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Rockstar Games"),
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Rockstar Games")
        };

        foreach (var rootKey in registryRoots)
        {
            if (rootKey == null) continue;

            using (rootKey)
            {
                foreach (var subKeyName in rootKey.GetSubKeyNames())
                {
                    try
                    {
                        if (subKeyName.Contains("Launcher", StringComparison.OrdinalIgnoreCase) ||
                            subKeyName.Contains("Social Club", StringComparison.OrdinalIgnoreCase))
                            continue;

                        using var gameKey = rootKey.OpenSubKey(subKeyName);
                        if (gameKey == null) continue;

                        string? installPath = (gameKey.GetValue("InstallFolder") as string)
                                          ?? (gameKey.GetValue("InstallDir") as string)
                                          ?? (gameKey.GetValue("installLocation") as string);

                        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                            continue;

                        string title = subKeyName.Trim();
                        string exePath = FindPrimaryExecutable(installPath, title);

                        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                            continue;

                        double sizeGb = CalculateDirectorySizeGb(installPath);
                        if (sizeGb <= 0.0)
                            continue;

                        if (games.Exists(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        games.Add(new Game
                        {
                            Title = title,
                            InstallPath = installPath,
                            ExecutablePath = exePath,
                            InstalledSizeGb = sizeGb,
                            Launcher = "Rockstar"
                        });
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ROCKSTAR REGISTRY ERROR]: {ex.Message}");
                    }
                }
            }
        }

        string rockstarProgramFiles = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Rockstar Games");

        if (Directory.Exists(rockstarProgramFiles))
        {
            foreach (var dir in Directory.GetDirectories(rockstarProgramFiles))
            {
                try
                {
                    string folderName = Path.GetFileName(dir);
                    if (string.Equals(folderName, "Launcher", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(folderName, "Social Club", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string title = folderName.Trim();
                    if (games.Exists(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    string exePath = FindPrimaryExecutable(dir, title);
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                        continue;

                    double sizeGb = CalculateDirectorySizeGb(dir);
                    if (sizeGb <= 0.0)
                        continue;

                    games.Add(new Game
                    {
                        Title = title,
                        InstallPath = dir,
                        ExecutablePath = exePath,
                        InstalledSizeGb = sizeGb,
                        Launcher = "Rockstar"
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ROCKSTAR FOLDER SCAN ERROR]: {ex.Message}");
                }
            }
        }

        return games;
    }
    #endregion

    #region Ubisoft Connect Detection
    private List<Game> ScanUbisoftGames()
    {
        var games = new List<Game>();
        var shortcutIdByFolder = LoadUbisoftShortcutGameIds();

        var installRoots = new[]
        {
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs"),
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs")
        };

        foreach (var installsKey in installRoots)
        {
            if (installsKey == null) continue;

            using (installsKey)
            {
                foreach (var gameId in installsKey.GetSubKeyNames())
                {
                    try
                    {
                        using var gameKey = installsKey.OpenSubKey(gameId);
                        if (gameKey == null) continue;

                        string? installPath = (gameKey.GetValue("InstallDir") as string)
                                          ?? (gameKey.GetValue("InstallFolder") as string);

                        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                            continue;

                        string normalizedPath = Path.GetFullPath(installPath).TrimEnd('\\');
                        string folderName = Path.GetFileName(normalizedPath);
                        string title = FormatUbisoftTitle(folderName);
                        string exePath = FindPrimaryExecutable(normalizedPath, title);

                        double sizeGb = CalculateDirectorySizeGb(normalizedPath);
                        if (sizeGb <= 0.0 && string.IsNullOrWhiteSpace(exePath))
                            continue;

                        string resolvedId = gameId.Trim();
                        if (string.IsNullOrWhiteSpace(resolvedId) &&
                            shortcutIdByFolder.TryGetValue(folderName, out var mappedId))
                        {
                            resolvedId = mappedId;
                        }

                        if (games.Exists(g =>
                                g.Title.Equals(title, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrWhiteSpace(resolvedId) &&
                                 string.Equals(g.AppId, resolvedId, StringComparison.OrdinalIgnoreCase))))
                        {
                            continue;
                        }

                        games.Add(new Game
                        {
                            Title = title,
                            AppId = resolvedId,
                            InstallPath = normalizedPath,
                            ExecutablePath = exePath,
                            InstalledSizeGb = sizeGb,
                            Launcher = "Ubisoft Connect"
                        });
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[UBISOFT REGISTRY ERROR]: {ex.Message}");
                    }
                }
            }
        }

        // Fallback scan across Ubisoft launcher folders and fixed drives if registry misses an install
        var candidateGameDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? ubiLauncherDir = (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher")?.GetValue("InstallDir") as string)
                              ?? (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher")?.GetValue("InstallDir") as string);

        if (!string.IsNullOrWhiteSpace(ubiLauncherDir))
        {
            candidateGameDirs.Add(Path.Combine(ubiLauncherDir, "games"));
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                string root = drive.RootDirectory.FullName;
                candidateGameDirs.Add(Path.Combine(root, "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher", "games"));
                candidateGameDirs.Add(Path.Combine(root, "Program Files", "Ubisoft", "Ubisoft Game Launcher", "games"));
                candidateGameDirs.Add(Path.Combine(root, "Ubisoft", "Ubisoft Game Launcher", "games"));
                candidateGameDirs.Add(Path.Combine(root, "Ubisoft Games"));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UBISOFT DRIVE SCAN ERROR]: {ex.Message}");
        }

        foreach (string gamesRoot in candidateGameDirs)
        {
            if (!Directory.Exists(gamesRoot)) continue;

            foreach (string gameDir in Directory.GetDirectories(gamesRoot))
            {
                try
                {
                    string normalizedPath = Path.GetFullPath(gameDir).TrimEnd('\\');
                    string folderName = Path.GetFileName(normalizedPath);
                    string title = FormatUbisoftTitle(folderName);

                    if (games.Exists(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    string exePath = FindPrimaryExecutable(normalizedPath, title);
                    double sizeGb = CalculateDirectorySizeGb(normalizedPath);
                    if (sizeGb <= 0.0 && string.IsNullOrWhiteSpace(exePath))
                        continue;

                    shortcutIdByFolder.TryGetValue(folderName, out string? mappedId);

                    games.Add(new Game
                    {
                        Title = title,
                        AppId = mappedId ?? string.Empty,
                        InstallPath = normalizedPath,
                        ExecutablePath = exePath,
                        InstalledSizeGb = sizeGb,
                        Launcher = "Ubisoft Connect"
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[UBISOFT FOLDER SCAN ERROR]: {ex.Message}");
                }
            }
        }

        return games;
    }

    private static Dictionary<string, string> LoadUbisoftShortcutGameIds()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var shortcutFolders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            };

            foreach (string folder in shortcutFolders.Where(Directory.Exists))
            {
                foreach (string urlFile in Directory.GetFiles(folder, "*.url", SearchOption.AllDirectories))
                {
                    try
                    {
                        string content = File.ReadAllText(urlFile);
                        var match = Regex.Match(content, @"URL\s*=\s*uplay://launch/(\d+)", RegexOptions.IgnoreCase);
                        if (!match.Success) continue;

                        string gameId = match.Groups[1].Value.Trim();
                        string nameKey = Path.GetFileNameWithoutExtension(urlFile).Trim();
                        if (!string.IsNullOrWhiteSpace(nameKey) && !map.ContainsKey(nameKey))
                        {
                            map[nameKey] = gameId;
                        }
                    }
                    catch
                    {
                        // Ignore unreadable shortcut files
                    }
                }
            }
        }
        catch
        {
            // Ignore shortcut lookup errors
        }

        return map;
    }

    private static string FormatUbisoftTitle(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName)) return string.Empty;
        string cleaned = folderName.Replace('_', ' ').Replace('-', ' ').Trim();
        return Regex.Replace(cleaned, @"\s+", " ");
    }
    #endregion

    #region Executable Resolution & Directory Helper
    public static string FindPrimaryExecutable(string folderPath, string title)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return string.Empty;

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            };

            var files = new DirectoryInfo(folderPath).EnumerateFiles("*.exe", options)
                .Select(f => f.FullName)
                .ToList();

            if (!files.Any()) return string.Empty;

            var filtered = files.Where(f =>
            {
                string name = Path.GetFileName(f).ToLowerInvariant();
                return !name.Contains("unins") &&
                       !name.Contains("setup") &&
                       !name.Contains("crash") &&
                       !name.Contains("unityweb") &&
                       !name.Contains("redist") &&
                       !name.Contains("dxsetup");
            }).ToList();

            if (!filtered.Any()) filtered = files;

            string sanitizedTitle = new string(title.Where(char.IsLetterOrDigit).ToArray());
            var bestMatch = filtered.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f)
                .Replace(" ", "")
                .Equals(sanitizedTitle, StringComparison.OrdinalIgnoreCase));

            return bestMatch ?? filtered.FirstOrDefault() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private double CalculateDirectorySizeGb(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return 0;

        try
        {
            var dirInfo = new DirectoryInfo(path);
            long totalBytes = 0;

            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            };

            foreach (var file in dirInfo.EnumerateFiles("*", options))
            {
                totalBytes += file.Length;
            }

            return Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 2);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SIZE CALCULATION ERROR] Path '{path}': {ex.Message}");
            return 0.0;
        }
    }
    #endregion
}