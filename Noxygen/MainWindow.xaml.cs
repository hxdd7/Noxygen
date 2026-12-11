using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.ViewModels;
using Noxygen.Views;
using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Windows.UI.StartScreen;
using WinRT.Interop;

namespace Noxygen;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();
    private readonly GameDataService _dataService = new();
    private List<Game> _cachedGames = new();
    private readonly LauncherDataService _launcherService = new();
    private readonly PlaytimeTrackerService _playtimeTrackerService = new();
    private SystemTrayHelper? _trayHelper;
    private ExternalGameWatcherService? _externalGameWatcher;

    // Dynamic game sidebar tab
    private NavigationViewItem? _dynamicGameNavItem;

    public MainWindow()
    {
        this.InitializeComponent();
        this.Title = "Noxygen";

        ExtendsContentIntoTitleBar = true;

        SetTitleBar(AppTitleBar);
        LoadTitleBarIcon();
        RegisterCloseToTrayHandler();
        MaximizeWindow();
        RefreshGlobalGamesCache();
        EnsureTrayIconInitialized();
        SyncExternalGameWatcher();

        if (this.Content is FrameworkElement rootElement)
        {
            rootElement.Loaded += (s, e) => ApplySavedTheme(rootElement);
        }

        Closed += (_, _) =>
        {
            DisposeExternalGameWatcher();
            DisposeTrayIcon();
        };
    }

    public void SyncExternalGameWatcher()
    {
        if (!SettingsViewModel.ShouldTrackExternalGameLaunches())
        {
            _externalGameWatcher?.Stop();
            return;
        }

        if (_externalGameWatcher == null)
        {
            _externalGameWatcher = new ExternalGameWatcherService();
            _externalGameWatcher.ExternalSessionRecorded += OnExternalGameSessionRecorded;
        }

        _externalGameWatcher.Start(() => _cachedGames);
    }

    public void DisposeExternalGameWatcher()
    {
        if (_externalGameWatcher != null)
        {
            _externalGameWatcher.ExternalSessionRecorded -= OnExternalGameSessionRecorded;
            _externalGameWatcher.Dispose();
            _externalGameWatcher = null;
        }
    }

    private void OnExternalGameSessionRecorded(Game game, DateTime startUtc, DateTime endUtc)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                RecentGamesService.AddRecentGame(game.Title);
                await _playtimeTrackerService.LogSessionAsync(game.Title, startUtc, endUtc);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[External Watcher Save Error] {ex.Message}");
            }
        });
    }

    public void SetGameTrackedInApp(Game? game, bool isTracked)
    {
        if (isTracked)
            _externalGameWatcher?.MarkGameTrackedInApp(game);
        else
            _externalGameWatcher?.UnmarkGameTrackedInApp(game);
    }

    private void LoadTitleBarIcon()
    {
        try
        {
            string logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Noxygen.png");
            if (File.Exists(logoPath))
            {
                TitleBarIcon.Source = new BitmapImage(new Uri(Path.GetFullPath(logoPath)));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TitleBar Icon Error] {ex.Message}");
        }
    }

    private void RegisterCloseToTrayHandler()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow != null)
        {
            appWindow.Closing += (_, args) =>
            {
                if (Application.Current is App { IsExitingApp: false } app &&
                    SettingsViewModel.ShouldMinimizeToTrayOnClose())
                {
                    args.Cancel = true;
                    app.MinimizeToTray();
                }
            };
        }
    }

    public void EnsureTrayIconInitialized()
    {
        if (_trayHelper != null) return;

        _trayHelper = new SystemTrayHelper(
            this,
            "Noxygen",
            onOpen: () =>
            {
                if (Application.Current is App app)
                {
                    app.BringWindowToFront();
                }
            },
            onMinimizeToTray: () =>
            {
                if (Application.Current is App app)
                {
                    app.MinimizeToTray();
                }
            },
            onExit: () =>
            {
                if (Application.Current is App app)
                {
                    app.ExitAppCompletely();
                }
            });
    }

    public void DisposeTrayIcon()
    {
        _trayHelper?.Dispose();
        _trayHelper = null;
    }

    private void MaximizeWindow()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow?.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    private void TitleBarBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
    }

    private void TitleBarPaneToggleButton_Click(object sender, RoutedEventArgs e)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        TitleBarBackButton.Visibility = (ContentFrame.CanGoBack && ContentFrame.BackStackDepth > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Auto-remove dynamic tab if navigating away from GameDetailsPage
        if (e.SourcePageType == typeof(LibraryPage) || e.SourcePageType == typeof(SettingsPage))
        {
            RemoveGameDetailsTab();
        }
    }

    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        SyncLauncherSidebarItems();
        SyncPinnedSidebarItems();

        var libraryItem = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == "LibraryPage");

        if (libraryItem != null)
        {
            NavView.SelectedItem = libraryItem;
            ContentFrame.Navigate(typeof(Views.LibraryPage));
            ContentFrame.BackStack.Clear();
            TitleBarBackButton.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshGlobalGamesCache()
    {
        _cachedGames = (_dataService.LoadGamesSync() ?? new List<Game>())
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
            .ToList();

        ViewModel.RefreshPinnedGames(_cachedGames);

        if (NavView != null)
        {
            SyncPinnedSidebarItems();
        }
    }

    /// <summary>
    /// Creates and shows the dynamic navigation tab with game title and custom cover image icon.
    /// </summary>
    public void OpenGameDetailsTab(Game game)
    {
        if (game == null) return;

        // Remove existing item if present
        if (_dynamicGameNavItem != null)
        {
            NavView.MenuItems.Remove(_dynamicGameNavItem);
            _dynamicGameNavItem = null;
        }

        // Build image icon
        IconElement iconElement;
        string imagePath = !string.IsNullOrWhiteSpace(game.CoverArtUrl) ? game.CoverArtUrl : game.BackgroundUrl;

        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            iconElement = new ImageIcon
            {
                Source = new BitmapImage(new Uri(imagePath))
            };
        }
        else
        {
            iconElement = new FontIcon { Glyph = "\uE7FC" };
        }

        // Create item
        _dynamicGameNavItem = new NavigationViewItem
        {
            Content = game.Title,
            Icon = iconElement,
            Tag = game
        };

        // Add item to menu
        NavView.MenuItems.Add(_dynamicGameNavItem);

        // Set selection & Navigate
        NavView.SelectedItem = _dynamicGameNavItem;
        ContentFrame.Navigate(typeof(GameDetailsPage), game);
    }

    /// <summary>
    /// Removes the dynamic game tab from sidebar menu.
    /// </summary>
    public void RemoveGameDetailsTab()
    {
        if (_dynamicGameNavItem != null)
        {
            NavView.MenuItems.Remove(_dynamicGameNavItem);
            _dynamicGameNavItem = null;
        }
    }

    private async void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            RemoveGameDetailsTab();
            NavigateToPage(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item)
        {
            // Launch external game client and restore previous page selection
            if (item.Tag is Launcher launcher)
            {
                try
                {
                    if (!string.IsNullOrEmpty(launcher.UriScheme))
                    {
                        await Windows.System.Launcher.LaunchUriAsync(new Uri(launcher.UriScheme));
                    }
                    else if (File.Exists(launcher.ExecutablePath))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = launcher.ExecutablePath,
                            WorkingDirectory = Path.GetDirectoryName(launcher.ExecutablePath),
                            UseShellExecute = true
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to launch {launcher.Name}: {ex.Message}");
                }

                // Reset selection back to the currently active page so the launcher button doesn't stay highlighted
                if (ContentFrame.CurrentSourcePageType == typeof(SettingsPage))
                    NavView.SelectedItem = NavView.SettingsItem;
                else if (ContentFrame.CurrentSourcePageType == typeof(LibraryPage))
                    NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag?.ToString() == "LibraryPage");

                return;
            }

            // Handle both pinned games and the temporary dynamic game tab
            if (item.Tag is Game game)
            {
                if (item != _dynamicGameNavItem)
                {
                    RemoveGameDetailsTab();
                }

                ContentFrame.Navigate(typeof(GameDetailsPage), game);
                return;
            }

            Type? pageType = item.Tag?.ToString() switch
            {
                "LibraryPage" => typeof(LibraryPage),
                "StatsPage" => typeof(StatsPage),
                "SystemInfoPage" => typeof(SystemInfoPage),
                _ => null
            };

            if (pageType != null)
            {
                RemoveGameDetailsTab();
                NavigateToPage(pageType);
            }
        }
    }

    private void NavigateToPage(Type pageType)
    {
        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    #region Global Search Handlers
    private void NavSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            string query = sender.Text.Trim();

            if (string.IsNullOrWhiteSpace(query))
            {
                sender.ItemsSource = null;
                return;
            }

            if (_cachedGames.Count == 0)
            {
                RefreshGlobalGamesCache();
            }

            sender.ItemsSource = _cachedGames
                .Where(g => g.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(g => g.Title)
                .Take(8)
                .ToList();
        }
    }

    private void NavSearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string chosenTitle)
        {
            sender.Text = chosenTitle;
        }
    }

    private void NavSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.QueryText))
        {
            var matchedGame = _cachedGames.FirstOrDefault(g =>
                g.Title.Equals(args.QueryText, StringComparison.OrdinalIgnoreCase));

            if (matchedGame != null)
            {
                OpenGameDetailsTab(matchedGame);
            }
        }
    }
    #endregion

    private static string GetLocalDataFolder()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Noxygen");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static int GetIntSetting(string key, int defaultValue = 0)
    {
        try
        {
            string settingsPath = Path.Combine(GetLocalDataFolder(), "settings.json");
            if (!File.Exists(settingsPath))
            {
                return defaultValue;
            }

            string json = File.ReadAllText(settingsPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var prop) &&
                prop.ValueKind == JsonValueKind.Number &&
                prop.TryGetInt32(out int val))
            {
                return val;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings Read Error] {key}: {ex.Message}");
        }

        return defaultValue;
    }

    private void ApplySavedTheme(FrameworkElement rootElement)
    {
        int themeIndex = GetIntSetting("AppSelectedTheme", 0);
        rootElement.RequestedTheme = themeIndex switch
        {
            1 => ElementTheme.Light,
            2 => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        UpdateTitleBarTheme(rootElement.ActualTheme);
    }

    public void UpdateTitleBarTheme(ElementTheme currentTheme)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow != null && appWindow.TitleBar != null)
        {
            bool isDark = currentTheme == ElementTheme.Dark ||
                         (currentTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);

            appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

            if (isDark)
            {
                appWindow.TitleBar.ButtonForegroundColor = Colors.White;
                appWindow.TitleBar.ButtonHoverForegroundColor = Colors.White;
                appWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, 255, 255, 255);
            }
            else
            {
                appWindow.TitleBar.ButtonForegroundColor = Colors.Black;
                appWindow.TitleBar.ButtonHoverForegroundColor = Colors.Black;
                appWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, 0, 0, 0);
            }
        }
    }

    private void SyncPinnedSidebarItems()
    {
        if (PinnedGamesHeader == null) return;

        // 1. Remove old pinned game items (excluding the temporary dynamic tab)
        var oldItems = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .Where(i => i.Tag is Game && i != _dynamicGameNavItem)
            .ToList();

        foreach (var item in oldItems)
        {
            NavView.MenuItems.Remove(item);
        }

        // 2. Toggle subtitle header visibility
        PinnedGamesHeader.Visibility = ViewModel.HasPinnedGames ? Visibility.Visible : Visibility.Collapsed;

        // 3. Populate updated pinned games with their custom icons or fallback glyph
        foreach (var game in ViewModel.PinnedGames)
        {
            if (game == null) continue;

            IconElement iconElement;

            // Use IconUrl if available, otherwise fall back to the controller FontIcon
            if (!string.IsNullOrWhiteSpace(game.IconUrl))
            {
                try
                {
                    iconElement = new ImageIcon
                    {
                        Source = new BitmapImage(new Uri(game.IconUrl)),
                        Width = 20,   // Match size explicitly 
                        Height = 20
                    };
                }
                catch
                {
                    iconElement = new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
                }
            }
            else
            {
                iconElement = new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
            }

            var navItem = new NavigationViewItem
            {
                Content = game.Title,
                Tag = game,
                Icon = iconElement
            };

            // Insert right after PinnedGamesHeader so temporary dynamic tabs stay at the bottom
            int headerIndex = NavView.MenuItems.IndexOf(PinnedGamesHeader);
            if (headerIndex >= 0)
            {
                NavView.MenuItems.Insert(headerIndex + 1, navItem);
            }
            else
            {
                NavView.MenuItems.Add(navItem);
            }
        }

        // 4. Sync the Windows taskbar right-click Jump List
        UpdateTaskbarJumpList();
    }

    public async void SyncLauncherSidebarItems()
    {
        if (LaunchersHeader == null) return;

        var oldItems = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .Where(i => i.Tag is Launcher)
            .ToList();

        foreach (var item in oldItems)
        {
            NavView.MenuItems.Remove(item);
        }

        var savedLaunchers = _launcherService.LoadLaunchersSync();
        LaunchersHeader.Visibility = savedLaunchers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        int insertIndex = NavView.MenuItems.IndexOf(LaunchersHeader) + 1;
        bool updatedAnyCachedIcon = false;

        foreach (var launcher in savedLaunchers)
        {
            IconElement iconElement;
            string iconPath = launcher.IconPath;

            // Extract and cache icon from .exe if missing, stale, or still pointing at legacy bundled assets
            bool isLegacyBundledAsset = !string.IsNullOrWhiteSpace(iconPath) &&
                                        iconPath.StartsWith("ms-appx:///Assets/Launchers/", StringComparison.OrdinalIgnoreCase);

            if ((string.IsNullOrWhiteSpace(iconPath) || isLegacyBundledAsset || !File.Exists(iconPath)) &&
                !string.IsNullOrWhiteSpace(launcher.ExecutablePath) &&
                File.Exists(launcher.ExecutablePath))
            {
                string extractedPath = LauncherIconExtractor.ExtractAndCacheIcon(launcher.ExecutablePath, launcher.Name);
                if (!string.IsNullOrWhiteSpace(extractedPath))
                {
                    iconPath = extractedPath;
                    launcher.IconPath = extractedPath;
                    updatedAnyCachedIcon = true;
                }
            }

            // Load the cached image icon
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                try
                {
                    Uri? iconUri = null;
                    if (iconPath.StartsWith("ms-appx://", StringComparison.OrdinalIgnoreCase) ||
                        iconPath.StartsWith("ms-appdata://", StringComparison.OrdinalIgnoreCase))
                    {
                        iconUri = new Uri(iconPath);
                    }
                    else if (File.Exists(iconPath))
                    {
                        iconUri = new Uri(Path.GetFullPath(iconPath));
                    }

                    if (iconUri != null)
                    {
                        iconElement = new ImageIcon
                        {
                            Source = new BitmapImage(iconUri),
                            Width = 20,
                            Height = 20
                        };
                    }
                    else
                    {
                        iconElement = new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Icon Load Error] {launcher.Name}: {ex.Message}");
                    iconElement = new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
                }
            }
            else
            {
                iconElement = new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
            }

            var navItem = new NavigationViewItem
            {
                Content = launcher.Name,
                Tag = launcher,
                Icon = iconElement
            };

            if (insertIndex > 0 && insertIndex <= NavView.MenuItems.Count)
            {
                NavView.MenuItems.Insert(insertIndex++, navItem);
            }
            else
            {
                NavView.MenuItems.Add(navItem);
            }
        }

        if (updatedAnyCachedIcon)
        {
            await _launcherService.SaveLaunchersAsync(savedLaunchers);
        }
    }

    public async void UpdateTaskbarJumpList()
    {
        if (!JumpList.IsSupported()) return;

        try
        {
            var jumpList = await JumpList.LoadCurrentAsync();
            jumpList.SystemGroupKind = JumpListSystemGroupKind.None;
            jumpList.Items.Clear();

            // 1. Required anchor in the default "Tasks" section
            var libraryTask = JumpListItem.CreateWithArguments("--open-library", "Open Library");
            libraryTask.Description = "Open Noxygen Library";
            string appLogoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Noxygen.png");
            if (File.Exists(appLogoPath))
            {
                libraryTask.Logo = new Uri(Path.GetFullPath(appLogoPath));
            }
            jumpList.Items.Add(libraryTask);

            // 2. Read saved mode (0 = Pinned Games, 1 = Recent Games)
            int jumpListMode = GetIntSetting("JumpListDisplayMode", 0);

            if (jumpListMode == 1)
            {
                var recentTitles = RecentGamesService.GetRecentGames().Take(3);

                foreach (var title in recentTitles)
                {
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    // Check if the recent game is also in PinnedGames to grab its custom icon if available
                    var matchingGame = ViewModel.PinnedGames.FirstOrDefault(g => string.Equals(g.Title, title, StringComparison.OrdinalIgnoreCase));

                    var item = JumpListItem.CreateWithArguments($"--launch-game \"{title}\"", title);
                    item.Description = $"Launch Recent: {title}";
                    item.Logo = GetGameIconUri(matchingGame?.IconUrl);
                    jumpList.Items.Add(item);
                }
            }
            else
            {
                foreach (var game in ViewModel.PinnedGames)
                {
                    if (game == null || string.IsNullOrWhiteSpace(game.Title)) continue;

                    var item = JumpListItem.CreateWithArguments($"--launch-game \"{game.Title}\"", game.Title);
                    item.Description = $"Launch {game.Title}";
                    item.Logo = GetGameIconUri(game.IconUrl);
                    jumpList.Items.Add(item);
                }
            }

            await jumpList.SaveAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[JumpList] ERROR: {ex.Message}");
        }
    }

    private Uri GetGameIconUri(string? iconPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                if (Uri.TryCreate(iconPath, UriKind.Absolute, out var uri) && uri.IsFile)
                {
                    return uri;
                }

                if (File.Exists(iconPath))
                {
                    string fileName = Path.GetFileName(iconPath);
                    string destPath = Path.Combine(GetLocalDataFolder(), "Cache", fileName);

                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    File.Copy(iconPath, destPath, true);

                    return new Uri(Path.GetFullPath(destPath));
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[JumpList Icon Error] {ex.Message}");
        }

        string fallbackAsset = Path.Combine(AppContext.BaseDirectory, "Assets", "Noxygen.png");
        return new Uri(Path.GetFullPath(fallbackAsset));
    }
}