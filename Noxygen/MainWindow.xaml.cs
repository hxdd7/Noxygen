using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.ViewModels;
using Noxygen.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.UI.StartScreen;
using WinRT;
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

    private MicaController? _micaController;
    private SystemBackdropConfiguration? _configurationSource;

    private static readonly string[] SearchPlaceholders =
    {
        "Search Games",
        "#Genre",
        "@Launcher"
    };

    private DispatcherTimer? _placeholderCycleTimer;
    private Storyboard? _activePlaceholderStoryboard;
    private int _placeholderIndex;
    private bool _isPlaceholderTransitioning;

    // Dynamic game sidebar tab & active playing game
    private NavigationViewItem? _dynamicGameNavItem;
    private Game? _activePlayingGame;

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
        TrySetMicaBackdrop(useMicaAlt: true);

        if (this.Content is FrameworkElement rootElement)
        {
            rootElement.Loaded += (s, e) => ApplySavedTheme(rootElement);
        }

        Closed += (_, _) =>
        {
            StopPlaceholderCycleTimer();
            _placeholderCycleTimer = null;
            DisposeExternalGameWatcher();
            DisposeTrayIcon();
        };
    }

    private bool TrySetMicaBackdrop(bool useMicaAlt)
    {
        if (MicaController.IsSupported())
        {
            DispatcherQueue.EnsureSystemDispatcherQueue();

            // Hooking up the policy object
            _configurationSource = new SystemBackdropConfiguration();
            Activated += Window_Activated;
            Closed += Window_Closed;

            if (Content is FrameworkElement rootElement)
            {
                rootElement.ActualThemeChanged += Window_ThemeChanged;
            }

            // Initial configuration state
            _configurationSource.IsInputActive = true;
            SetConfigurationSourceTheme();

            _micaController = new MicaController
            {
                Kind = useMicaAlt ? MicaKind.BaseAlt : MicaKind.Base
            };

            // Enable the system backdrop
            _micaController.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
            _micaController.SetSystemBackdropConfiguration(_configurationSource);
            return true;
        }

        return false;
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (_configurationSource != null)
        {
            _configurationSource.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
        }
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        if (_micaController != null)
        {
            _micaController.Dispose();
            _micaController = null;
        }

        if (Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged -= Window_ThemeChanged;
        }

        Activated -= Window_Activated;
        Closed -= Window_Closed;
        _configurationSource = null;
    }

    private void Window_ThemeChanged(FrameworkElement sender, object args)
    {
        if (_configurationSource != null)
        {
            SetConfigurationSourceTheme();
        }
    }

    private void SetConfigurationSourceTheme()
    {
        if (_configurationSource == null || Content is not FrameworkElement rootElement)
        {
            return;
        }

        switch (rootElement.ActualTheme)
        {
            case ElementTheme.Dark:
                _configurationSource.Theme = SystemBackdropTheme.Dark;
                break;
            case ElementTheme.Light:
                _configurationSource.Theme = SystemBackdropTheme.Light;
                break;
            case ElementTheme.Default:
                _configurationSource.Theme = SystemBackdropTheme.Default;
                break;
        }
    }

    public void SyncExternalGameWatcher()
    {
        if (!SettingsViewModel.ShouldTrackExternalGameLaunches())
        {
            if (_externalGameWatcher != null)
            {
                _externalGameWatcher.ExternalSessionRecorded -= OnExternalGameSessionRecorded;
                _externalGameWatcher.ActivePlayingGameChanged -= OnExternalActivePlayingGameChanged;
                _externalGameWatcher.Stop();
            }
            return;
        }

        if (_externalGameWatcher == null)
        {
            _externalGameWatcher = new ExternalGameWatcherService();
        }

        _externalGameWatcher.ExternalSessionRecorded -= OnExternalGameSessionRecorded;
        _externalGameWatcher.ExternalSessionRecorded += OnExternalGameSessionRecorded;
        _externalGameWatcher.ActivePlayingGameChanged -= OnExternalActivePlayingGameChanged;
        _externalGameWatcher.ActivePlayingGameChanged += OnExternalActivePlayingGameChanged;

        _externalGameWatcher.Start(() => _cachedGames);
    }

    public void DisposeExternalGameWatcher()
    {
        if (_externalGameWatcher != null)
        {
            _externalGameWatcher.ExternalSessionRecorded -= OnExternalGameSessionRecorded;
            _externalGameWatcher.ActivePlayingGameChanged -= OnExternalActivePlayingGameChanged;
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

    private void OnExternalActivePlayingGameChanged(Game? externalPlayingGame)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_activePlayingGame == null || externalPlayingGame != null)
            {
                ApplyActivePlayingGame(externalPlayingGame);
            }
        });
    }

    public void SetActivePlayingGame(Game? game)
    {
        DispatcherQueue.TryEnqueue(() => ApplyActivePlayingGame(game));
    }

    public void ClearActivePlayingGame(Game? game)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (game == null || _activePlayingGame == null || IsSameGame(_activePlayingGame, game))
            {
                var fallback = _externalGameWatcher?.CurrentPlayingGame;
                ApplyActivePlayingGame(fallback != null && !IsSameGame(fallback, game!) ? fallback : null);
            }
        });
    }

    private void ApplyActivePlayingGame(Game? game)
    {
        if (game != null && string.IsNullOrWhiteSpace(game.Title))
        {
            game = null;
        }

        if ((_activePlayingGame == null && game == null) ||
            (_activePlayingGame != null && game != null && IsSameGame(_activePlayingGame, game)))
        {
            return;
        }

        _activePlayingGame = game;
        SyncPinnedSidebarItems();
        SyncFooterPlayingGameItem();
    }

    private void SyncFooterPlayingGameItem()
    {
        if (PlayingGameFooterItem == null) return;

        if (_activePlayingGame == null)
        {
            PlayingGameFooterItem.Visibility = Visibility.Collapsed;
            PlayingGameFooterItem.Content = null;
            PlayingGameFooterItem.Icon = null;
            PlayingGameFooterItem.Tag = null;
            if (NavView.SelectedItem == PlayingGameFooterItem)
            {
                NavView.SelectedItem = NavView.MenuItems
                    .OfType<NavigationViewItem>()
                    .FirstOrDefault(i => i.Tag?.ToString() == "LibraryPage");
            }
            return;
        }

        PlayingGameFooterItem.Content = _activePlayingGame.Title;
        PlayingGameFooterItem.Icon = CreateGameIconElement(_activePlayingGame);
        PlayingGameFooterItem.Tag = _activePlayingGame;
        PlayingGameFooterItem.Visibility = Visibility.Visible;
    }

    private static IconElement CreateGameIconElement(Game game)
    {
        string? imagePath = !string.IsNullOrWhiteSpace(game.IconUrl)
            ? game.IconUrl
            : (!string.IsNullOrWhiteSpace(game.CoverArtUrl) ? game.CoverArtUrl : game.BackgroundUrl);

        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            try
            {
                return new ImageIcon
                {
                    Source = new BitmapImage(new Uri(imagePath)),
                    Width = 20,
                    Height = 20
                };
            }
            catch
            {
                // Fallback below
            }
        }

        return new FontIcon { Glyph = "\uE7FC", FontSize = 16 };
    }

    private static bool IsSameGame(Game a, Game b)
    {
        if (ReferenceEquals(a, b)) return true;

        if (!string.IsNullOrWhiteSpace(a.ExecutablePath) && !string.IsNullOrWhiteSpace(b.ExecutablePath) &&
            string.Equals(a.ExecutablePath.Trim(), b.ExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(a.Title?.Trim(), b.Title?.Trim(), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.Launcher?.Trim(), b.Launcher?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public void SetGameTrackedInApp(Game? game, bool isTracked)
    {
        if (isTracked)
        {
            _externalGameWatcher?.MarkGameTrackedInApp(game);
            SetActivePlayingGame(game);
        }
        else
        {
            _externalGameWatcher?.UnmarkGameTrackedInApp(game);
            ClearActivePlayingGame(game);
        }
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
        SyncFooterPlayingGameItem();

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
            SyncFooterPlayingGameItem();
        }
    }

    /// <summary>
    /// Creates and shows the dynamic navigation tab with game title and icon.
    /// </summary>
    public void OpenGameDetailsTab(Game game)
    {
        if (game == null) return;

        if (_activePlayingGame != null && IsSameGame(_activePlayingGame, game) && PlayingGameFooterItem != null)
        {
            RemoveGameDetailsTab();
            NavView.SelectedItem = PlayingGameFooterItem;
            ContentFrame.Navigate(typeof(GameDetailsPage), _activePlayingGame);
            return;
        }

        // Check if this game already exists as a pinned sidebar item
        var existingPinnedItem = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item =>
                item != _dynamicGameNavItem &&
                item.Tag is Game pinnedGame &&
                IsSameGame(pinnedGame, game));

        if (existingPinnedItem != null)
        {
            RemoveGameDetailsTab();
            NavView.SelectedItem = existingPinnedItem;
            ContentFrame.Navigate(typeof(GameDetailsPage), existingPinnedItem.Tag as Game ?? game);
            return;
        }

        if (_dynamicGameNavItem != null)
        {
            NavView.MenuItems.Remove(_dynamicGameNavItem);
            _dynamicGameNavItem = null;
        }

        _dynamicGameNavItem = new NavigationViewItem
        {
            Content = game.Title,
            Icon = CreateGameIconElement(game),
            Tag = game
        };

        NavView.MenuItems.Add(_dynamicGameNavItem);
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

            // Handle footer playing item, pinned games, and the temporary dynamic game tab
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

    private void NavigateToPage(Type pageType, object? parameter = null)
    {
        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType, parameter);
        }
        else if (ContentFrame.Content is LibraryPage libraryPage)
        {
            string? paramStr = parameter?.ToString();
            if (!string.IsNullOrWhiteSpace(paramStr) && paramStr.TrimStart().StartsWith("@"))
            {
                libraryPage.ApplySearchFilterFromSearch(null);
                libraryPage.ApplyGenreFilterFromSearch(null);
                libraryPage.ApplyLauncherFilterFromSearch(paramStr);
            }
            else if (!string.IsNullOrWhiteSpace(paramStr) && paramStr.TrimStart().StartsWith("#"))
            {
                libraryPage.ApplySearchFilterFromSearch(null);
                libraryPage.ApplyLauncherFilterFromSearch(null);
                libraryPage.ApplyGenreFilterFromSearch(paramStr);
            }
            else if (!string.IsNullOrWhiteSpace(paramStr) && paramStr.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
            {
                libraryPage.ApplyGenreFilterFromSearch(null);
                libraryPage.ApplyLauncherFilterFromSearch(null);
                libraryPage.ApplySearchFilterFromSearch(paramStr);
            }
            else
            {
                libraryPage.ApplySearchFilterFromSearch(null);
                libraryPage.ApplyGenreFilterFromSearch(paramStr);
                libraryPage.ApplyLauncherFilterFromSearch(null);
            }
        }
    }

    #region Global Search Handlers
    private void EnsurePlaceholderCycleTimer()
    {
        if (_placeholderCycleTimer != null) return;

        _placeholderCycleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4.2)
        };
        _placeholderCycleTimer.Tick += PlaceholderCycleTimer_Tick;
    }

    private void StopPlaceholderCycleTimer()
    {
        _placeholderCycleTimer?.Stop();
        _isPlaceholderTransitioning = false;

        _activePlaceholderStoryboard?.Stop();
        _activePlaceholderStoryboard = null;

        if (NavSearchBox != null)
        {
            var placeholderElement = FindPlaceholderElement(NavSearchBox);
            if (placeholderElement != null)
            {
                placeholderElement.Opacity = 1.0;
            }
        }
    }

    private void NavSearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        EnsurePlaceholderCycleTimer();
        _placeholderCycleTimer?.Start();
    }

    private void NavSearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        StopPlaceholderCycleTimer();
    }

    private void PlaceholderCycleTimer_Tick(object? sender, object e)
    {
        if (_isPlaceholderTransitioning || NavSearchBox == null) return;

        _isPlaceholderTransitioning = true;
        int nextIndex = (_placeholderIndex + 1) % SearchPlaceholders.Length;
        string nextText = SearchPlaceholders[nextIndex];

        var placeholderElement = FindPlaceholderElement(NavSearchBox);
        if (placeholderElement == null)
        {
            _placeholderIndex = nextIndex;
            NavSearchBox.PlaceholderText = nextText;
            _isPlaceholderTransitioning = false;
            return;
        }

        _activePlaceholderStoryboard?.Stop();

        var fadeOut = new DoubleAnimation
        {
            From = placeholderElement.Opacity,
            To = 0.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(320)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            EnableDependentAnimation = false
        };

        var outStoryboard = new Storyboard();
        outStoryboard.Children.Add(fadeOut);
        Storyboard.SetTarget(fadeOut, placeholderElement);
        Storyboard.SetTargetProperty(fadeOut, "Opacity");
        _activePlaceholderStoryboard = outStoryboard;

        outStoryboard.Completed += (_, _) =>
        {
            placeholderElement.Opacity = 0.0;
            _placeholderIndex = nextIndex;
            NavSearchBox.PlaceholderText = nextText;

            var fadeIn = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                Duration = new Duration(TimeSpan.FromMilliseconds(360)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = false
            };

            var inStoryboard = new Storyboard();
            inStoryboard.Children.Add(fadeIn);
            Storyboard.SetTarget(fadeIn, placeholderElement);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");
            _activePlaceholderStoryboard = inStoryboard;

            inStoryboard.Completed += (_, _) =>
            {
                placeholderElement.Opacity = 1.0;
                _activePlaceholderStoryboard = null;
                _isPlaceholderTransitioning = false;
            };

            inStoryboard.Begin();
        };

        outStoryboard.Begin();
    }

    private static FrameworkElement? FindPlaceholderElement(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe &&
                (string.Equals(fe.Name, "PlaceholderTextContentPresenter", StringComparison.Ordinal) ||
                 string.Equals(fe.Name, "PlaceholderTextBlock", StringComparison.Ordinal)))
            {
                return fe;
            }

            var nested = FindPlaceholderElement(child);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool IsPrefixedQuery(string text, char prefix, out string term)
    {
        term = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed[0] != prefix)
        {
            return false;
        }

        term = trimmed.Substring(1).Trim();
        return true;
    }

    private static IEnumerable<string> ExtractGenreTags(Game game)
    {
        if (string.IsNullOrWhiteSpace(game.Genre))
        {
            return Enumerable.Empty<string>();
        }

        return game.Genre
            .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(g => g.Trim())
            .Where(g => !string.IsNullOrWhiteSpace(g));
    }

    private static string GetNormalizedLauncherLabel(Game game)
    {
        return string.IsNullOrWhiteSpace(game.Launcher) ? "Custom" : game.Launcher.Trim();
    }

    private void NavigateLibraryWithSearchFilter(string filterToken)
    {
        RemoveGameDetailsTab();

        var libraryItem = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == "LibraryPage");

        if (libraryItem != null)
        {
            NavView.SelectedItem = libraryItem;
        }

        NavigateToPage(typeof(LibraryPage), filterToken);
    }

    private void NavSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            string rawText = sender.Text;

            if (string.IsNullOrWhiteSpace(rawText))
            {
                sender.ItemsSource = null;
                if (ContentFrame.Content is LibraryPage libraryPage)
                {
                    libraryPage.ApplyGenreFilterFromSearch(null);
                    libraryPage.ApplyLauncherFilterFromSearch(null);
                    libraryPage.ApplySearchFilterFromSearch(null);
                }
                return;
            }

            if (_cachedGames.Count == 0)
            {
                RefreshGlobalGamesCache();
            }

            if (IsPrefixedQuery(rawText, '#', out string genreTerm))
            {
                sender.ItemsSource = _cachedGames
                    .SelectMany(ExtractGenreTags)
                    .Where(tag => string.IsNullOrEmpty(genreTerm) ||
                                  tag.Contains(genreTerm, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                    .Select(tag => $"#{tag}")
                    .Take(8)
                    .ToList();
                return;
            }

            if (IsPrefixedQuery(rawText, '@', out string launcherTerm))
            {
                sender.ItemsSource = _cachedGames
                    .Select(GetNormalizedLauncherLabel)
                    .Where(launcher => string.IsNullOrEmpty(launcherTerm) ||
                                       launcher.Contains(launcherTerm, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(launcher => launcher, StringComparer.OrdinalIgnoreCase)
                    .Select(launcher => $"@{launcher}")
                    .Take(8)
                    .ToList();
                return;
            }

            string query = rawText.Trim();
            sender.ItemsSource = _cachedGames
                .Where(g => g.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(g => g.Title)
                .Take(8)
                .ToList();
        }
    }

    private void NavSearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string chosenText)
        {
            sender.Text = chosenText;
        }
    }

    private void NavSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string queryText = args.QueryText?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(queryText))
        {
            return;
        }

        if (_cachedGames.Count == 0)
        {
            RefreshGlobalGamesCache();
        }

        if (IsPrefixedQuery(queryText, '#', out string genreTerm))
        {
            if (string.IsNullOrWhiteSpace(genreTerm))
            {
                return;
            }

            NavigateLibraryWithSearchFilter($"#{genreTerm}");
            return;
        }

        if (IsPrefixedQuery(queryText, '@', out string launcherTerm))
        {
            if (string.IsNullOrWhiteSpace(launcherTerm))
            {
                return;
            }

            NavigateLibraryWithSearchFilter($"@{launcherTerm}");
            return;
        }

        var exactMatch = _cachedGames.FirstOrDefault(g =>
            g.Title.Equals(queryText, StringComparison.OrdinalIgnoreCase));

        if (exactMatch != null)
        {
            OpenGameDetailsTab(exactMatch);
            return;
        }

        var partialMatches = _cachedGames
            .Where(g => g.Title.Contains(queryText, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (partialMatches.Count == 1)
        {
            OpenGameDetailsTab(partialMatches[0]);
        }
        else if (partialMatches.Count > 1)
        {
            NavigateLibraryWithSearchFilter($"search:{queryText}");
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

        SetConfigurationSourceTheme();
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

        // 2. Temporarily exclude currently playing game from Pinned Games while shown in footer
        var visiblePinnedGames = ViewModel.PinnedGames
            .Where(g => g != null && (_activePlayingGame == null || !IsSameGame(g, _activePlayingGame)))
            .ToList();

        // 3. Toggle subtitle header & separator visibility
        var pinnedVisibility = visiblePinnedGames.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PinnedGamesSeparator.Visibility = pinnedVisibility;
        PinnedGamesHeader.Visibility = pinnedVisibility;

        // 4. Populate updated pinned games in A -> Z order
        int insertIndex = NavView.MenuItems.IndexOf(PinnedGamesHeader) + 1;

        foreach (var game in visiblePinnedGames)
        {
            var navItem = new NavigationViewItem
            {
                Content = game.Title,
                Tag = game,
                Icon = CreateGameIconElement(game)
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

        // 5. Sync the Windows taskbar right-click Jump List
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
        var launchersVisibility = savedLaunchers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchersSeparator.Visibility = launchersVisibility;
        LaunchersHeader.Visibility = launchersVisibility;

        int insertIndex = NavView.MenuItems.IndexOf(LaunchersHeader) + 1;
        bool updatedAnyCachedIcon = false;

        foreach (var launcher in savedLaunchers)
        {
            IconElement iconElement;
            string iconPath = launcher.IconPath;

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

            var libraryTask = JumpListItem.CreateWithArguments("--open-library", "Open Library");
            libraryTask.Description = "Open Noxygen Library";
            string appLogoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Noxygen.png");
            if (File.Exists(appLogoPath))
            {
                libraryTask.Logo = new Uri(Path.GetFullPath(appLogoPath));
            }
            jumpList.Items.Add(libraryTask);

            int jumpListMode = GetIntSetting("JumpListDisplayMode", 0);

            if (jumpListMode == 1)
            {
                var recentTitles = RecentGamesService.GetRecentGames().Take(3);

                foreach (var title in recentTitles)
                {
                    if (string.IsNullOrWhiteSpace(title)) continue;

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