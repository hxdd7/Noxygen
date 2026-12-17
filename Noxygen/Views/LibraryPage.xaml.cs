using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using WinRT.Interop;

namespace Noxygen.Views;

public sealed partial class LibraryPage : Page
{
    private const double CardGap = 16.0;
    private const double MinCardWidth = 310.0;
    private const double ScrollbarGutter = 12.0;
    private const int MaxColumns = 4;

    private double _currentSlotWidth = 376.0;

    public LibraryViewModel ViewModel { get; } = new();

    public LibraryPage()
    {
        this.InitializeComponent();
        this.DataContext = ViewModel;
        this.Loaded += LibraryPage_Loaded;
        this.Unloaded += LibraryPage_Unloaded;
    }

    private void LibraryPage_Loaded(object sender, RoutedEventArgs e)
    {
        LibraryViewModel.GamesCacheUpdated -= OnGamesCacheUpdatedAsync;
        LibraryViewModel.GamesCacheUpdated += OnGamesCacheUpdatedAsync;
    }

    private void LibraryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        LibraryViewModel.GamesCacheUpdated -= OnGamesCacheUpdatedAsync;
    }

    private Task OnGamesCacheUpdatedAsync()
    {
        if (DispatcherQueue == null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource();
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await RefreshFromCacheAsync();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    public async Task RefreshFromCacheAsync()
    {
        await ViewModel.InitializeAsync();
        UpdateCardWidths(GetAvailableGridWidth());
    }

    public void ApplyGenreFilterFromSearch(string? genreQuery)
    {
        string term = string.IsNullOrWhiteSpace(genreQuery)
            ? string.Empty
            : genreQuery.Trim().TrimStart('#').Trim();

        ViewModel.SetGenreFilter(term);
        UpdateCardWidths(GetAvailableGridWidth());
    }

    public void ApplyLauncherFilterFromSearch(string? launcherQuery)
    {
        string term = string.IsNullOrWhiteSpace(launcherQuery)
            ? string.Empty
            : launcherQuery.Trim().TrimStart('@').Trim();

        ViewModel.SetLauncherFilter(term);
        UpdateCardWidths(GetAvailableGridWidth());
    }

    public void ApplySearchFilterFromSearch(string? searchQuery)
    {
        string term = string.IsNullOrWhiteSpace(searchQuery)
            ? string.Empty
            : (searchQuery.StartsWith("search:", StringComparison.OrdinalIgnoreCase)
                ? searchQuery.Substring("search:".Length).Trim()
                : searchQuery.Trim());

        ViewModel.SetSearchFilter(term);
        UpdateCardWidths(GetAvailableGridWidth());
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        string? genreParam = null;
        string? launcherParam = null;
        string? searchParam = null;

        if (e.Parameter is string strParam)
        {
            string trimmed = strParam.Trim();
            if (trimmed.StartsWith("#"))
            {
                genreParam = trimmed;
            }
            else if (trimmed.StartsWith("@"))
            {
                launcherParam = trimmed;
            }
            else if (trimmed.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
            {
                searchParam = trimmed.Substring("search:".Length).Trim();
            }
        }

        ViewModel.SetGenreFilter(genreParam?.TrimStart('#').Trim());
        ViewModel.SetLauncherFilter(launcherParam?.TrimStart('@').Trim());
        ViewModel.SetSearchFilter(searchParam);
        await RefreshFromCacheAsync();
    }

    private void GamesGridView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
        {
            UpdateCardWidths(GetAvailableGridWidth(e.NewSize.Width));
        }
    }

    private void GamesGridView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is GridViewItem item)
        {
            ApplySlotWidth(item);
        }
    }

    private double GetAvailableGridWidth(double fallbackWidth = 0)
    {
        if (GamesGridView != null)
        {
            var scrollViewer = FindChild<ScrollViewer>(GamesGridView);
            if (scrollViewer != null && scrollViewer.ViewportWidth > 0)
            {
                return Math.Max(200.0, scrollViewer.ViewportWidth);
            }

            if (GamesGridView.ActualWidth > 0)
            {
                return Math.Max(200.0, GamesGridView.ActualWidth - ScrollbarGutter);
            }
        }

        return Math.Max(200.0, fallbackWidth - ScrollbarGutter);
    }

    private void UpdateCardWidths(double usableWidth)
    {
        if (usableWidth <= 0 || GamesGridView == null) return;

        int columns = (int)Math.Floor((usableWidth + CardGap) / (MinCardWidth + CardGap));
        columns = Math.Clamp(columns, 1, MaxColumns);

        double slotWidth = Math.Floor(usableWidth / columns);
        double cardWidth = Math.Max(MinCardWidth - CardGap, slotWidth - CardGap);
        slotWidth = cardWidth + CardGap;

        if (Math.Abs(cardWidth - _currentSlotWidth) < 0.5) return;
        _currentSlotWidth = cardWidth;

        if (GamesGridView.ItemsPanelRoot is ItemsWrapGrid wrapGrid)
        {
            wrapGrid.ItemWidth = slotWidth;
        }

        for (int i = 0; i < GamesGridView.Items.Count; i++)
        {
            if (GamesGridView.ContainerFromIndex(i) is GridViewItem container)
            {
                ApplySlotWidth(container);
            }
        }
    }

    private void ApplySlotWidth(GridViewItem container)
    {
        container.Width = _currentSlotWidth;

        if (container.ContentTemplateRoot is FrameworkElement root)
        {
            root.ClearValue(FrameworkElement.WidthProperty);
            root.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild)
            {
                return typedChild;
            }

            var nested = FindChild<T>(child);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    private async void ContextEditGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is Game game)
        {
            await ViewModel.EditGameCommand.ExecuteAsync(game);
        }
    }

    private async void ContextDeleteGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is Game game)
        {
            await ViewModel.DeleteGameCommand.ExecuteAsync(game);
        }
    }

    private async void ContextToggleRunAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is Game game)
        {
            await ViewModel.ToggleRunAsAdminAsync(game);
        }
    }

    public async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button playButton || playButton.DataContext is not Game game)
        {
            return;
        }

        var mainWindow = App.MainWindow as MainWindow;
        bool markedInApp = false;

        try
        {
            Noxygen.Services.RecentGamesService.AddRecentGame(game.Title);

            var playtimeTracker = new PlaytimeTrackerService();

            Process? launchedProcess = null;
            bool isRiotLaunch = IsRiotGame(game);
            bool isRockstarLaunch = IsRockstarGame(game);
            bool isUbisoftLaunch = IsUbisoftGame(game);
            string? epicAppId = IsEpicGame(game) ? ResolveEpicAppId(game) : null;
            string? ubisoftAppId = isUbisoftLaunch ? ResolveUbisoftAppId(game) : null;
            bool isLauncherHandoff = isRiotLaunch || isRockstarLaunch || !string.IsNullOrEmpty(epicAppId) || !string.IsNullOrEmpty(ubisoftAppId);
            string? targetExeName = ResolveTrackedProcessName(game, isRiotLaunch, isRockstarLaunch, isLauncherHandoff);

            mainWindow?.SetGameTrackedInApp(game, true);
            markedInApp = true;

            if (string.Equals(game.Launcher, "Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(game.AppId))
            {
                var uri = new Uri($"steam://run/{game.AppId}");
                await Windows.System.Launcher.LaunchUriAsync(uri);
            }
            else if (!string.IsNullOrEmpty(epicAppId))
            {
                var uri = new Uri($"com.epicgames.launcher://apps/{epicAppId}?action=launch");
                await Windows.System.Launcher.LaunchUriAsync(uri);
            }
            else if (!string.IsNullOrEmpty(ubisoftAppId))
            {
                var uri = new Uri($"uplay://launch/{ubisoftAppId}/0");
                await Windows.System.Launcher.LaunchUriAsync(uri);
            }
            else if (isUbisoftLaunch)
            {
                var ubiStartInfo = BuildUbisoftConnectStartInfo(game);
                if (ubiStartInfo == null)
                {
                    await ShowErrorDialogAsync("Ubisoft Connect Not Found", "Could not locate UbisoftConnect.exe to launch this game.");
                    return;
                }

                Process.Start(ubiStartInfo);
            }
            else if (isRiotLaunch)
            {
                var riotStartInfo = BuildRiotClientStartInfo(game);
                if (riotStartInfo == null)
                {
                    await ShowErrorDialogAsync("Riot Client Not Found", "Could not locate RiotClientServices.exe to launch this game.");
                    return;
                }

                Process.Start(riotStartInfo);
            }
            else if (isRockstarLaunch)
            {
                var rockstarStartInfo = BuildRockstarLauncherStartInfo(game);
                if (rockstarStartInfo == null)
                {
                    await ShowErrorDialogAsync("Rockstar Games Launcher Not Found", "Could not locate Launcher.exe to launch this game.");
                    return;
                }

                Process.Start(rockstarStartInfo);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath))
                {
                    await ShowErrorDialogAsync("Executable Not Found", $"Could not locate file at:\n{game.ExecutablePath}");
                    return;
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = game.ExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(game.ExecutablePath) ?? string.Empty,
                    UseShellExecute = game.RunAsAdmin,
                    Verb = game.RunAsAdmin ? "runas" : string.Empty
                };

                launchedProcess = Process.Start(startInfo);
            }

            if (SettingsViewModel.ShouldMinimizeOnGameLaunch() && App.MainWindow != null)
            {
                var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
                Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId)?.Hide();
            }

            if (launchedProcess != null && !isLauncherHandoff)
            {
                var sessionStartTime = DateTime.Now;
                launchedProcess.EnableRaisingEvents = true;
                var tcs = new TaskCompletionSource();
                launchedProcess.Exited += (s, args) => tcs.TrySetResult();

                try
                {
                    await tcs.Task;
                    var sessionEndTime = DateTime.Now;
                    await playtimeTracker.LogSessionAsync(game.Title, sessionStartTime, sessionEndTime);
                }
                finally
                {
                    launchedProcess.Dispose();
                    RestoreWindow();
                }
            }
            else if (!string.IsNullOrEmpty(targetExeName))
            {
                await Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(isLauncherHandoff ? 8000 : 4000);

                        Process? gameProc = null;
                        while (true)
                        {
                            var procs = Process.GetProcessesByName(targetExeName);
                            if (procs.Length > 0)
                            {
                                gameProc = procs[0];
                                for (int i = 1; i < procs.Length; i++) procs[i].Dispose();
                                break;
                            }
                            await Task.Delay(2500);
                        }

                        using (gameProc)
                        {
                            var activeStartTime = DateTime.Now;
                            gameProc.EnableRaisingEvents = true;
                            var tcs = new TaskCompletionSource();
                            gameProc.Exited += (s, e) => tcs.TrySetResult();
                            await tcs.Task;

                            var activeEndTime = DateTime.Now;
                            await playtimeTracker.LogSessionAsync(game.Title, activeStartTime, activeEndTime);
                        }
                    }
                    finally
                    {
                        RestoreWindow();
                    }
                });
            }
            else if (isLauncherHandoff)
            {
                await Task.Delay(15000);
                RestoreWindow();
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled UAC prompt
        }
        catch (Exception ex)
        {
            await ShowErrorDialogAsync("Failed to Launch Game", ex.Message);
        }
        finally
        {
            if (markedInApp)
            {
                mainWindow?.SetGameTrackedInApp(game, false);
            }
        }
    }

    private static bool IsEpicGame(Game game) =>
        !string.IsNullOrWhiteSpace(game.Launcher) &&
        game.Launcher.StartsWith("Epic", StringComparison.OrdinalIgnoreCase);

    private static bool IsUbisoftGame(Game game)
    {
        if (!string.IsNullOrWhiteSpace(game.Launcher) &&
            game.Launcher.StartsWith("Ubisoft", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(game.ExecutablePath) &&
            (game.ExecutablePath.StartsWith("uplay://", StringComparison.OrdinalIgnoreCase) ||
             game.ExecutablePath.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(game.InstallPath) &&
               game.InstallPath.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveUbisoftAppId(Game game)
    {
        if (!string.IsNullOrWhiteSpace(game.AppId))
        {
            string raw = game.AppId.Trim();
            var match = Regex.Match(raw, @"uplay://launch/(\d+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : raw;
        }

        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            var match = Regex.Match(game.ExecutablePath.Trim(), @"uplay://launch/(\d+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                game.AppId = match.Groups[1].Value;
                return game.AppId;
            }
        }

        return null;
    }

    private static ProcessStartInfo? BuildUbisoftConnectStartInfo(Game game)
    {
        var launchers = LauncherScanner.ScanInstalledLaunchers();
        var ubiLauncher = launchers.FirstOrDefault(l =>
            l != null &&
            (l.Name?.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) == true ||
             l.ExecutablePath?.EndsWith("UbisoftConnect.exe", StringComparison.OrdinalIgnoreCase) == true));

        if (string.IsNullOrWhiteSpace(ubiLauncher?.ExecutablePath) || !File.Exists(ubiLauncher.ExecutablePath))
        {
            return null;
        }

        return new ProcessStartInfo
        {
            FileName = ubiLauncher.ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(ubiLauncher.ExecutablePath) ?? string.Empty,
            UseShellExecute = true
        };
    }

    private static bool IsRockstarGame(Game game)
    {
        if (!string.IsNullOrWhiteSpace(game.Launcher) &&
            game.Launcher.StartsWith("Rockstar", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string exeName = !string.IsNullOrWhiteSpace(game.ExecutablePath)
            ? Path.GetFileNameWithoutExtension(game.ExecutablePath)
            : string.Empty;

        return exeName.StartsWith("PlayGTA", StringComparison.OrdinalIgnoreCase) ||
               exeName.StartsWith("GTAVLauncher", StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(game.ExecutablePath) &&
                game.ExecutablePath.Contains("Rockstar Games", StringComparison.OrdinalIgnoreCase));
    }

    private static ProcessStartInfo? BuildRockstarLauncherStartInfo(Game game)
    {
        string? launcherPath = null;

        try
        {
            var launcherService = new LauncherDataService();
            var launchers = launcherService.LoadLaunchersSync();
            var rockstarLauncher = launchers?.FirstOrDefault(l =>
                l != null &&
                (l.Name?.Contains("Rockstar", StringComparison.OrdinalIgnoreCase) == true ||
                 l.ExecutablePath?.Contains("Rockstar Games\\Launcher", StringComparison.OrdinalIgnoreCase) == true));

            if (!string.IsNullOrWhiteSpace(rockstarLauncher?.ExecutablePath) && File.Exists(rockstarLauncher.ExecutablePath))
            {
                launcherPath = rockstarLauncher.ExecutablePath;
            }
        }
        catch
        {
            // Fall through to standard paths
        }

        if (string.IsNullOrWhiteSpace(launcherPath))
        {
            string programFilesCandidate = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Rockstar Games", "Launcher", "Launcher.exe");

            if (File.Exists(programFilesCandidate))
            {
                launcherPath = programFilesCandidate;
            }
            else if (File.Exists(@"C:\Program Files (x86)\Rockstar Games\Launcher\Launcher.exe"))
            {
                launcherPath = @"C:\Program Files (x86)\Rockstar Games\Launcher\Launcher.exe";
            }
        }

        if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
        {
            return null;
        }

        return new ProcessStartInfo
        {
            FileName = launcherPath,
            WorkingDirectory = Path.GetDirectoryName(launcherPath) ?? string.Empty,
            UseShellExecute = true
        };
    }

    private static string? ResolveEpicAppId(Game game)
    {
        if (!string.IsNullOrWhiteSpace(game.AppId))
        {
            return game.AppId.Trim();
        }

        string epicManifestDir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        if (!Directory.Exists(epicManifestDir))
        {
            return null;
        }

        foreach (var manifestFile in Directory.GetFiles(epicManifestDir, "*.item"))
        {
            try
            {
                var json = File.ReadAllText(manifestFile);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string appName = root.TryGetProperty("AppName", out var appProp) ? appProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(appName)) continue;

                string installLocation = root.TryGetProperty("InstallLocation", out var locProp) ? locProp.GetString() ?? "" : "";
                string displayName = root.TryGetProperty("DisplayName", out var nameProp) ? nameProp.GetString() ?? "" : "";

                bool matchesPath = !string.IsNullOrWhiteSpace(game.InstallPath) &&
                                   !string.IsNullOrWhiteSpace(installLocation) &&
                                   string.Equals(Path.GetFullPath(game.InstallPath).TrimEnd('\\'),
                                                 Path.GetFullPath(installLocation).TrimEnd('\\'),
                                                 StringComparison.OrdinalIgnoreCase);

                bool matchesTitle = !string.IsNullOrWhiteSpace(game.Title) &&
                                    !string.IsNullOrWhiteSpace(displayName) &&
                                    string.Equals(game.Title.Trim(), displayName.Trim(), StringComparison.OrdinalIgnoreCase);

                if (matchesPath || matchesTitle)
                {
                    game.AppId = appName;
                    return appName;
                }
            }
            catch
            {
                // Ignore malformed manifest files
            }
        }

        return null;
    }

    private static string? ResolveTrackedProcessName(Game game, bool isRiotLaunch, bool isRockstarLaunch, bool isLauncherHandoff)
    {
        if (isRiotLaunch)
        {
            string combined = $"{game.Title} {game.ExecutablePath} {game.AppId}";
            if (combined.Contains("valorant", StringComparison.OrdinalIgnoreCase))
            {
                return "VALORANT-Win64-Shipping";
            }
            if (combined.Contains("league", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("lol", StringComparison.OrdinalIgnoreCase))
            {
                return "League of Legends";
            }
        }

        if (isRockstarLaunch)
        {
            string combined = $"{game.Title} {game.ExecutablePath} {game.InstallPath}";
            if (combined.Contains("GTA", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("GTAV", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath))
                {
                    if (File.Exists(Path.Combine(game.InstallPath, "GTA5_Enhanced.exe")))
                        return "GTA5_Enhanced";
                    if (File.Exists(Path.Combine(game.InstallPath, "GTA5.exe")))
                        return "GTA5";
                }

                return Process.GetProcessesByName("GTA5_Enhanced").Length > 0
                    ? "GTA5_Enhanced"
                    : "GTA5";
            }
        }

        string? exeName = !string.IsNullOrEmpty(game.ExecutablePath)
            ? Path.GetFileNameWithoutExtension(game.ExecutablePath)
            : null;

        if (isLauncherHandoff && !string.IsNullOrEmpty(exeName) &&
            (exeName.StartsWith("PlayGTA", StringComparison.OrdinalIgnoreCase) ||
             exeName.StartsWith("GTAVLauncher", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(exeName, "Launcher", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return exeName;
    }

    private static bool IsRiotGame(Game game) =>
        string.Equals(game.Launcher, "Riot", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(game.Launcher, "Riot Client", StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrWhiteSpace(game.ExecutablePath) &&
         game.ExecutablePath.Contains("Riot Games", StringComparison.OrdinalIgnoreCase) &&
         !game.ExecutablePath.EndsWith("RiotClientServices.exe", StringComparison.OrdinalIgnoreCase));

    private static ProcessStartInfo? BuildRiotClientStartInfo(Game game)
    {
        string? riotClientPath = null;

        try
        {
            var launcherService = new LauncherDataService();
            var launchers = launcherService.LoadLaunchersSync();
            var riotLauncher = launchers?.FirstOrDefault(l =>
                l != null &&
                (l.Name?.Contains("Riot", StringComparison.OrdinalIgnoreCase) == true ||
                 l.ExecutablePath?.Contains("RiotClient", StringComparison.OrdinalIgnoreCase) == true));

            if (!string.IsNullOrWhiteSpace(riotLauncher?.ExecutablePath) && File.Exists(riotLauncher.ExecutablePath))
            {
                riotClientPath = riotLauncher.ExecutablePath;
            }
        }
        catch
        {
            // Fall through to standard paths
        }

        if (string.IsNullOrWhiteSpace(riotClientPath))
        {
            string commonAppDataCandidate = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games", "RiotClientServices.exe");

            if (File.Exists(commonAppDataCandidate))
            {
                riotClientPath = commonAppDataCandidate;
            }
            else if (File.Exists(@"C:\Riot Games\RiotClient\RiotClientServices.exe"))
            {
                riotClientPath = @"C:\Riot Games\RiotClient\RiotClientServices.exe";
            }
        }

        if (string.IsNullOrWhiteSpace(riotClientPath) || !File.Exists(riotClientPath))
        {
            return null;
        }

        string combined = $"{game.Title} {game.ExecutablePath} {game.AppId}";
        string product = combined.Contains("valorant", StringComparison.OrdinalIgnoreCase)
            ? "valorant"
            : combined.Contains("league", StringComparison.OrdinalIgnoreCase) ||
              combined.Contains("lol", StringComparison.OrdinalIgnoreCase)
                ? "league_of_legends"
                : !string.IsNullOrWhiteSpace(game.AppId) ? game.AppId.Trim() : "valorant";

        return new ProcessStartInfo
        {
            FileName = riotClientPath,
            Arguments = $"--launch-product={product} --launch-patchline=live",
            UseShellExecute = true
        };
    }

    private void RestoreWindow()
    {
        App.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (App.MainWindow != null)
            {
                var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
                Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId)?.Show();
                App.MainWindow.Activate();
            }
        });
    }

    private async System.Threading.Tasks.Task ShowErrorDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = this.XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style
        };

        await dialog.ShowAsync();
    }

    private void GameCard_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is Game selectedGame)
        {
            NavigateToDetails(selectedGame);
        }
    }

    private void ViewDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is Game selectedGame)
        {
            NavigateToDetails(selectedGame);
        }
    }

    private void NavigateToDetails(Game game)
    {
        if (game == null) return;

        Frame.Navigate(typeof(GameDetailsPage), game);
    }

    private void GamesGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Game selectedGame)
        {
            NavigateToDetails(selectedGame);
        }
    }

    private async void ContextPinGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is Game game)
        {
            await ViewModel.TogglePinGameCommand.ExecuteAsync(game);
        }
    }
}