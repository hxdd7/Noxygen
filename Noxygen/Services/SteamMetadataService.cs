using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;

namespace Noxygen.Services;

public class SteamMetadataService
{
    private static readonly HttpClient _httpClient = new();

    public async Task FetchMetadataForGameAsync(Game game)
    {
        if (game == null) return;

        try
        {
            string? steamAppId = null;

            // 1. Check if valid numeric SteamId exists on the model
            if (!string.IsNullOrWhiteSpace(game.SteamId) && long.TryParse(game.SteamId, out _))
            {
                steamAppId = game.SteamId.Trim();
            }
            // 2. Fallback to API title search if SteamId is missing or invalid
            else
            {
                steamAppId = await SearchSteamAppIdByTitleAsync(game.Title);
                if (!string.IsNullOrEmpty(steamAppId))
                {
                    game.SteamId = steamAppId;
                }
            }

            // If no Steam ID matched, ensure description stays empty and exit
            if (string.IsNullOrEmpty(steamAppId))
            {
                game.Description = string.Empty;
                return;
            }

            // Apply valid vertical cover URL (600x900)
            game.CoverArtUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{steamAppId}/library_600x900.jpg";

            // Query Steam API for metadata details
            string url = $"https://store.steampowered.com/api/appdetails?appids={steamAppId}";
            string json = await _httpClient.GetStringAsync(url);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty(steamAppId, out var appData) &&
                appData.TryGetProperty("success", out var success) &&
                success.GetBoolean())
            {
                var data = appData.GetProperty("data");

                // Use the first non-video screenshot instead of Steam's store background
                string? screenshotUrl = ExtractFirstScreenshotUrl(data);
                if (!string.IsNullOrWhiteSpace(screenshotUrl))
                {
                    game.BackgroundUrl = screenshotUrl;
                }

                if (data.TryGetProperty("developers", out var devs) && devs.GetArrayLength() > 0)
                {
                    game.Company = devs[0].GetString() ?? game.Company;
                }

                string? steamGenres = ExtractGenresString(data);
                if (!string.IsNullOrWhiteSpace(steamGenres))
                {
                    game.Genre = steamGenres;
                }

                // Extract Steam description (stripping out any raw HTML formatting tags)
                if (data.TryGetProperty("short_description", out var shortDesc))
                {
                    string rawDesc = shortDesc.GetString() ?? string.Empty;
                    game.Description = StripHtml(rawDesc);
                }
            }
            else
            {
                game.Description = string.Empty;
            }
        }
        catch
        {
            // Fallback silently on network or parse failure, ensuring empty description
            game.Description = string.Empty;
        }
    }

    private static string? ExtractGenresString(JsonElement data)
    {
        if (!data.TryGetProperty("genres", out var genres) ||
            genres.ValueKind != JsonValueKind.Array ||
            genres.GetArrayLength() == 0)
        {
            return null;
        }

        var tagList = new List<string>();
        foreach (var genreItem in genres.EnumerateArray())
        {
            if (genreItem.TryGetProperty("description", out var descProp))
            {
                string? tag = descProp.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(tag) &&
                    !tagList.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    tagList.Add(tag);
                }
            }
        }

        return tagList.Count > 0 ? string.Join(", ", tagList) : null;
    }

    private static string? ExtractFirstScreenshotUrl(JsonElement data)
    {
        if (!data.TryGetProperty("screenshots", out var screenshots) ||
            screenshots.ValueKind != JsonValueKind.Array ||
            screenshots.GetArrayLength() == 0)
        {
            return null;
        }

        var firstScreenshot = screenshots[0];

        if (firstScreenshot.TryGetProperty("path_full", out var fullPath))
        {
            string? fullUrl = fullPath.GetString();
            if (!string.IsNullOrWhiteSpace(fullUrl))
            {
                return fullUrl;
            }
        }

        if (firstScreenshot.TryGetProperty("path_thumbnail", out var thumbPath))
        {
            string? thumbUrl = thumbPath.GetString();
            if (!string.IsNullOrWhiteSpace(thumbUrl))
            {
                return thumbUrl;
            }
        }

        return null;
    }

    private async Task<string?> SearchSteamAppIdByTitleAsync(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        try
        {
            string searchUrl = $"https://store.steampowered.com/api/storesearch/?term={HttpUtility.UrlEncode(title)}&l=english&cc=US";
            string json = await _httpClient.GetStringAsync(searchUrl);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            {
                return items[0].GetProperty("id").GetInt32().ToString();
            }
        }
        catch { }

        return null;
    }

    /// <summary>
    /// Removes HTML tags and converts common HTML entities into plain text for TextBlock rendering.
    /// </summary>
    private static string StripHtml(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // Remove HTML tags
        string plainText = Regex.Replace(input, "<.*?>", string.Empty);

        // Decode HTML entities (e.g., ", &, ")
        return HttpUtility.HtmlDecode(plainText).Trim();
    }
}