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

    static SteamMetadataService()
    {
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.Add(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        }
    }

    public async Task FetchMetadataForGameAsync(Game game)
    {
        if (game == null) return;

        try
        {
            string? matchedAppId = null;
            JsonElement? matchedData = null;

            // 1. Try existing SteamId or numeric AppId first
            var initialIds = new List<string>();
            if (!string.IsNullOrWhiteSpace(game.SteamId) && long.TryParse(game.SteamId.Trim(), out _))
            {
                initialIds.Add(game.SteamId.Trim());
            }
            if (!string.IsNullOrWhiteSpace(game.AppId) && long.TryParse(game.AppId.Trim(), out _))
            {
                string trimmedAppId = game.AppId.Trim();
                if (!initialIds.Contains(trimmedAppId))
                {
                    initialIds.Add(trimmedAppId);
                }
            }

            foreach (string candidateId in initialIds)
            {
                var data = await TryFetchAppDetailsAsync(candidateId);
                if (data.HasValue)
                {
                    matchedAppId = candidateId;
                    matchedData = data.Value;
                    break;
                }
            }

            // 2. Fallback to Steam title search when no ID matched or existing ID wasn't a valid Steam app
            if (!matchedData.HasValue && !string.IsNullOrWhiteSpace(game.Title))
            {
                var searchCandidateIds = await SearchSteamAppIdsByTitleAsync(game.Title);
                foreach (string candidateId in searchCandidateIds)
                {
                    var data = await TryFetchAppDetailsAsync(candidateId);
                    if (data.HasValue)
                    {
                        matchedAppId = candidateId;
                        matchedData = data.Value;
                        if (string.IsNullOrWhiteSpace(game.SteamId))
                        {
                            game.SteamId = candidateId;
                        }
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(matchedAppId) || !matchedData.HasValue)
            {
                if (!game.HasCustomMetadata && string.IsNullOrWhiteSpace(game.Description))
                {
                    game.Description = string.Empty;
                }
                return;
            }

            var dataElement = matchedData.Value;

            if (!game.HasCustomMetadata || string.IsNullOrWhiteSpace(game.CoverArtUrl))
            {
                game.CoverArtUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{matchedAppId}/library_600x900.jpg";
            }

            string? screenshotUrl = ExtractFirstScreenshotUrl(dataElement);
            if (!string.IsNullOrWhiteSpace(screenshotUrl) &&
                (!game.HasCustomMetadata || string.IsNullOrWhiteSpace(game.BackgroundUrl)))
            {
                game.BackgroundUrl = screenshotUrl;
            }

            if (dataElement.TryGetProperty("developers", out var devs) && devs.GetArrayLength() > 0)
            {
                string devName = devs[0].GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(devName) &&
                    (!game.HasCustomMetadata || string.IsNullOrWhiteSpace(game.Company)))
                {
                    game.Company = devName;
                }
            }

            string? steamGenres = ExtractGenresString(dataElement);
            if (!string.IsNullOrWhiteSpace(steamGenres) &&
                (!game.HasCustomMetadata || string.IsNullOrWhiteSpace(game.Genre)))
            {
                game.Genre = steamGenres;
            }

            if (dataElement.TryGetProperty("short_description", out var shortDesc))
            {
                string cleanDesc = StripHtml(shortDesc.GetString() ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(cleanDesc) &&
                    (!game.HasCustomMetadata || string.IsNullOrWhiteSpace(game.Description)))
                {
                    game.Description = cleanDesc;
                }
            }
        }
        catch
        {
            if (!game.HasCustomMetadata && string.IsNullOrWhiteSpace(game.Description))
            {
                game.Description = string.Empty;
            }
        }
    }

    private async Task<JsonElement?> TryFetchAppDetailsAsync(string appId)
    {
        try
        {
            string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&l=english&cc=US";
            string json = await _httpClient.GetStringAsync(url);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty(appId, out var appData) &&
                appData.TryGetProperty("success", out var success) &&
                success.GetBoolean() &&
                appData.TryGetProperty("data", out var data))
            {
                return data.Clone();
            }
        }
        catch { }

        return null;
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

    private async Task<List<string>> SearchSteamAppIdsByTitleAsync(string title)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(title)) return results;

        try
        {
            string searchUrl = $"https://store.steampowered.com/api/storesearch/?term={HttpUtility.UrlEncode(title)}&l=english&cc=US";
            string json = await _httpClient.GetStringAsync(searchUrl);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                // Prefer exact title matches first
                foreach (var item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int appId) &&
                        item.TryGetProperty("name", out var nameProp) &&
                        string.Equals(nameProp.GetString()?.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        string idStr = appId.ToString();
                        if (!results.Contains(idStr)) results.Add(idStr);
                    }
                }

                // Then include remaining search hits
                foreach (var item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int appId))
                    {
                        string idStr = appId.ToString();
                        if (!results.Contains(idStr)) results.Add(idStr);
                    }
                }
            }
        }
        catch { }

        return results;
    }

    private static string StripHtml(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string plainText = Regex.Replace(input, "<.*?>", string.Empty);
        return HttpUtility.HtmlDecode(plainText).Trim();
    }
}