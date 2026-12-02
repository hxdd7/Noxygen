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
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Noxygen.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private const string SelectedThemeKey = "AppSelectedTheme";
    private const string JumpListModeKey = "JumpListDisplayMode";
    private const string MinimizeOnGameLaunchKey = "MinimizeAppOnGameLaunch";
    private const string MinimizeToTrayOnCloseKey = "MinimizeAppToTrayOnClose";
    private const string StartupModeKey = "OpenOnLoginMode"; // 0 = No, 1 = Yes, 2 = Minimized
    private const string StartupTaskId = "NoxygenStartupTask";

    private readonly LauncherDataService _launcherService = new();
    private readonly PlaytimeTrackerService _playtimeTrackerService = new();
    private readonly GameDataService _gameDataService = new();
    private readonly SteamMetadataService _steamMetadataService = new();
    private bool _isInitializing;

    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private int _jumpListModeIndex;

    [ObservableProperty]
    private bool _minimizeOnGameLaunch = true;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose;

    [ObservableProperty]
    private int _startupModeIndex; // 0 = No, 1 = Yes, 2 = Minimized

    public SettingsViewModel()
    {
        _isInitializing = true;
        var localSettings = ApplicationData.Current.LocalSettings;

        if (localSettings.Values.TryGetValue(SelectedThemeKey, out var savedTheme))
        {
            _selectedThemeIndex = (int)savedTheme;
        }
        else
        {
            _selectedThemeIndex = 0;
        }

        if (localSettings.Values.TryGetValue(JumpListModeKey, out var savedJumpListMode))
        {
            _jumpListModeIndex = (int)savedJumpListMode;
        }
        else
        {
            _jumpListModeIndex = 0;
        }

        if (localSettings.Values.TryGetValue(MinimizeOnGameLaunchKey, out var savedMinimizeOnLaunch) &&
            savedMinimizeOnLaunch is bool minimizeBool)
        {
            _minimizeOnGameLaunch = minimizeBool;
        }
        else
        {
            _minimizeOnGameLaunch = true;
        }

        if (localSettings.Values.TryGetValue(MinimizeToTrayOnCloseKey, out var savedMinimizeOnClose) &&
            savedMinimizeOnClose is bool minimizeCloseBool)
        {
            _minimizeToTrayOnClose = minimizeCloseBool;
        }
        else
        {
            _minimizeToTrayOnClose = false;
        }

        if (localSettings.Values.TryGetValue(StartupModeKey, out var savedStartupMode) &&
            savedStartupMode is int startupModeVal &&
            startupModeVal is >= 0 and <= 2)
        {
            _startupModeIndex = startupModeVal;
        }
        else
        {
            _startupModeIndex = 0;
        }

        _isInitializing = false;
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        ApplicationData.Current.LocalSettings.Values[SelectedThemeKey] = value;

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

    partial void OnJumpListModeIndexChanged(int value)
    {
        ApplicationData.Current.LocalSettings.Values[JumpListModeKey] = value;

        if (App.MainWindow is MainWindow mainWindow)
        {
            mainWindow.UpdateTaskbarJumpList();
        }
    }

    partial void OnMinimizeOnGameLaunchChanged(bool value)
    {
        ApplicationData.Current.LocalSettings.Values[MinimizeOnGameLaunchKey] = value;
    }

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        ApplicationData.Current.LocalSettings.Values[MinimizeToTrayOnCloseKey] = value;
    }

    partial void OnStartupModeIndexChanged(int value)
    {
        ApplicationData.Current.LocalSettings.Values[StartupModeKey] = value;

        if (_isInitializing) return;

        _ = ApplyStartupTaskAsync(value);
    }

    private static async Task ApplyStartupTaskAsync(int mode)
    {
        try
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (task == null) return;

            if (mode == 0)
            {
                task.Disable();
            }
            else
            {
                if (task.State == StartupTaskState.DisabledByUser)
                {
                    await ShowMessageDialogAsync(
                        "Startup Disabled in Windows",
                        "Noxygen is currently disabled in Windows Startup settings. Open Task Manager > Startup apps (or Windows Settings > Apps > Startup) and enable Noxygen there.");
                    return;
                }

                if (task.State != StartupTaskState.Enabled &&
                    task.State != StartupTaskState.EnabledByPolicy)
                {
                    await task.RequestEnableAsync();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[StartupTask Error]: {ex.Message}");
        }
    }

    public static bool ShouldMinimizeOnGameLaunch()
    {
        if (ApplicationData.Current.LocalSettings.Values.TryGetValue(MinimizeOnGameLaunchKey, out var saved) &&
            saved is bool value)
        {
            return value;
        }

        return true;
    }

    public static bool ShouldMinimizeToTrayOnClose()
    {
        if (ApplicationData.Current.LocalSettings.Values.TryGetValue(MinimizeToTrayOnCloseKey, out var saved) &&
            saved is bool value)
        {
            return value;
        }

        return false;
    }

    public static int GetStartupMode()
    {
        if (ApplicationData.Current.LocalSettings.Values.TryGetValue(StartupModeKey, out var saved) &&
            saved is int value &&
            value is >= 0 and <= 2)
        {
            return value;
        }

        return 0;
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
            await FileIO.WriteTextAsync(file, json);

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

            string json = await FileIO.ReadTextAsync(file);
            var (importedCount, totalCount) = await _playtimeTrackerService.ImportSessionsJsonAsync(json, mergeWithExisting: true);

            if (App.MainWindow is MainWindow mw)
            {
                mw.UpdateTaskbarJumpList();
            }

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

            // Strip local cached image paths so metadata images are fetched fresh via Steam metadata on import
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
                    Description = g.Description,
                    IsPinned = g.IsPinned,
                    RunAsAdmin = g.RunAsAdmin,
                    CoverArtUrl = string.Empty,
                    BackgroundUrl = string.Empty,
                    IconUrl = string.Empty
                })
                .ToList();

            string json = JsonSerializer.Serialize(exportableGames, new JsonSerializerOptions { WriteIndented = true });
            await FileIO.WriteTextAsync(file, json);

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

            string json = await FileIO.ReadTextAsync(file);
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
                // Do not re-use exported image paths; fetch fresh metadata via Steam metadata service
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
                mw.UpdateTaskbarJumpList();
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
