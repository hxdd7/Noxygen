using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Noxygen.Helpers;
using Noxygen.Models;
using Noxygen.Services;
using Noxygen.Services.Contracts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Noxygen.ViewModels;

public partial class LibraryViewModel : ObservableObject
{
    private const string SortOptionKey = "AppGameSortOption";

    public static event Func<Task>? GamesCacheUpdated;

    private readonly GameScanner _scanner = new();
    private readonly GameDataService _dataService = new();
    private readonly SteamMetadataService _metadataService = new();

    private readonly List<Game> _masterGameList = new();

    private string _activeGenreFilter = string.Empty;
    private string _activeLauncherFilter = string.Empty;
    private string _activeSearchFilter = string.Empty;

    public ObservableCollection<Game> DetectedGames { get; } = new();

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private GameSortOption _selectedSortOption;

    public LibraryViewModel()
    {
        _selectedSortOption = GameSortOption.TitleAscending;

        try
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Noxygen",
                "settings.json");

            if (File.Exists(settingsPath))
            {
                string json = File.ReadAllText(settingsPath);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(SortOptionKey, out var sortProp) &&
                    sortProp.ValueKind == System.Text.Json.JsonValueKind.Number &&
                    sortProp.TryGetInt32(out int sortValue) &&
                    Enum.IsDefined(typeof(GameSortOption), sortValue))
                {
                    _selectedSortOption = (GameSortOption)sortValue;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LibraryViewModel Sort Load] {ex.Message}");
        }
    }

    partial void OnSelectedSortOptionChanged(GameSortOption value)
    {
        try
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Noxygen",
                "settings.json");

            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);

            var dict = File.Exists(settingsPath)
                ? (System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(File.ReadAllText(settingsPath))
                   ?? new Dictionary<string, System.Text.Json.JsonElement>())
                : new Dictionary<string, System.Text.Json.JsonElement>();

            dict[SortOptionKey] = System.Text.Json.JsonSerializer.SerializeToElement((int)value);
            File.WriteAllText(settingsPath, System.Text.Json.JsonSerializer.Serialize(dict, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LibraryViewModel Sort Save] {ex.Message}");
        }

        ApplySorting();
    }

    public void SetGenreFilter(string? genreTerm)
    {
        string normalized = string.IsNullOrWhiteSpace(genreTerm)
            ? string.Empty
            : genreTerm.Trim().TrimStart('#').Trim();

        if (string.Equals(_activeGenreFilter, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeGenreFilter = normalized;
        ApplySorting();
    }

    public void SetLauncherFilter(string? launcherTerm)
    {
        string normalized = string.IsNullOrWhiteSpace(launcherTerm)
            ? string.Empty
            : launcherTerm.Trim().TrimStart('@').Trim();

        if (string.Equals(_activeLauncherFilter, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeLauncherFilter = normalized;
        ApplySorting();
    }

    public void SetSearchFilter(string? searchTerm)
    {
        string normalized = string.IsNullOrWhiteSpace(searchTerm)
            ? string.Empty
            : searchTerm.Trim();

        if (string.Equals(_activeSearchFilter, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeSearchFilter = normalized;
        ApplySorting();
    }

    public async Task InitializeAsync()
    {
        try
        {
            var cachedGames = await _dataService.LoadGamesAsync() ?? new List<Game>();

            _masterGameList.Clear();
            _masterGameList.AddRange(cachedGames.Where(g => g != null));

            ApplySorting();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error initializing library: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task AddCustomGameAsync()
    {
        if (App.MainWindow?.Content is FrameworkElement root)
        {
            var dialog = new Views.AddGameDialog
            {
                XamlRoot = root.XamlRoot
            };

            var result = await dialog.ShowAsync();

            if (result == ContentDialogResult.Primary && dialog.CreatedGame != null)
            {
                var newGame = dialog.CreatedGame;

                if (string.IsNullOrWhiteSpace(newGame.Launcher))
                {
                    newGame.Launcher = "Custom";
                }

                if (newGame.InstalledSizeGb == 0 && !string.IsNullOrEmpty(newGame.InstallPath) && Directory.Exists(newGame.InstallPath))
                {
                    newGame.InstalledSizeGb = await Task.Run(() => CalculateDirectorySizeGb(newGame.InstallPath));
                }

                await _metadataService.FetchMetadataForGameAsync(newGame);

                _masterGameList.Add(newGame);
                ApplySorting();
                await SaveAndSyncCacheAsync();
            }
        }
    }

    [RelayCommand]
    public async Task DeleteGameAsync(Game game)
    {
        if (game == null) return;

        if (App.MainWindow?.Content is FrameworkElement root)
        {
            var confirmDialog = new ContentDialog
            {
                Title = "Remove Game?",
                Content = $"Are you sure you want to remove '{game.Title}' from your Noxygen library?",
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = root.XamlRoot
            };

            var result = await confirmDialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                _masterGameList.Remove(game);
                DetectedGames.Remove(game);
                await SaveAndSyncCacheAsync();
            }
        }
    }

    [RelayCommand]
    public async Task EditGameAsync(Game game)
    {
        if (game == null) return;

        if (App.MainWindow?.Content is FrameworkElement root)
        {
            var dialog = new Views.EditGameDialog(game)
            {
                XamlRoot = root.XamlRoot
            };

            var result = await dialog.ShowAsync();

            if (result == ContentDialogResult.Primary)
            {
                game.HasCustomMetadata = true;
                ApplySorting();
                await SaveAndSyncCacheAsync();
            }
        }
    }

    [RelayCommand]
    public async Task ScanForGamesAsync()
    {
        if (IsScanning) return;
        IsScanning = true;

        try
        {
            var existingGames = await _dataService.LoadGamesAsync() ?? new List<Game>();

            var existingMap = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
            var existingByTitle = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in existingGames)
            {
                if (game == null || string.IsNullOrWhiteSpace(game.Title)) continue;

                string launcherLabel = string.IsNullOrWhiteSpace(game.Launcher) ? "Custom" : game.Launcher;
                string key = $"{game.Title}_{launcherLabel}";
                if (!existingMap.ContainsKey(key))
                {
                    existingMap[key] = game;
                }

                string normalizedTitle = game.Title.Trim();
                if (!existingByTitle.ContainsKey(normalizedTitle))
                {
                    existingByTitle[normalizedTitle] = game;
                }
            }

            var scannedGames = await Task.Run(() =>
            {
                try
                {
                    return _scanner.ScanAll() ?? new List<Game>();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Local Scan Error: {ex.Message}");
                    return new List<Game>();
                }
            });

            var finalGameList = new List<Game>();

            foreach (var scannedGame in scannedGames)
            {
                if (scannedGame == null || string.IsNullOrWhiteSpace(scannedGame.Title)) continue;

                string launcherLabel = string.IsNullOrWhiteSpace(scannedGame.Launcher) ? "Custom" : scannedGame.Launcher;
                string key = $"{scannedGame.Title}_{launcherLabel}";
                string normalizedTitle = scannedGame.Title.Trim();

                if (!existingMap.TryGetValue(key, out var existing) &&
                    existingByTitle.TryGetValue(normalizedTitle, out var titleMatch))
                {
                    existing = titleMatch;
                    string oldLauncher = string.IsNullOrWhiteSpace(existing.Launcher) ? "Custom" : existing.Launcher;
                    existingMap.Remove($"{existing.Title}_{oldLauncher}");
                    existingByTitle.Remove(normalizedTitle);
                }

                if (existing != null)
                {
                    if (!string.IsNullOrWhiteSpace(scannedGame.InstallPath))
                        existing.InstallPath = scannedGame.InstallPath;

                    if (!string.IsNullOrWhiteSpace(scannedGame.ExecutablePath) &&
                        (string.IsNullOrWhiteSpace(existing.ExecutablePath) || !File.Exists(existing.ExecutablePath)))
                        existing.ExecutablePath = scannedGame.ExecutablePath;

                    if (scannedGame.InstalledSizeGb > 0)
                        existing.InstalledSizeGb = scannedGame.InstalledSizeGb;

                    if (string.IsNullOrWhiteSpace(existing.SteamId) && !string.IsNullOrWhiteSpace(scannedGame.SteamId))
                        existing.SteamId = scannedGame.SteamId;

                    if (!string.IsNullOrWhiteSpace(scannedGame.AppId))
                        existing.AppId = scannedGame.AppId;

                    if (string.Equals(scannedGame.Launcher, "Ubisoft Connect", StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrWhiteSpace(existing.Launcher) ||
                         string.Equals(existing.Launcher, "Custom", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(existing.Launcher, "Ubisoft", StringComparison.OrdinalIgnoreCase)))
                    {
                        existing.Launcher = scannedGame.Launcher;
                    }

                    if (!existing.HasCustomMetadata)
                    {
                        try
                        {
                            await _metadataService.FetchMetadataForGameAsync(existing);
                        }
                        catch (Exception metaEx)
                        {
                            System.Diagnostics.Debug.WriteLine($"Metadata Fetch Error for {existing.Title}: {metaEx.Message}");
                        }
                    }

                    finalGameList.Add(existing);
                    existingMap.Remove(key);
                }
                else
                {
                    try
                    {
                        await _metadataService.FetchMetadataForGameAsync(scannedGame);
                    }
                    catch (Exception metaEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"Metadata Fetch Error for {scannedGame.Title}: {metaEx.Message}");
                    }

                    finalGameList.Add(scannedGame);
                }
            }

            // Preserve custom & manually added games not returned by launcher scan
            finalGameList.AddRange(existingMap.Values.Where(g => g != null));

            await _dataService.SaveGamesAsync(finalGameList);

            _masterGameList.Clear();
            _masterGameList.AddRange(finalGameList);

            ApplySorting();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unhandled exception caught in ScanForGamesAsync: {ex}");

            if (App.MainWindow?.Content is FrameworkElement root)
            {
                var errorDialog = new ContentDialog
                {
                    Title = "Scan Issue Encountered",
                    Content = $"The library scanner encountered an error while indexing your drives:\n{ex.Message}",
                    CloseButtonText = "OK",
                    XamlRoot = root.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    public async Task TogglePinGameAsync(Game game)
    {
        if (game == null) return;

        game.IsPinned = !game.IsPinned;
        await SaveAndSyncCacheAsync();
    }

    [RelayCommand]
    public async Task ToggleRunAsAdminAsync(Game game)
    {
        if (game == null) return;

        game.RunAsAdmin = !game.RunAsAdmin;
        await SaveAndSyncCacheAsync();
    }

    private static bool MatchesGenre(Game game, string genreFilter)
    {
        if (string.IsNullOrWhiteSpace(genreFilter))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(game.Genre))
        {
            return false;
        }

        var tags = game.Genre
            .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t));

        return tags.Any(t => t.Contains(genreFilter, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesLauncher(Game game, string launcherFilter)
    {
        if (string.IsNullOrWhiteSpace(launcherFilter))
        {
            return true;
        }

        string launcherLabel = string.IsNullOrWhiteSpace(game.Launcher)
            ? "Custom"
            : game.Launcher.Trim();

        return launcherLabel.Contains(launcherFilter, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplySorting()
    {
        if (_masterGameList == null || !_masterGameList.Any())
        {
            DetectedGames.Clear();
            return;
        }

        var filteredGames = _masterGameList
            .Where(g => g != null &&
                        MatchesGenre(g, _activeGenreFilter) &&
                        MatchesLauncher(g, _activeLauncherFilter) &&
                        (string.IsNullOrWhiteSpace(_activeSearchFilter) ||
                         (!string.IsNullOrWhiteSpace(g.Title) &&
                          g.Title.Contains(_activeSearchFilter, StringComparison.OrdinalIgnoreCase))));

        IEnumerable<Game> sorted = SelectedSortOption switch
        {
            GameSortOption.TitleAscending => filteredGames.OrderBy(g => g.Title ?? string.Empty),
            GameSortOption.TitleDescending => filteredGames.OrderByDescending(g => g.Title ?? string.Empty),
            GameSortOption.SizeDescending => filteredGames.OrderByDescending(g => g.InstalledSizeGb),
            GameSortOption.SizeAscending => filteredGames.OrderBy(g => g.InstalledSizeGb),
            GameSortOption.Launcher => filteredGames.OrderBy(g => g.Launcher ?? string.Empty).ThenBy(g => g.Title ?? string.Empty),
            _ => filteredGames
        };

        DetectedGames.Clear();
        foreach (var game in sorted)
        {
            DetectedGames.Add(game);
        }
    }

    public static async Task InvokeGamesCacheUpdatedAsync()
    {
        var handlers = GamesCacheUpdated;
        if (handlers == null) return;

        foreach (Func<Task> handler in handlers.GetInvocationList().Cast<Func<Task>>())
        {
            try
            {
                await handler();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error notifying cache subscriber: {ex.Message}");
            }
        }
    }

    public async Task SaveAndSyncCacheAsync()
    {
        await _dataService.SaveGamesAsync(_masterGameList.Where(g => g != null).ToList());

        if (App.MainWindow is MainWindow mainWin)
        {
            mainWin.RefreshGlobalGamesCache();
        }

        await InvokeGamesCacheUpdatedAsync();
    }

    private double CalculateDirectorySizeGb(string path)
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
}