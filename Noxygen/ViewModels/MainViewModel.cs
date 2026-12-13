using CommunityToolkit.Mvvm.ComponentModel;
using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Noxygen.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public ObservableCollection<Game> PinnedGames { get; } = new();

    [ObservableProperty]
    private bool _hasPinnedGames;

    [ObservableProperty]
    private int _libraryGameCount;

    public void RefreshPinnedGames(IEnumerable<Game> allGames)
    {
        PinnedGames.Clear();

        var validGames = allGames?
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
            .ToList() ?? new List<Game>();

        LibraryGameCount = validGames.Count;

        var sortedPinnedGames = validGames
            .Where(g => g.IsPinned)
            .OrderBy(g => g.Title.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var game in sortedPinnedGames)
        {
            PinnedGames.Add(game);
        }

        HasPinnedGames = PinnedGames.Count > 0;
    }
}