using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Noxygen.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private const string SelectedThemeKey = "AppSelectedTheme";
    private const string MinimizeOnGameLaunchKey = "MinimizeAppOnGameLaunch";
    private const string MinimizeToTrayOnCloseKey = "MinimizeAppToTrayOnClose";
    private const string TrackExternalGameLaunchesKey = "TrackExternalGameLaunches";
    private const string ShowStoreOffersPageKey = "ShowStoreOffersPage";

    private readonly LauncherDataService _launcherService = new();
    private readonly PlaytimeTrackerService _playtimeTrackerService = new();
    private readonly GameDataService _gameDataService = new();
    private readonly SteamMetadataService _steamMetadataService = new();
    private readonly AppUpdateService _updateService = new();

    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private bool _minimizeOnGameLaunch = true;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose;

    [ObservableProperty]
    private bool _trackExternalGameLaunches = true;

    [ObservableProperty]
    private bool _showStoreOffersPage = true;

    [ObservableProperty]
    private string _currentVersionDisplay = AppUpdateService.GetCurrentAppVersionString();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private string _updateStatusText = "Check GitHub Releases for the latest version";

    public bool CanCheckForUpdates => !IsCheckingForUpdates;

    public SettingsViewModel()
    {
        _selectedThemeIndex = GetSavedThemeIndex();
        _minimizeOnGameLaunch = ShouldMinimizeOnGameLaunch();
        _minimizeToTrayOnClose = ShouldMinimizeToTrayOnClose();
        _trackExternalGameLaunches = ShouldTrackExternalGameLaunches();
        _showStoreOffersPage = ShouldShowStoreOffersPage();

        if (AppUpdateService.LatestCachedUpdate is { IsUpdateAvailable: true } cached)
        {
            UpdateStatusText = $"Version {cached.LatestVersion} is available";
        }
    }

    private static string GetSettingsFilePath()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Noxygen");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, "settings.json");
    }

    private static Dictionary<string, JsonElement> LoadSettingsDictionary()
    {
        try
        {
            string path = GetSettingsFilePath();
            if (!File.Exists(path))
            {
                return new Dictionary<string, JsonElement>();
            }

            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)
                   ?? new Dictionary<string, JsonElement>();
        }
        catch
        {
            return new Dictionary<string, JsonElement>();
        }
    }

    private static void SaveSettingsDictionary(Dictionary<string, JsonElement> settings)
    {
        try
        {
            string path = GetSettingsFilePath();
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Ignore write errors
        }
    }

    private static void SetSettingValue<T>(string key, T value)
    {
        var settings = LoadSettingsDictionary();
        settings[key] = JsonSerializer.SerializeToElement(value);
        SaveSettingsDictionary(settings);
    }

    private static bool TryGetSettingInt(string key, out int value)
    {
        var settings = LoadSettingsDictionary();
        if (settings.TryGetValue(key, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetSettingBool(string key, out bool value)
    {
        var settings = LoadSettingsDictionary();
        if (settings.TryGetValue(key, out var element) &&
            (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
        {
            value = element.GetBoolean();
            return true;
        }

        value = default;
        return false;
    }

    public static int GetSavedThemeIndex()
    {
        return TryGetSettingInt(SelectedThemeKey, out int value) ? value : 0;
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        SetSettingValue(SelectedThemeKey, value);

        if (App.MainWindow is MainWindow mainWindow && mainWindow.Content is FrameworkElement rootElement)
        {
            ElementTheme newTheme = value switch
            {
                1 => ElementTheme.Light,
                2 => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            rootElement.RequestedTheme = newTheme;
            mainWindow.UpdateTitleBarTheme(rootElement.ActualTheme);
        }
    }

    partial void OnMinimizeOnGameLaunchChanged(bool value)
    {
        SetSettingValue(MinimizeOnGameLaunchKey, value);
    }

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        SetSettingValue(MinimizeToTrayOnCloseKey, value);
    }

    partial void OnTrackExternalGameLaunchesChanged(bool value)
    {
        SetSettingValue(TrackExternalGameLaunchesKey, value);

        if (App.MainWindow is MainWindow mainWindow)
        {
            mainWindow.SyncExternalGameWatcher();
        }
    }

    partial void OnShowStoreOffersPageChanged(bool value)
    {
        SetSettingValue(ShowStoreOffersPageKey, value);

        if (App.MainWindow is MainWindow mainWindow)
        {
            mainWindow.SyncStoreSidebarVisibility();
        }
    }

    public static bool ShouldShowStoreOffersPage()
    {
        if (TryGetSettingBool(ShowStoreOffersPageKey, out bool value))
        {
            return value;
        }

        return true;
    }

    public static bool ShouldTrackExternalGameLaunches()
    {
        if (TryGetSettingBool(TrackExternalGameLaunchesKey, out bool value))
        {
            return value;
        }

        return true;
    }

    public static bool ShouldMinimizeOnGameLaunch()
    {
        if (TryGetSettingBool(MinimizeOnGameLaunchKey, out bool value))
        {
            return value;
        }

        return true;
    }

    public static bool ShouldMinimizeToTrayOnClose()
    {
        if (TryGetSettingBool(MinimizeToTrayOnCloseKey, out bool value))
        {
            return value;
        }

        return false;
    }

    public static void ApplyTheme(int themeIndex)
    {
        if (App.MainWindow?.Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = themeIndex switch
            {
                1 => ElementTheme.Light,
                2 => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingForUpdates) return;

        IsCheckingForUpdates = true;
        UpdateStatusText = "Checking for updates...";

        try
        {
            var updateInfo = await _updateService.CheckForUpdatesAsync();

            if (!updateInfo.IsUpdateAvailable)
            {
                UpdateStatusText = $"Up to date (v{updateInfo.CurrentVersion})";
                await ShowMessageDialogAsync(
                    "You're Up to Date",
                    $"Noxygen {updateInfo.CurrentVersion} is the latest available version.");
                return;
            }

            UpdateStatusText = $"Version {updateInfo.LatestVersion} is available";

            if (App.MainWindow?.Content is not FrameworkElement root || root.XamlRoot == null)
            {
                return;
            }

            bool hasDirectInstaller = !string.IsNullOrWhiteSpace(updateInfo.InstallerDownloadUrl);

            var dialog = new ContentDialog
            {
                Title = $"Update Available: v{updateInfo.LatestVersion}",
                Content = $"Current version: {updateInfo.CurrentVersion}\nLatest version: {updateInfo.LatestVersion}\n\n{(hasDirectInstaller ? "Download and launch the installer now? Your game library and playtime history will be kept intact." : "Open the GitHub release page to download the latest installer?")}",
                PrimaryButtonText = hasDirectInstaller ? "Download & Install" : "Open Release Page",
                CloseButtonText = "Later",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = root.XamlRoot
            };

            var decision = await dialog.ShowAsync();
            if (decision != ContentDialogResult.Primary)
            {
                return;
            }

            if (!hasDirectInstaller)
            {
                if (!string.IsNullOrWhiteSpace(updateInfo.ReleasePageUrl))
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(updateInfo.ReleasePageUrl));
                }
                return;
            }

            UpdateStatusText = $"Downloading v{updateInfo.LatestVersion}...";
            var progress = new Progress<double>(pct =>
            {
                UpdateStatusText = $"Downloading v{updateInfo.LatestVersion}... {pct:0}%";
            });

            string installerPath = await _updateService.DownloadInstallerAsync(updateInfo, progress);
            UpdateStatusText = "Launching installer...";
            AppUpdateService.LaunchInstallerAndExit(installerPath, silent: false);
        }
        catch (Exception ex)
        {
            UpdateStatusText = "Could not check for updates";
            await ShowMessageDialogAsync(
                "Update Check Failed",
                $"Unable to check or download updates right now:\n{ex.Message}");
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private async Task ScanLaunchersAsync()
    {
        try
        {
            var detectedLaunchers = await Task.Run(() => LauncherScanner.ScanInstalledLaunchers());
            await _launcherService.SaveLaunchersAsync(detectedLaunchers);

            if (App.MainWindow is MainWindow mainWindow)
            {
                mainWindow.SyncLauncherSidebarItems();
            }

            await ShowMessageDialogAsync(
                "Launcher Scan Complete",
                $"Found and pinned {detectedLaunchers.Count} installed game launcher(s) to the sidebar.");
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(
                "Scan Failed",
                $"An error occurred while scanning launchers:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ExportPlaytimeAsync()
    {
        try
        {
            if (App.MainWindow is not Window mainWindow)
            {
                return;
            }

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"noxygen-playtime-{DateTime.Today:yyyy-MM-dd}"
            };
            picker.FileTypeChoices.Add("JSON Backup", new List<string> { ".json" });

            IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file == null) return;

            string json = await _playtimeTrackerService.ExportSessionsJsonAsync();
            await File.WriteAllTextAsync(file.Path, json);

            await ShowMessageDialogAsync(
                "Export Complete",
                $"Your playtime history has been exported to:\n{file.Name}");
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(
                "Export Failed",
                $"Could not export playtime data:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportPlaytimeAsync()
    {
        try
        {
            if (App.MainWindow is not Window mainWindow)
            {
                return;
            }

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file == null) return;

            string json = await File.ReadAllTextAsync(file.Path);
            var (importedCount, totalCount) = await _playtimeTrackerService.ImportSessionsJsonAsync(json, mergeWithExisting: true);

            await ShowMessageDialogAsync(
                "Import Complete",
                $"Added {importedCount} new play session(s) from {file.Name}.\nTotal recorded sessions: {totalCount}.");
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(
                "Import Failed",
                $"Could not import playtime data:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ExportLibraryAsync()
    {
        try
        {
            if (App.MainWindow is not Window mainWindow)
            {
                return;
            }

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"noxygen-library-{DateTime.Today:yyyy-MM-dd}"
            };
            picker.FileTypeChoices.Add("JSON Backup", new List<string> { ".json" });

            IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file == null) return;

            var games = await _gameDataService.LoadGamesAsync() ?? new List<Game>();

            var exportableGames = games
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
                .Select(g => new Game
                {
                    Title = g.Title,
                    InstallPath = g.InstallPath,
                    ExecutablePath = g.ExecutablePath,
                    SteamId = g.SteamId,
                    InstalledSizeGb = g.InstalledSizeGb,
                    Launcher = g.Launcher,
                    Company = g.Company,
                    Genre = g.Genre,
                    Description = g.Description,
                    IsPinned = g.IsPinned,
                    RunAsAdmin = g.RunAsAdmin,
                    CoverArtUrl = string.Empty,
                    BackgroundUrl = string.Empty,
                    IconUrl = string.Empty
                })
                .ToList();

            string json = JsonSerializer.Serialize(exportableGames, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(file.Path, json);

            await ShowMessageDialogAsync(
                "Library Export Complete",
                $"Exported {exportableGames.Count} game(s) to:\n{file.Name}");
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(
                "Export Failed",
                $"Could not export game library:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportLibraryAsync()
    {
        try
        {
            if (App.MainWindow is not Window mainWindow)
            {
                return;
            }

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file == null) return;

            string json = await File.ReadAllTextAsync(file.Path);
            var importedGames = JsonSerializer.Deserialize<List<Game>>(json) ?? new List<Game>();
            var validImported = importedGames
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
                .ToList();

            if (validImported.Count == 0)
            {
                await ShowMessageDialogAsync(
                    "Nothing to Import",
                    $"No valid game entries were found in {file.Name}.");
                return;
            }

            var existingGames = await _gameDataService.LoadGamesAsync() ?? new List<Game>();
            var gamesToRemove = new List<Game>();
            var newlyAddedOrUpdated = new List<Game>();

            foreach (var imported in validImported)
            {
                string preservedGenre = imported.Genre ?? string.Empty;

                imported.CoverArtUrl = string.Empty;
                imported.BackgroundUrl = string.Empty;
                imported.IconUrl = string.Empty;

                if (!string.IsNullOrWhiteSpace(imported.ExecutablePath) &&
                    !File.Exists(imported.ExecutablePath))
                {
                    if (App.MainWindow?.Content is FrameworkElement root && root.XamlRoot != null)
                    {
                        var dialog = new ContentDialog
                        {
                            Title = "Game Executable Not Found",
                            Content = $"The executable for \"{imported.Title}\" could not be found:\n\n{imported.ExecutablePath}\n\nWould you like to locate the .exe file or remove this game from Noxygen?",
                            PrimaryButtonText = "Locate .exe",
                            SecondaryButtonText = "Remove",
                            CloseButtonText = "Skip",
                            DefaultButton = ContentDialogButton.Primary,
                            XamlRoot = root.XamlRoot
                        };

                        var decision = await dialog.ShowAsync();

                        if (decision == ContentDialogResult.Primary)
                        {
                            string? newExePath = await PickExecutablePathAsync(mainWindow);
                            if (!string.IsNullOrWhiteSpace(newExePath) && File.Exists(newExePath))
                            {
                                imported.ExecutablePath = newExePath;

                                string? exeDir = Path.GetDirectoryName(newExePath);
                                if (!string.IsNullOrWhiteSpace(exeDir) && Directory.Exists(exeDir))
                                {
                                    imported.InstallPath = exeDir;
                                    imported.InstalledSizeGb = await Task.Run(() => CalculateDirectorySizeGb(exeDir));
                                }
                            }
                        }
                        else if (decision == ContentDialogResult.Secondary)
                        {
                            gamesToRemove.Add(imported);
                            continue;
                        }
                    }
                }

                try
                {
                    await _steamMetadataService.FetchMetadataForGameAsync(imported);
                }
                catch (Exception metaEx)
                {
                    System.Diagnostics.Debug.WriteLine($"[Import SteamMetadata] Failed for '{imported.Title}': {metaEx.Message}");
                }

                if (string.IsNullOrWhiteSpace(imported.Genre) && !string.IsNullOrWhiteSpace(preservedGenre))
                {
                    imported.Genre = preservedGenre;
                }

                newlyAddedOrUpdated.Add(imported);
            }

            var mergedGames = existingGames
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
                .ToList();

            foreach (var removed in gamesToRemove)
            {
                mergedGames.RemoveAll(g =>
                    string.Equals(g.Title, removed.Title, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(g.Launcher, removed.Launcher, StringComparison.OrdinalIgnoreCase));
            }

            int addedCount = 0;
            foreach (var item in newlyAddedOrUpdated)
            {
                var existing = mergedGames.FirstOrDefault(g =>
                    string.Equals(g.Title, item.Title, StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                {
                    existing.InstallPath = !string.IsNullOrWhiteSpace(item.InstallPath) ? item.InstallPath : existing.InstallPath;
                    existing.ExecutablePath = !string.IsNullOrWhiteSpace(item.ExecutablePath) ? item.ExecutablePath : existing.ExecutablePath;
                    existing.SteamId = !string.IsNullOrWhiteSpace(item.SteamId) ? item.SteamId : existing.SteamId;
                    if (item.InstalledSizeGb > 0) existing.InstalledSizeGb = item.InstalledSizeGb;
                    if (!string.IsNullOrWhiteSpace(item.Launcher)) existing.Launcher = item.Launcher;
                    if (!string.IsNullOrWhiteSpace(item.Company)) existing.Company = item.Company;
                    if (!string.IsNullOrWhiteSpace(item.Genre)) existing.Genre = item.Genre;
                    if (!string.IsNullOrWhiteSpace(item.Description)) existing.Description = item.Description;
                    if (!string.IsNullOrWhiteSpace(item.CoverArtUrl)) existing.CoverArtUrl = item.CoverArtUrl;
                    if (!string.IsNullOrWhiteSpace(item.BackgroundUrl)) existing.BackgroundUrl = item.BackgroundUrl;
                    if (!string.IsNullOrWhiteSpace(item.IconUrl)) existing.IconUrl = item.IconUrl;
                }
                else
                {
                    mergedGames.Add(item);
                    addedCount++;
                }
            }

            await _gameDataService.SaveGamesAsync(mergedGames, allowMassDrop: true);

            if (App.MainWindow is MainWindow mw)
            {
                mw.RefreshGlobalGamesCache();
            }

            await LibraryViewModel.InvokeGamesCacheUpdatedAsync();

            await ShowMessageDialogAsync(
                "Library Import Complete",
                $"Imported {newlyAddedOrUpdated.Count} game(s) ({addedCount} new) from {file.Name}.\nTotal games in library: {mergedGames.Count}.");
        }
        catch (Exception ex)
        {
            await ShowMessageDialogAsync(
                "Import Failed",
                $"Could not import game library:\n{ex.Message}");
        }
    }

    private static async Task<string?> PickExecutablePathAsync(Window mainWindow)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };
        picker.FileTypeFilter.Add(".exe");

        IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);
        InitializeWithWindow.Initialize(picker, hwnd);

        StorageFile? file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private static double CalculateDirectorySizeGb(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return 0.0;

        try
        {
            var dirInfo = new DirectoryInfo(path);
            long totalBytes = 0;
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = System.IO.FileAttributes.ReparsePoint | System.IO.FileAttributes.System
            };

            foreach (var file in dirInfo.EnumerateFiles("*", options))
            {
                if (file != null)
                {
                    totalBytes += file.Length;
                }
            }

            return Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 2);
        }
        catch
        {
            return 0.0;
        }
    }

    private static async Task ShowMessageDialogAsync(string title, string content)
    {
        if (App.MainWindow?.Content is FrameworkElement root)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = "OK",
                XamlRoot = root.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }
}