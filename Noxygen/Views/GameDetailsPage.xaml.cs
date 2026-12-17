using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI;
using WinRT.Interop;

namespace Noxygen.Views;

public sealed partial class GameDetailsPage : Page
{
    public Game? SelectedGame { get; private set; }
    public GameDetailViewModel ViewModel { get; } = new();

    private readonly GameDataService _dataService = new();
    private SpriteVisual? _heroVisual;
    private LoadedImageSurface? _heroSurface;
    private bool _isMutatingLibrary;

    public GameDetailsPage()
    {
        this.InitializeComponent();
        this.DataContext = ViewModel;

        HeroBackgroundHost.SizeChanged += (_, _) =>
        {
            if (_heroVisual != null)
            {
                _heroVisual.Size = new Vector2(
                    (float)Math.Max(1, HeroBackgroundHost.ActualWidth),
                    (float)Math.Max(1, HeroBackgroundHost.ActualHeight));
            }
        };

        DetailsScrollViewer.ViewChanged += (_, _) => UpdateHeroScrollOffset();
    }

    private void UpdateHeroScrollOffset()
    {
        if (_heroVisual == null) return;
        float scrollOffset = (float)DetailsScrollViewer.VerticalOffset;
        _heroVisual.Offset = new Vector3(0f, -scrollOffset * 0.45f, 0f);
    }

    private void SetHeroBackground(string? url)
    {
        _heroSurface?.Dispose();
        _heroSurface = null;

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out var uri))
        {
            ElementCompositionPreview.SetElementChildVisual(HeroBackgroundHost, null);
            return;
        }

        var hostVisual = ElementCompositionPreview.GetElementVisual(HeroBackgroundHost);
        var compositor = hostVisual.Compositor;

        _heroSurface = LoadedImageSurface.StartLoadFromUri(uri);
        var surfaceBrush = compositor.CreateSurfaceBrush(_heroSurface);
        surfaceBrush.Stretch = CompositionStretch.UniformToFill;
        surfaceBrush.HorizontalAlignmentRatio = 0.5f;
        surfaceBrush.VerticalAlignmentRatio = 0.0f;

        var verticalMask = compositor.CreateLinearGradientBrush();
        verticalMask.MappingMode = CompositionMappingMode.Relative;
        verticalMask.StartPoint = new Vector2(0.5f, 0.0f);
        verticalMask.EndPoint = new Vector2(0.5f, 1.0f);
        verticalMask.ColorStops.Add(compositor.CreateColorGradientStop(0.0f, Color.FromArgb(220, 255, 255, 255)));
        verticalMask.ColorStops.Add(compositor.CreateColorGradientStop(0.45f, Color.FromArgb(190, 255, 255, 255)));
        verticalMask.ColorStops.Add(compositor.CreateColorGradientStop(0.80f, Color.FromArgb(65, 255, 255, 255)));
        verticalMask.ColorStops.Add(compositor.CreateColorGradientStop(1.0f, Color.FromArgb(0, 255, 255, 255)));

        var maskBrush = compositor.CreateMaskBrush();
        maskBrush.Source = surfaceBrush;
        maskBrush.Mask = verticalMask;

        _heroVisual = compositor.CreateSpriteVisual();
        _heroVisual.Brush = maskBrush;
        _heroVisual.Size = new Vector2(
            (float)Math.Max(1, HeroBackgroundHost.ActualWidth),
            (float)Math.Max(1, HeroBackgroundHost.ActualHeight));

        ElementCompositionPreview.SetElementChildVisual(HeroBackgroundHost, _heroVisual);
        UpdateHeroScrollOffset();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is Game game)
        {
            SelectedGame = game;
            SetHeroBackground(game.BackgroundUrl);
            await ViewModel.LoadGameAsync(game);
            SyncFlyoutActionStates();
        }
    }

    public async void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not Game game)
        {
            return;
        }

        var mainWindow = App.MainWindow as MainWindow;
        bool markedInApp = false;

        try
        {
            RecentGamesService.AddRecentGame(game.Title);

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

    private async Task ShowErrorDialogAsync(string title, string message)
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

    private void SyncFlyoutActionStates()
    {
        if (SelectedGame == null) return;

        if (PinMenuItem != null)
        {
            PinMenuItem.Text = SelectedGame.IsPinned ? "Unpin from Sidebar" : "Pin to Sidebar";
        }

        if (PinMenuIcon != null)
        {
            PinMenuIcon.Glyph = SelectedGame.IsPinned ? "\uE77A" : "\uE718";
        }

        if (RunAsAdminMenuItem != null)
        {
            RunAsAdminMenuItem.Text = SelectedGame.RunAsAdmin
                ? "Disable Run as Administrator"
                : "Run as Administrator";
        }

        this.Bindings.Update();
    }

    private static bool MatchesGame(Game candidate, Game target)
    {
        if (candidate == null || target == null) return false;
        if (!string.IsNullOrWhiteSpace(candidate.ExecutablePath) &&
            !string.IsNullOrWhiteSpace(target.ExecutablePath) &&
            string.Equals(candidate.ExecutablePath.Trim(), target.ExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(candidate.Title) &&
               !string.IsNullOrWhiteSpace(target.Title) &&
               string.Equals(candidate.Title.Trim(), target.Title.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> ApplyEraseProofUpdateAsync(
        Func<List<Game>, Game?> updater,
        bool isSingleGameDelete = false)
    {
        if (SelectedGame == null || _isMutatingLibrary)
            return false;

        _isMutatingLibrary = true;
        try
        {
            var existingGames = await _dataService.LoadGamesAsync();
            if (existingGames == null || existingGames.Count == 0)
            {
                Debug.WriteLine("[LibraryGuard] Aborted mutation: loaded 0 existing games.");
                return false;
            }

            int originalCount = existingGames.Count;
            var workingCopy = existingGames.ToList();
            Game? updatedOrRemoved = updater(workingCopy);

            if (isSingleGameDelete)
            {
                if (workingCopy.Count == 0 && originalCount > 1)
                {
                    Debug.WriteLine("[LibraryGuard] Blocked delete: would wipe multi-game library.");
                    return false;
                }

                if (originalCount - workingCopy.Count > 1)
                {
                    Debug.WriteLine("[LibraryGuard] Blocked delete: more than one game removed.");
                    return false;
                }
            }
            else
            {
                if (workingCopy.Count < originalCount || workingCopy.Count == 0)
                {
                    Debug.WriteLine($"[LibraryGuard] Blocked non-delete count drop ({originalCount} -> {workingCopy.Count}).");
                    return false;
                }
            }

            bool saved = await _dataService.SaveGamesAsync(workingCopy, allowMassDrop: false);
            if (!saved)
            {
                return false;
            }

            if (updatedOrRemoved != null && !isSingleGameDelete)
            {
                SelectedGame = updatedOrRemoved;
            }

            if (App.MainWindow is MainWindow mainWindow)
            {
                mainWindow.RefreshGlobalGamesCache();
            }

            return true;
        }
        finally
        {
            _isMutatingLibrary = false;
        }
    }

    private async void PinGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame == null) return;

        bool nextPinned = !SelectedGame.IsPinned;
        bool ok = await ApplyEraseProofUpdateAsync(games =>
        {
            var match = games.FirstOrDefault(g => MatchesGame(g, SelectedGame));
            if (match == null) return null;
            match.IsPinned = nextPinned;
            SelectedGame.IsPinned = nextPinned;
            return match;
        });

        if (ok && SelectedGame != null)
        {
            SyncFlyoutActionStates();
            await ViewModel.LoadGameAsync(SelectedGame);
            SyncFlyoutActionStates();
        }
    }

    private async void ToggleRunAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame == null) return;

        bool nextAdmin = !SelectedGame.RunAsAdmin;
        bool ok = await ApplyEraseProofUpdateAsync(games =>
        {
            var match = games.FirstOrDefault(g => MatchesGame(g, SelectedGame));
            if (match == null) return null;
            match.RunAsAdmin = nextAdmin;
            SelectedGame.RunAsAdmin = nextAdmin;
            return match;
        });

        if (ok && SelectedGame != null)
        {
            SyncFlyoutActionStates();
            await ViewModel.LoadGameAsync(SelectedGame);
            SyncFlyoutActionStates();
        }
    }

    private async void EditGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame == null) return;

        var editVm = new LibraryViewModel();
        var latestFromDisk = await _dataService.LoadGamesAsync();
        foreach (var g in latestFromDisk)
        {
            editVm.DetectedGames.Add(g);
        }

        var targetInEdit = editVm.DetectedGames.FirstOrDefault(g => MatchesGame(g, SelectedGame)) ?? SelectedGame;
        await editVm.EditGameCommand.ExecuteAsync(targetInEdit);

        bool ok = await ApplyEraseProofUpdateAsync(games =>
        {
            var match = games.FirstOrDefault(g => MatchesGame(g, SelectedGame));
            if (match == null) return null;

            match.Title = targetInEdit.Title;
            match.Company = targetInEdit.Company;
            match.Genre = targetInEdit.Genre;
            match.Description = targetInEdit.Description;
            match.Launcher = targetInEdit.Launcher;
            match.AppId = targetInEdit.AppId;
            match.SteamId = targetInEdit.SteamId;
            match.ExecutablePath = targetInEdit.ExecutablePath;
            match.InstallPath = targetInEdit.InstallPath;
            match.InstalledSizeGb = targetInEdit.InstalledSizeGb;
            match.CoverArtUrl = targetInEdit.CoverArtUrl;
            match.BackgroundUrl = targetInEdit.BackgroundUrl;
            match.IconUrl = targetInEdit.IconUrl;
            match.IsPinned = targetInEdit.IsPinned;
            match.RunAsAdmin = targetInEdit.RunAsAdmin;

            return match;
        });

        if (ok && SelectedGame != null)
        {
            await ViewModel.LoadGameAsync(SelectedGame);
            SetHeroBackground(SelectedGame.BackgroundUrl);
            SyncFlyoutActionStates();
        }
    }

    private async void DeleteGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame == null) return;

        bool ok = await ApplyEraseProofUpdateAsync(games =>
        {
            var match = games.FirstOrDefault(g => MatchesGame(g, SelectedGame));
            if (match == null) return null;
            games.Remove(match);
            return match;
        }, isSingleGameDelete: true);

        if (!ok) return;

        Frame.Navigate(typeof(LibraryPage));
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame == null || string.IsNullOrWhiteSpace(SelectedGame.ExecutablePath))
            return;

        try
        {
            string? folder = Path.GetDirectoryName(SelectedGame.ExecutablePath);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open game folder: {ex.Message}");
        }
    }

    private void ToggleSessions_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleSessionHistoryLimit();
    }
}