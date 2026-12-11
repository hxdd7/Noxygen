using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Noxygen;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }
    public bool IsExitingApp { get; private set; }
    private bool _hasCheckedMissingExecutables;
    private bool _hasPromptedStartupUpdate;

    public App()
    {
        this.InitializeComponent();

        // Catch ALL unhandled background thread and XAML exceptions
        this.UnhandledException += async (sender, e) =>
        {
            e.Handled = true;

            Debug.WriteLine("==================================================");
            Debug.WriteLine($"[EXACT ERROR MESSAGE]: {e.Exception?.Message}");
            Debug.WriteLine($"[EXCEPTION TYPE]: {e.Exception?.GetType().FullName}");
            Debug.WriteLine($"[STACK TRACE]:\n{e.Exception?.StackTrace}");
            Debug.WriteLine("==================================================");

            if (MainWindow?.Content is FrameworkElement root)
            {
                var dialog = new ContentDialog
                {
                    Title = "Crash Caught!",
                    Content = $"Error: {e.Exception?.Message}\n\nType: {e.Exception?.GetType().Name}",
                    CloseButtonText = "OK",
                    XamlRoot = root.XamlRoot
                };

                try
                {
                    await dialog.ShowAsync();
                }
                catch
                {
                    // Fallback if XamlRoot is not ready
                }
            }
        };
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        // 1. Enforce Single-Instance so clicking the taskbar or Start menu doesn't spawn duplicate windows
        var mainInstance = AppInstance.FindOrRegisterForKey("NoxygenMainInstance");
        if (!mainInstance.IsCurrent)
        {
            var activatedArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
            await mainInstance.RedirectActivationToAsync(activatedArgs);
            Process.GetCurrentProcess().Kill();
            return;
        }

        // Listen for Jump List and taskbar/Start menu activations while Noxygen is already running
        mainInstance.Activated += OnAppInstanceActivated;

        // 2. Extract Jump List arguments on cold start
        string? gameToLaunch = ExtractGameTitleFromArgs(args.Arguments)
                               ?? ExtractGameTitleFromArgs(Environment.GetCommandLineArgs());

        // 3. COLD START: If launched via Jump List while app was closed, quick-launch the game and exit without opening UI (No playtime logged)
        if (!string.IsNullOrEmpty(gameToLaunch))
        {
            await QuickLaunchGameOnlyAsync(gameToLaunch);
            Process.GetCurrentProcess().Kill();
            return;
        }

        bool startMinimized = HasMinimizedArg(args.Arguments)
                              || HasMinimizedArg(Environment.GetCommandLineArgs());

        // 4. NORMAL START: Initialize MainWindow
        MainWindow = new MainWindow();
        ApplyThemeOnStartup();

        if (startMinimized)
        {
            if (MainWindow is MainWindow mw)
            {
                mw.EnsureTrayIconInitialized();
            }

            var windowHandle = WindowNative.GetWindowHandle(MainWindow);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
            Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId)?.Hide();
        }
        else
        {
            MainWindow.Activate();
        }

        // 5. Check for moved or deleted game executables and run single startup update check
        MainWindow.DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(350);
            await CheckMissingGameExecutablesOnStartupAsync();
            _ = Task.Run(RunStartupUpdateCheckOnceAsync);
        });
    }

    private async Task RunStartupUpdateCheckOnceAsync()
    {
        try
        {
            // Small delay so initial library/UI rendering settles first
            await Task.Delay(2500);

            var updateService = new AppUpdateService();
            var updateInfo = await updateService.CheckForUpdatesOnStartupAsync(raiseEventIfAvailable: true);

            if (updateInfo == null || !updateInfo.IsUpdateAvailable || _hasPromptedStartupUpdate)
            {
                return;
            }

            _hasPromptedStartupUpdate = true;

            MainWindow?.DispatcherQueue.TryEnqueue(async () =>
            {
                await PromptUpdateAvailableAsync(updateService, updateInfo);
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Startup Update Check]: {ex.Message}");
        }
    }

    private static async Task PromptUpdateAvailableAsync(AppUpdateService updateService, AppUpdateInfo updateInfo)
    {
        try
        {
            if (MainWindow?.Content is not FrameworkElement root || root.XamlRoot == null)
            {
                return;
            }

            bool hasDirectInstaller = !string.IsNullOrWhiteSpace(updateInfo.InstallerDownloadUrl);

            var dialog = new ContentDialog
            {
                Title = $"Noxygen {updateInfo.LatestVersion} is Available",
                Content = $"You are currently on version {updateInfo.CurrentVersion}.\n\n{(hasDirectInstaller ? "Would you like to download and install the update now? Your library and playtime history will be preserved." : "Open the GitHub release page to download the latest installer?")}",
                PrimaryButtonText = hasDirectInstaller ? "Update Now" : "Open Release Page",
                CloseButtonText = "Later",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = root.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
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

            string installerPath = await updateService.DownloadInstallerAsync(updateInfo);
            AppUpdateService.LaunchInstallerAndExit(installerPath, silent: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Startup Update Prompt Error]: {ex.Message}");
        }
    }

    private async Task CheckMissingGameExecutablesOnStartupAsync()
    {
        if (_hasCheckedMissingExecutables) return;
        _hasCheckedMissingExecutables = true;

        try
        {
            if (MainWindow?.Content is not FrameworkElement root || root.XamlRoot == null)
            {
                return;
            }

            var dataService = new GameDataService();
            var games = await dataService.LoadGamesAsync() ?? new List<Game>();

            var missingGames = games
                .Where(g => g != null &&
                           !string.IsNullOrWhiteSpace(g.ExecutablePath) &&
                           !File.Exists(g.ExecutablePath))
                .ToList();

            if (missingGames.Count == 0) return;

            bool libraryModified = false;

            foreach (var game in missingGames)
            {
                if (MainWindow?.Content is not FrameworkElement currentRoot || currentRoot.XamlRoot == null)
                {
                    break;
                }

                var dialog = new ContentDialog
                {
                    Title = "Game Executable Not Found",
                    Content = $"The executable for \"{game.Title}\" could not be found:\n\n{game.ExecutablePath}\n\nWould you like to locate the .exe file or remove this game from Noxygen?",
                    PrimaryButtonText = "Locate .exe",
                    SecondaryButtonText = "Remove",
                    CloseButtonText = "Skip",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = currentRoot.XamlRoot
                };

                var decision = await dialog.ShowAsync();

                if (decision == ContentDialogResult.Primary)
                {
                    string? newExePath = await PickExecutablePathAsync();
                    if (!string.IsNullOrWhiteSpace(newExePath) && File.Exists(newExePath))
                    {
                        game.ExecutablePath = newExePath;

                        string? exeDir = Path.GetDirectoryName(newExePath);
                        if (!string.IsNullOrWhiteSpace(exeDir) && Directory.Exists(exeDir))
                        {
                            game.InstallPath = exeDir;
                            game.InstalledSizeGb = await Task.Run(() => CalculateDirectorySizeGb(exeDir));
                        }

                        libraryModified = true;
                    }
                }
                else if (decision == ContentDialogResult.Secondary)
                {
                    games.Remove(game);
                    libraryModified = true;
                }
            }

            if (libraryModified)
            {
                await dataService.SaveGamesAsync(games.Where(g => g != null).ToList());

                if (MainWindow is MainWindow mw)
                {
                    mw.RefreshGlobalGamesCache();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Missing Executable Startup Check Error]: {ex.Message}");
        }
    }

    private static async Task<string?> PickExecutablePathAsync()
    {
        if (MainWindow is not Window mainWindow)
        {
            return null;
        }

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

    private static bool HasMinimizedArg(string[] args) =>
        args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

    private static bool HasMinimizedArg(string? argString) =>
        !string.IsNullOrWhiteSpace(argString) &&
        argString.Contains("--minimized", StringComparison.OrdinalIgnoreCase);

    private void OnAppInstanceActivated(object? sender, AppActivationArguments e)
    {
        if (e.Kind == ExtendedActivationKind.Launch && e.Data is ILaunchActivatedEventArgs launchArgs)
        {
            string? gameTitle = ExtractGameTitleFromArgs(launchArgs.Arguments);
            if (!string.IsNullOrEmpty(gameTitle))
            {
                // WARM START via Jump List: Launch game, optionally hide if enabled, and restore when game closes
                MainWindow?.DispatcherQueue.TryEnqueue(async () =>
                {
                    await LaunchGameWhenAppIsOpenAsync(gameTitle);
                });
                return;
            }
        }

        // Clicking the app again from the Start menu or taskbar while running/hidden brings the window back
        BringWindowToFront();
    }

    private string? ExtractGameTitleFromArgs(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--launch-game")
            {
                return args[i + 1].Trim('"');
            }
        }
        return null;
    }

    private string? ExtractGameTitleFromArgs(string argString)
    {
        if (string.IsNullOrWhiteSpace(argString)) return null;

        const string prefix = "--launch-game ";
        int index = argString.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            return argString.Substring(index + prefix.Length).Trim().Trim('"');
        }
        return null;
    }

    /// <summary>
    /// Used when the app was CLOSED (Cold Start). Quickly triggers the game launcher and terminates without opening UI or tracking playtime.
    /// </summary>
    private async Task QuickLaunchGameOnlyAsync(string title)
    {
        try
        {
            var dataService = new GameDataService();
            var games = dataService.LoadGamesSync();
            var game = games?.FirstOrDefault(g => string.Equals(g.Title, title, StringComparison.OrdinalIgnoreCase));

            if (game == null) return;

            Noxygen.Services.RecentGamesService.AddRecentGame(game.Title);

            string? epicAppId = IsEpicGame(game) ? ResolveEpicAppId(game) : null;

            if (string.Equals(game.Launcher, "Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(game.AppId))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"steam://run/{game.AppId}"));
            }
            else if (!string.IsNullOrEmpty(epicAppId))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"com.epicgames.launcher://apps/{epicAppId}?action=launch"));
            }
            else if (IsRiotGame(game))
            {
                var riotStartInfo = BuildRiotClientStartInfo(game);
                if (riotStartInfo != null)
                {
                    Process.Start(riotStartInfo);
                }
            }
            else if (IsRockstarGame(game))
            {
                var rockstarStartInfo = BuildRockstarLauncherStartInfo(game);
                if (rockstarStartInfo != null)
                {
                    Process.Start(rockstarStartInfo);
                }
            }
            else if (!string.IsNullOrWhiteSpace(game.ExecutablePath) && File.Exists(game.ExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = game.ExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(game.ExecutablePath) ?? string.Empty,
                    UseShellExecute = game.RunAsAdmin,
                    Verb = game.RunAsAdmin ? "runas" : string.Empty
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Quick Launch Error]: {ex.Message}");
        }
    }

    /// <summary>
    /// Used when the app is ALREADY OPEN (Warm Start via Jump List). Optionally hides the app if enabled, launches the game, tracks playtime, and restores the window when closed.
    /// </summary>
    private async Task LaunchGameWhenAppIsOpenAsync(string title)
    {
        string? trackedExeName = null;
        Game? game = null;
        bool markedInApp = false;

        try
        {
            var dataService = new GameDataService();
            var games = dataService.LoadGamesSync();
            game = games?.FirstOrDefault(g => string.Equals(g.Title, title, StringComparison.OrdinalIgnoreCase));

            if (game == null) return;

            Noxygen.Services.RecentGamesService.AddRecentGame(game.Title);

            var playtimeTracker = new PlaytimeTrackerService();

            Process? launchedProcess = null;
            bool isRiotLaunch = IsRiotGame(game);
            bool isRockstarLaunch = IsRockstarGame(game);
            string? epicAppId = IsEpicGame(game) ? ResolveEpicAppId(game) : null;
            bool isLauncherHandoff = isRiotLaunch || isRockstarLaunch || !string.IsNullOrEmpty(epicAppId);
            string? targetExeName = ResolveTrackedProcessName(game, isRiotLaunch, isRockstarLaunch, isLauncherHandoff);
            trackedExeName = targetExeName;

            ExternalGameWatcherService.Shared.MarkGameTrackedInApp(game, targetExeName);
            markedInApp = true;

            if (string.Equals(game.Launcher, "Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(game.AppId))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"steam://run/{game.AppId}"));
            }
            else if (!string.IsNullOrEmpty(epicAppId))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"com.epicgames.launcher://apps/{epicAppId}?action=launch"));
            }
            else if (isRiotLaunch)
            {
                var riotStartInfo = BuildRiotClientStartInfo(game);
                if (riotStartInfo == null) return;

                Process.Start(riotStartInfo);
            }
            else if (isRockstarLaunch)
            {
                var rockstarStartInfo = BuildRockstarLauncherStartInfo(game);
                if (rockstarStartInfo == null) return;

                Process.Start(rockstarStartInfo);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath)) return;

                launchedProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = game.ExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(game.ExecutablePath) ?? string.Empty,
                    UseShellExecute = game.RunAsAdmin,
                    Verb = game.RunAsAdmin ? "runas" : string.Empty
                });
            }

            if (SettingsViewModel.ShouldMinimizeOnGameLaunch())
            {
                MinimizeToTray();
            }

            if (launchedProcess != null && !isLauncherHandoff)
            {
                var sessionStartTime = DateTime.Now;
                launchedProcess.EnableRaisingEvents = true;
                var exitTcs = new TaskCompletionSource();
                launchedProcess.Exited += (s, args) => exitTcs.TrySetResult();
                await exitTcs.Task;

                var sessionEndTime = DateTime.Now;
                await playtimeTracker.LogSessionAsync(game.Title, sessionStartTime, sessionEndTime);
                RestoreWindow();
            }
            else if (!string.IsNullOrEmpty(targetExeName))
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

                // Start counting playtime only when the actual game process launches
                var activeStartTime = DateTime.Now;
                gameProc.EnableRaisingEvents = true;
                var tcs = new TaskCompletionSource();
                gameProc.Exited += (s, e) => tcs.TrySetResult();
                await tcs.Task;
                gameProc.Dispose();

                var activeEndTime = DateTime.Now;
                await playtimeTracker.LogSessionAsync(game.Title, activeStartTime, activeEndTime);
                RestoreWindow();
            }
            else if (isLauncherHandoff)
            {
                await Task.Delay(15000);
                RestoreWindow();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[JumpList Launch Error]: {ex.Message}");
        }
        finally
        {
            if (markedInApp)
            {
                ExternalGameWatcherService.Shared.UnmarkGameTrackedInApp(game, trackedExeName);
            }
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

    public void MinimizeToTray()
    {
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (MainWindow is MainWindow mainWindow)
            {
                mainWindow.EnsureTrayIconInitialized();
            }

            if (MainWindow != null)
            {
                var windowHandle = WindowNative.GetWindowHandle(MainWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
                Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId)?.Hide();
            }
        });
    }

    private void RestoreWindow()
    {
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (MainWindow != null)
            {
                var windowHandle = WindowNative.GetWindowHandle(MainWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
                Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId)?.Show();
                MainWindow.Activate();
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int SW_RESTORE = 9;

    public void BringWindowToFront()
    {
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (MainWindow is MainWindow mainWindow)
            {
                var hwnd = WindowNative.GetWindowHandle(mainWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
                var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

                appWindow?.Show();

                if (appWindow?.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                    presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
                {
                    presenter.Maximize();
                }
                else if (hwnd != IntPtr.Zero)
                {
                    ShowWindow(hwnd, SW_RESTORE);
                }

                mainWindow.Activate();

                if (hwnd != IntPtr.Zero)
                {
                    SetForegroundWindow(hwnd);
                }
            }
        });
    }

    public void ExitAppCompletely()
    {
        IsExitingApp = true;

        if (MainWindow is MainWindow mainWindow)
        {
            mainWindow.DisposeTrayIcon();
        }

        try
        {
            Exit();
        }
        catch
        {
            // Fallback for WinUI 3 non-UI/hidden thread termination
        }

        Process.GetCurrentProcess().Kill();
    }

    private void ApplyThemeOnStartup()
    {
        try
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Noxygen",
                "settings.json");

            if (!File.Exists(settingsPath))
            {
                return;
            }

            var json = File.ReadAllText(settingsPath);
            var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("AppSelectedTheme", out var themeProp) &&
                themeProp.ValueKind == System.Text.Json.JsonValueKind.Number &&
                themeProp.TryGetInt32(out int themeIndex))
            {
                if (MainWindow?.Content is FrameworkElement rootElement)
                {
                    rootElement.RequestedTheme = themeIndex switch
                    {
                        1 => ElementTheme.Light,
                        2 => ElementTheme.Dark,
                        _ => ElementTheme.Default
                    };
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Theme Startup] {ex.Message}");
        }
    }
}