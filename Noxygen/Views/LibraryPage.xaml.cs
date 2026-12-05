using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Noxygen.Models;
using Noxygen.ViewModels;
using Noxygen.Services;
using System;
using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Noxygen.Views;

public sealed partial class LibraryPage : Page
{
    private const double CardGap = 16.0;
    private const double MinCardWidth = 310.0;
    private const double ScrollbarGutter = 12.0;
    private const int MaxColumns = 4;

    private double _currentSlotWidth = 0;

    public LibraryViewModel ViewModel { get; } = new();

    public LibraryPage()
    {
        this.InitializeComponent();
        this.DataContext = ViewModel;
        this.Loaded += LibraryPage_Loaded;
        this.Unloaded += LibraryPage_Unloaded;
        this.LayoutUpdated += LibraryPage_LayoutUpdated;
    }

    private void LibraryPage_Loaded(object sender, RoutedEventArgs e)
    {
        LibraryViewModel.GamesCacheUpdated -= OnGamesCacheUpdatedAsync;
        LibraryViewModel.GamesCacheUpdated += OnGamesCacheUpdatedAsync;

        if (GamesGridView.ActualWidth > 0)
        {
            UpdateCardWidths(GamesGridView.ActualWidth - (GamesGridView.Padding.Left + GamesGridView.Padding.Right) - ScrollbarGutter);
        }
    }

    private void LibraryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        LibraryViewModel.GamesCacheUpdated -= OnGamesCacheUpdatedAsync;
    }

    private void LibraryPage_LayoutUpdated(object? sender, object e)
    {
        if (GamesGridView != null && GamesGridView.ActualWidth > 0 && _currentSlotWidth
<= 0)
        {
            UpdateCardWidths(GamesGridView.ActualWidth - (GamesGridView.Padding.Left + GamesGridView.Padding.Right) - ScrollbarGutter);
        }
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

        if (DispatcherQueue != null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (GamesGridView.ActualWidth > 0)
                {
                    UpdateCardWidths(GamesGridView.ActualWidth - (GamesGridView.Padding.Left + GamesGridView.Padding.Right) - ScrollbarGutter);
                }
            });
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await RefreshFromCacheAsync();
    }

    private void GamesGridView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
        {
            double innerWidth = e.NewSize.Width - (GamesGridView.Padding.Left + GamesGridView.Padding.Right) - ScrollbarGutter;
            UpdateCardWidths(innerWidth);
        }
    }

    private void GamesGridView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is GridViewItem item)
        {
            ApplySlotWidth(item);
        }
    }

    private void UpdateCardWidths(double gridWidth)
    {
        if (gridWidth <= 0 || GamesGridView == null) return;

        double horizontalPadding = GamesGridView.Padding.Left + GamesGridView.Padding.Right;
        double usableWidth = Math.Max(MinCardWidth, gridWidth - horizontalPadding);

        int columns = (int)Math.Floor((usableWidth + CardGap) / (MinCardWidth + CardGap));
        columns = Math.Clamp(columns, 1, MaxColumns);

        double cardWidth = Math.Floor((usableWidth - (CardGap * (columns - 1))) / columns);
        cardWidth = Math.Max(MinCardWidth, cardWidth);
        double slotWidth = cardWidth + CardGap;

        _currentSlotWidth = slotWidth;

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
        if (_currentSlotWidth <= CardGap) return;

        container.Width = _currentSlotWidth - CardGap;

        if (container.ContentTemplateRoot is FrameworkElement root)
        {
            root.ClearValue(FrameworkElement.WidthProperty);
            root.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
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

        try
        {
            Noxygen.Services.RecentGamesService.AddRecentGame(game.Title);

            var playtimeTracker = new PlaytimeTrackerService();

            Process? launchedProcess = null;
            bool isRiotLaunch = IsRiotGame(game);
            bool isRockstarLaunch = IsRockstarGame(game);
            string? epicAppId = IsEpicGame(game) ? ResolveEpicAppId(game) : null;
            bool isLauncherHandoff = isRiotLaunch || isRockstarLaunch || !string.IsNullOrEmpty(epicAppId);
            string? targetExeName = ResolveTrackedProcessName(game, isRiotLaunch, isRockstarLaunch, isLauncherHandoff);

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
                    UseShellExecute = game.RunAsAdmin || isRockstarLaunch,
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
                launchedProcess.Exited += async (s, args) =>
                {
                    var sessionEndTime = DateTime.Now;
                    await playtimeTracker.LogSessionAsync(game.Title, sessionStartTime, sessionEndTime);
                    RestoreWindow();
                };
            }
            else if (!string.IsNullOrEmpty(targetExeName))
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(isLauncherHandoff ? 8000 : 4000);

                    Process? gameProc = null;
                    while (true)
                    {
                        var procs = Process.GetProcessesByName(targetExeName);
                        if (procs.Length > 0)
                        {
                            gameProc = procs[0];
                            break;
                        }
                        await Task.Delay(2500);
                    }

                    // Start counting playtime only when the actual game process launches
                    var activeStartTime = DateTime.Now;

                    gameProc.EnableRaisingEvents = true;
                    var tcs = new TaskCompletionSource();
                    gameProc.Exited += (s, e) => tcs.SetResult();
                    await tcs.Task;

                    var activeEndTime = DateTime.Now;
                    await playtimeTracker.LogSessionAsync(game.Title, activeStartTime, activeEndTime);
                    RestoreWindow();
                });
            }
            else if (isLauncherHandoff)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(15000);
                    RestoreWindow();
                });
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
    }

    private static bool IsEpicGame(Game game) =>
        !string.IsNullOrWhiteSpace(game.Launcher) &&
        game.Launcher.StartsWith("Epic", StringComparison.OrdinalIgnoreCase);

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
