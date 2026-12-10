using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Noxygen.Services;

public static class RecentGamesService
{
    private static readonly string StorageDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Noxygen");

    private static readonly string RecentGamesFilePath = Path.Combine(
        StorageDir,
        "recent_games.json");

    private static readonly object _syncLock = new();

    public static List<string> GetRecentGames()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(RecentGamesFilePath))
                {
                    return new();
                }

                string json = File.ReadAllText(RecentGamesFilePath);
                return JsonSerializer.Deserialize<List<string>>(json) ?? new();
            }
            catch
            {
                // Fallback on missing or corrupt json
                return new();
            }
        }
    }

    public static void AddRecentGame(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;

        lock (_syncLock)
        {
            var recents = GetRecentGames();

            // Remove duplicate if already exists so it bubbles to the top
            recents.RemoveAll(t => string.Equals(t, title, StringComparison.OrdinalIgnoreCase));

            // Insert at the beginning
            recents.Insert(0, title);

            // Keep only the last 3
            if (recents.Count > 3)
            {
                recents = recents.Take(3).ToList();
            }

            try
            {
                Directory.CreateDirectory(StorageDir);
                string json = JsonSerializer.Serialize(recents, new JsonSerializerOptions { WriteIndented = true });
                string tempFilePath = RecentGamesFilePath + ".tmp";
                File.WriteAllText(tempFilePath, json);
                File.Move(tempFilePath, RecentGamesFilePath, overwrite: true);
            }
            catch
            {
                // Ignore write errors
            }
        }
    }
}