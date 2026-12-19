using System;

namespace Noxygen.Models;

public enum StoreOfferPlatform
{
    Steam,
    EpicGames,
    Gog
}

public enum StoreOfferKind
{
    Sale,
    FreeGiveaway
}

public sealed class StoreOffer
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public StoreOfferPlatform Platform { get; init; }
    public string StoreName { get; init; } = string.Empty;
    public StoreOfferKind Kind { get; init; } = StoreOfferKind.Sale;
    public string ThumbnailUrl { get; init; } = string.Empty;
    public string OpenUrl { get; init; } = string.Empty;
    public string? SteamAppId { get; init; }

    public decimal SalePrice { get; init; }
    public decimal NormalPrice { get; init; }
    public double SavingsPercent { get; init; }
    public string? EndDateText { get; init; }
    public string SourceAttribution { get; init; } = "CheapShark";

    // Quality & popularity signals
    public int SteamRatingPercent { get; init; }
    public int SteamRatingCount { get; init; }
    public int MetacriticScore { get; init; }
    public double DealRating { get; init; }

    public double PopularityScore
    {
        get
        {
            double reviewWeight = SteamRatingCount > 0 ? Math.Log10(SteamRatingCount + 1) * 20.0 : 0.0;
            double ratingWeight = SteamRatingPercent > 0
                ? SteamRatingPercent
                : (MetacriticScore > 0 ? MetacriticScore : 0.0);
            double freeBonus = IsFree ? 25.0 : 0.0;
            return freeBonus + reviewWeight + ratingWeight + (DealRating * 2.0);
        }
    }

    public string RatingBadgeText
    {
        get
        {
            if (SteamRatingPercent > 0 && SteamRatingCount >= 1000)
                return $"{SteamRatingPercent}% ({SteamRatingCount / 1000.0:0.#}K)";
            if (SteamRatingPercent > 0)
                return $"{SteamRatingPercent}%";
            if (MetacriticScore > 0)
                return $"MC {MetacriticScore}";
            return string.Empty;
        }
    }

    public bool HasRatingBadge => !string.IsNullOrEmpty(RatingBadgeText);

    public bool IsFree => Kind == StoreOfferKind.FreeGiveaway || SalePrice <= 0;

    public string PriceBadgeText => IsFree
        ? "FREE"
        : $"${SalePrice:0.00}";

    public string OriginalPriceText => NormalPrice > SalePrice
        ? $"${NormalPrice:0.00}"
        : string.Empty;

    public bool HasOriginalPrice => NormalPrice > SalePrice && NormalPrice > 0;

    public string DiscountBadgeText
    {
        get
        {
            if (IsFree) return "-100%";
            int rounded = (int)Math.Round(SavingsPercent);
            return rounded > 0 ? $"-{rounded}%" : string.Empty;
        }
    }

    public bool HasDiscountBadge => IsFree || SavingsPercent >= 1;

    public string SubtitleText => Kind == StoreOfferKind.FreeGiveaway && !string.IsNullOrWhiteSpace(EndDateText)
        ? $"{StoreName} • Ends {EndDateText}"
        : StoreName;

    public string ActionButtonText => IsFree ? "Claim in Browser" : "View on Store";
}