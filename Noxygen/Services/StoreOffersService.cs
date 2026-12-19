using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Noxygen.Services;

public sealed class StoreOffersService
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient(allowAutoRedirect: true);
    private static readonly HttpClient NoRedirectHttpClient = CreateHttpClient(allowAutoRedirect: false);

    // CheapShark store IDs: 1 = Steam, 7 = GOG, 25 = Epic Games Store
    private static readonly Dictionary<string, (StoreOfferPlatform Platform, string Label)> AllowedCheapSharkStores = new()
    {
        ["1"] = (StoreOfferPlatform.Steam, "Steam"),
        ["7"] = (StoreOfferPlatform.Gog, "GOG"),
        ["25"] = (StoreOfferPlatform.EpicGames, "Epic Games")
    };

    private static readonly HashSet<string> DirectStoreHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "store.steampowered.com",
        "store.epicgames.com",
        "www.gog.com",
        "gog.com"
    };

    private static readonly HashSet<string> AllowedLaunchHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "store.steampowered.com",
        "store.epicgames.com",
        "www.gog.com",
        "gog.com",
        "www.cheapshark.com",
        "cheapshark.com"
    };

    private static readonly string[] BlockedTitleKeywords =
    [
        "gacha", "voice pack", "soundtrack", "ost", "artbook", "wallpaper",
        "donation", "cosmetic", "skin pack", "avatar", "starter pack", "gem pack",
        "currency", "hentai", "futa", "bikini", "mahjong", "solitaire"
    ];

    // 1. AAA titles (retail > $29) sorted by biggest Savings -> catches FFVII Rebirth (-85%), etc.
    private static string BuildCheapSharkAaaDealsUrl(string storeId) =>
        $"https://www.cheapshark.com/api/1.0/deals?storeID={storeId}&onSale=1&AAA=1&sortBy=Savings&pageSize=60";

    // 2. Most-reviewed positively rated games (popular) sorted by ReviewCount
    private static string BuildCheapSharkPopularDealsUrl(string storeId) =>
        $"https://www.cheapshark.com/api/1.0/deals?storeID={storeId}&onSale=1&steamRating=75&minimumReviewCount=250&sortBy=ReviewCount&pageSize=60";

    // 3. Secondary pass for Metacritic-backed / GOG / Epic titles
    private static string BuildCheapSharkMetacriticDealsUrl(string storeId) =>
        $"https://www.cheapshark.com/api/1.0/deals?storeID={storeId}&onSale=1&metacritic=70&sortBy=Savings&pageSize=60";

    private static string BuildCheapSharkFreeUrl(string storeId) =>
        $"https://www.cheapshark.com/api/1.0/deals?storeID={storeId}&upperPrice=0&sortBy=ReviewCount&pageSize=20";

    private const string GamerPowerUrl =
        "https://www.gamerpower.com/api/giveaways?type=game";

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);

    private static HttpClient CreateHttpClient(bool allowAutoRedirect)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = allowAutoRedirect
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Noxygen/1.0 (+https://github.com/Hexedd7/Noxygen)");
        return client;
    }

    private static string GetCacheFilePath()
    {
        string cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Noxygen",
            "Cache");
        Directory.CreateDirectory(cacheDir);
        return Path.Combine(cacheDir, "store_offers_cache_v5.json");
    }

    public async Task<IReadOnlyList<StoreOffer>> GetOffersAsync(
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (!forceRefresh)
        {
            var cached = TryLoadCache();
            if (cached != null)
            {
                return cached;
            }
        }

        var tasks = new List<Task<List<StoreOffer>>>
        {
            FetchDirectGamerPowerGiveawaysAsync(ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkAaaDealsUrl("1"), "1", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkAaaDealsUrl("25"), "25", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkAaaDealsUrl("7"), "7", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkPopularDealsUrl("1"), "1", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkPopularDealsUrl("25"), "25", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkPopularDealsUrl("7"), "7", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkMetacriticDealsUrl("1"), "1", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkMetacriticDealsUrl("25"), "25", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkMetacriticDealsUrl("7"), "7", forceFree: false, requirePositiveRating: true, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkFreeUrl("1"), "1", forceFree: true, requirePositiveRating: false, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkFreeUrl("25"), "25", forceFree: true, requirePositiveRating: false, ct),
            FetchCheapSharkDealsAsync(BuildCheapSharkFreeUrl("7"), "7", forceFree: true, requirePositiveRating: false, ct)
        };

        var results = (await Task.WhenAll(tasks)).SelectMany(x => x).ToList();

        var deduped = results
            .Where(o => !IsBlockedTitle(o.Title))
            .GroupBy(o => $"{o.Platform}|{NormalizeTitle(o.Title)}")
            .Select(g => g.OrderByDescending(o => o.IsFree)
                          .ThenByDescending(o => o.PopularityScore)
                          .First())
            .Where(o => o.IsFree || (o.SavingsPercent >= 80.0 && IsPositivelyRated(o)))
            .OrderByDescending(o => o.IsFree)
            .ThenByDescending(o => o.PopularityScore)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (deduped.Count > 0)
        {
            SaveCache(deduped);
        }
        else
        {
            var stale = TryLoadCache(ignoreExpiry: true);
            if (stale != null)
            {
                return stale;
            }
        }

        return deduped;
    }

    public static bool IsSafeExternalUrl(string? url, out Uri? safeUri)
    {
        safeUri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!AllowedLaunchHosts.Contains(uri.Host)) return false;

        safeUri = uri;
        return true;
    }

    public static async Task<Uri?> ResolveDirectLaunchUriAsync(StoreOffer offer, CancellationToken ct = default)
    {
        // 1. Direct Steam AppID shortcut
        if (offer.Platform == StoreOfferPlatform.Steam && !string.IsNullOrWhiteSpace(offer.SteamAppId))
        {
            string appId = offer.SteamAppId.Trim();
            if (appId.All(char.IsDigit))
            {
                return new Uri($"https://store.steampowered.com/app/{appId}/");
            }
        }

        // 2. Unwrap an embedded store URL (e.g. .../type/dlg/https://www.gog.com/...)
        if (TryExtractEmbeddedStoreUri(offer.OpenUrl, out var embeddedUri))
        {
            return embeddedUri;
        }

        // 3. Follow CheapShark/affiliate hops server-side until we hit a direct store host
        if (Uri.TryCreate(offer.OpenUrl, UriKind.Absolute, out var current) &&
            string.Equals(current.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            for (int hop = 0; hop < 5; hop++)
            {
                if (DirectStoreHosts.Contains(current.Host))
                {
                    return StripTrackingQuery(current);
                }

                if (TryExtractEmbeddedStoreUri(current.ToString(), out var midEmbedded))
                {
                    return midEmbedded;
                }

                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, current);
                    using var res = await NoRedirectHttpClient.SendAsync(
                        req,
                        HttpCompletionOption.ResponseHeadersRead,
                        ct);

                    if (res.Headers.Location is { } loc)
                    {
                        current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                        continue;
                    }
                }
                catch
                {
                    break;
                }

                break;
            }
        }

        // 4. Safe fallback: open the official storefront search directly (no tracker)
        string encodedTitle = Uri.EscapeDataString(offer.Title);
        return offer.Platform switch
        {
            StoreOfferPlatform.Steam => new Uri($"https://store.steampowered.com/search/?term={encodedTitle}"),
            StoreOfferPlatform.EpicGames => new Uri($"https://store.epicgames.com/en-US/browse?q={encodedTitle}"),
            StoreOfferPlatform.Gog => new Uri($"https://www.gog.com/games?query={encodedTitle}"),
            _ => null
        };
    }

    private static bool TryExtractEmbeddedStoreUri(string? rawUrl, out Uri? storeUri)
    {
        storeUri = null;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;

        string decoded = Uri.UnescapeDataString(rawUrl);
        foreach (string marker in new[]
        {
            "https://www.gog.com/",
            "https://gog.com/",
            "https://store.steampowered.com/",
            "https://store.epicgames.com/"
        })
        {
            int idx = decoded.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string candidate = decoded[idx..];
                int cut = candidate.IndexOfAny(['?', '&', '#', ' ', '"']);
                if (cut > 0) candidate = candidate[..cut];

                if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && DirectStoreHosts.Contains(uri.Host))
                {
                    storeUri = uri;
                    return true;
                }
            }
        }

        return false;
    }

    private static Uri StripTrackingQuery(Uri uri)
    {
        var builder = new UriBuilder(uri) { Query = string.Empty, Fragment = string.Empty };
        return builder.Uri;
    }

    private static bool IsPositivelyRated(StoreOffer offer)
    {
        bool steamOk = offer.SteamRatingPercent >= 75 && offer.SteamRatingCount >= 250;
        bool metaOk = offer.MetacriticScore >= 70;
        return steamOk || metaOk;
    }

    private static bool IsBlockedTitle(string title)
    {
        string lower = title.ToLowerInvariant();
        return BlockedTitleKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal));
    }

    private static string NormalizeTitle(string title)
    {
        string lower = title.ToLowerInvariant();
        int idx = lower.IndexOf('(');
        if (idx > 0) lower = lower[..idx];
        return lower.Trim();
    }

    private static string BuildCheapSharkOpenUrl(CheapSharkDealDto d, StoreOfferPlatform platform)
    {
        if (platform == StoreOfferPlatform.Steam && !string.IsNullOrWhiteSpace(d.SteamAppId))
        {
            string appId = d.SteamAppId.Trim();
            if (appId.All(char.IsDigit))
            {
                return $"https://store.steampowered.com/app/{appId}/";
            }
        }

        string rawId = (d.DealId ?? string.Empty).Trim();
        string safeId = rawId.Contains('%') ? rawId : Uri.EscapeDataString(rawId);
        return $"https://www.cheapshark.com/redirect?dealID={safeId}";
    }

    private static async Task<List<StoreOffer>> FetchCheapSharkDealsAsync(
        string endpoint,
        string expectedStoreId,
        bool forceFree,
        bool requirePositiveRating,
        CancellationToken ct)
    {
        var list = new List<StoreOffer>();
        try
        {
            var deals = await SharedHttpClient.GetFromJsonAsync<List<CheapSharkDealDto>>(endpoint, ct) ?? new();

            foreach (var d in deals)
            {
                if (string.IsNullOrWhiteSpace(d.StoreId) ||
                    string.IsNullOrWhiteSpace(d.DealId) ||
                    string.IsNullOrWhiteSpace(d.Title))
                {
                    continue;
                }

                if (!string.Equals(d.StoreId, expectedStoreId, StringComparison.Ordinal) ||
                    !AllowedCheapSharkStores.TryGetValue(d.StoreId, out var storeInfo))
                {
                    continue;
                }

                if (IsBlockedTitle(d.Title))
                {
                    continue;
                }

                decimal salePrice = ParseDecimal(d.SalePrice);
                decimal normalPrice = ParseDecimal(d.NormalPrice);
                double savings = ParseDouble(d.Savings);
                bool isFree = forceFree || salePrice <= 0;

                if (!isFree && savings < 80.0)
                {
                    continue;
                }

                int steamRatingPct = ParseInt(d.SteamRatingPercent);
                int steamRatingCount = ParseInt(d.SteamRatingCount);
                int metacritic = ParseInt(d.MetacriticScore);
                double dealRating = ParseDouble(d.DealRating);

                var offer = new StoreOffer
                {
                    Id = $"cs-{d.DealId}",
                    Title = d.Title.Trim(),
                    Platform = storeInfo.Platform,
                    StoreName = storeInfo.Label,
                    Kind = isFree ? StoreOfferKind.FreeGiveaway : StoreOfferKind.Sale,
                    ThumbnailUrl = d.Thumb ?? string.Empty,
                    OpenUrl = BuildCheapSharkOpenUrl(d, storeInfo.Platform),
                    SteamAppId = d.SteamAppId,
                    SalePrice = salePrice,
                    NormalPrice = normalPrice,
                    SavingsPercent = isFree ? 100 : savings,
                    SteamRatingPercent = steamRatingPct,
                    SteamRatingCount = steamRatingCount,
                    MetacriticScore = metacritic,
                    DealRating = dealRating,
                    SourceAttribution = "CheapShark"
                };

                if (requirePositiveRating && !isFree && !IsPositivelyRated(offer))
                {
                    continue;
                }

                list.Add(offer);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[StoreOffersService] CheapShark fetch failed ({endpoint}): {ex.Message}");
        }

        return list;
    }

    private static async Task<List<StoreOffer>> FetchDirectGamerPowerGiveawaysAsync(CancellationToken ct)
    {
        var list = new List<StoreOffer>();
        try
        {
            var items = await SharedHttpClient.GetFromJsonAsync<List<GamerPowerDto>>(GamerPowerUrl, ct) ?? new();

            var candidateTasks = items
                .Where(item =>
                    string.Equals(item.Status, "Active", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(item.Title) &&
                    !string.IsNullOrWhiteSpace(item.OpenGiveawayUrl) &&
                    !IsBlockedTitle(item.Title!) &&
                    IsCandidatePlatform(item.Platforms))
                .Select(item => ResolveDirectStoreOfferAsync(item, ct));

            var resolvedOffers = await Task.WhenAll(candidateTasks);
            list.AddRange(resolvedOffers.Where(o => o != null)!);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[StoreOffersService] GamerPower fetch failed: {ex.Message}");
        }

        return list;
    }

    private static async Task<StoreOffer?> ResolveDirectStoreOfferAsync(
        GamerPowerDto item,
        CancellationToken ct)
    {
        string? directUrl = await ResolveDirectStoreUrlAsync(item.OpenGiveawayUrl!, ct);
        if (string.IsNullOrWhiteSpace(directUrl))
        {
            return null;
        }

        if (!TryMapDirectHostToStore(directUrl, out var platform, out var label))
        {
            return null;
        }

        decimal worth = ParseWorth(item.Worth);

        return new StoreOffer
        {
            Id = $"gp-{item.Id}",
            Title = item.Title!.Trim(),
            Platform = platform,
            StoreName = label,
            Kind = StoreOfferKind.FreeGiveaway,
            ThumbnailUrl = item.Thumbnail ?? string.Empty,
            OpenUrl = directUrl,
            SalePrice = 0,
            NormalPrice = worth,
            SavingsPercent = 100,
            EndDateText = string.IsNullOrWhiteSpace(item.EndDate) ||
                          string.Equals(item.EndDate, "N/A", StringComparison.OrdinalIgnoreCase)
                ? null
                : item.EndDate,
            SourceAttribution = "GamerPower"
        };
    }

    private static async Task<string?> ResolveDirectStoreUrlAsync(string startUrl, CancellationToken ct)
    {
        string currentUrl = startUrl;

        for (int hop = 0; hop < 3; hop++)
        {
            if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out var uri))
                return null;

            if (DirectStoreHosts.Contains(uri.Host))
                return uri.ToString();

            if (!uri.Host.EndsWith("gamerpower.com", StringComparison.OrdinalIgnoreCase))
                return null;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await NoRedirectHttpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct);

                if (response.StatusCode is HttpStatusCode.MovedPermanently
                    or HttpStatusCode.Found
                    or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.PermanentRedirect)
                {
                    var location = response.Headers.Location;
                    if (location == null) return null;

                    currentUrl = location.IsAbsoluteUri
                        ? location.ToString()
                        : new Uri(uri, location).ToString();
                    continue;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static bool TryMapDirectHostToStore(
        string url,
        out StoreOfferPlatform platform,
        out string label)
    {
        platform = StoreOfferPlatform.Steam;
        label = string.Empty;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        if (string.Equals(uri.Host, "store.steampowered.com", StringComparison.OrdinalIgnoreCase))
        {
            platform = StoreOfferPlatform.Steam;
            label = "Steam";
            return true;
        }

        if (string.Equals(uri.Host, "store.epicgames.com", StringComparison.OrdinalIgnoreCase))
        {
            platform = StoreOfferPlatform.EpicGames;
            label = "Epic Games";
            return true;
        }

        if (string.Equals(uri.Host, "www.gog.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "gog.com", StringComparison.OrdinalIgnoreCase))
        {
            platform = StoreOfferPlatform.Gog;
            label = "GOG";
            return true;
        }

        return false;
    }

    private static bool IsCandidatePlatform(string? platforms)
    {
        if (string.IsNullOrWhiteSpace(platforms)) return false;

        string p = platforms.ToLowerInvariant();
        return p.Contains("steam") || p.Contains("epic games") || p.Contains("gog");
    }

    private static int ParseInt(string? raw) =>
        int.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static decimal ParseDecimal(string? raw) =>
        decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;

    private static double ParseDouble(string? raw) =>
        double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0d;

    private static decimal ParseWorth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            return 0m;

        string cleaned = raw.Replace("$", "").Replace("€", "").Replace("£", "").Trim();
        return ParseDecimal(cleaned);
    }

    private static List<StoreOffer>? TryLoadCache(bool ignoreExpiry = false)
    {
        try
        {
            string path = GetCacheFilePath();
            if (!File.Exists(path)) return null;

            string json = File.ReadAllText(path);
            var payload = JsonSerializer.Deserialize<OffersCachePayload>(json);
            if (payload?.Offers == null || payload.Offers.Count == 0) return null;

            if (!ignoreExpiry && DateTime.UtcNow - payload.SavedAtUtc > CacheDuration)
            {
                return null;
            }

            return payload.Offers;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveCache(List<StoreOffer> offers)
    {
        try
        {
            string path = GetCacheFilePath();
            var payload = new OffersCachePayload
            {
                SavedAtUtc = DateTime.UtcNow,
                Offers = offers
            };
            string json = JsonSerializer.Serialize(payload);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[StoreOffersService] Cache write failed: {ex.Message}");
        }
    }

    private sealed class OffersCachePayload
    {
        public DateTime SavedAtUtc { get; set; }
        public List<StoreOffer> Offers { get; set; } = new();
    }

    private sealed record CheapSharkDealDto(
        [property: JsonPropertyName("dealID")] string? DealId,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("storeID")] string? StoreId,
        [property: JsonPropertyName("steamAppID")] string? SteamAppId,
        [property: JsonPropertyName("salePrice")] string? SalePrice,
        [property: JsonPropertyName("normalPrice")] string? NormalPrice,
        [property: JsonPropertyName("savings")] string? Savings,
        [property: JsonPropertyName("steamRatingPercent")] string? SteamRatingPercent,
        [property: JsonPropertyName("steamRatingCount")] string? SteamRatingCount,
        [property: JsonPropertyName("metacriticScore")] string? MetacriticScore,
        [property: JsonPropertyName("dealRating")] string? DealRating,
        [property: JsonPropertyName("thumb")] string? Thumb);

    private sealed record GamerPowerDto(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("worth")] string? Worth,
        [property: JsonPropertyName("thumbnail")] string? Thumbnail,
        [property: JsonPropertyName("platforms")] string? Platforms,
        [property: JsonPropertyName("end_date")] string? EndDate,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("open_giveaway_url")] string? OpenGiveawayUrl);
}