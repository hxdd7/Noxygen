using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noxygen.Models;
using Noxygen.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace Noxygen.ViewModels;

public partial class StoreOffersViewModel : ObservableObject
{
    private readonly StoreOffersService _offersService = new();
    private List<StoreOffer> _allOffers = new();

    private static readonly string[] EditionNoiseKeywords =
    [
        "season pass", "upgrade", "pack", "dlc", "expansion"
    ];

    public ObservableCollection<StoreOffer> FreeOffers { get; } = new();
    public ObservableCollection<StoreOffer> SteamDeals { get; } = new();
    public ObservableCollection<StoreOffer> EpicDeals { get; } = new();
    public ObservableCollection<StoreOffer> GogDeals { get; } = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _hasFreeOffers;

    [ObservableProperty]
    private bool _hasNoSteamDeals;

    [ObservableProperty]
    private bool _hasNoEpicDeals;

    [ObservableProperty]
    private bool _hasNoGogDeals;

    [ObservableProperty]
    private bool _aaaOnly = true;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private int _freeCount;

    [ObservableProperty]
    private int _bigSaleCount;

    partial void OnAaaOnlyChanged(bool value) => ApplyFilters();
    partial void OnSearchQueryChanged(string value) => ApplyFilters();

    public async Task InitializeAsync()
    {
        if (_allOffers.Count == 0)
        {
            await LoadOffersAsync(forceRefresh: false);
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await LoadOffersAsync(forceRefresh: true);
    }

    private async Task LoadOffersAsync(bool forceRefresh)
    {
        if (IsLoading) return;

        IsLoading = true;
        HasError = false;
        StatusMessage = "Fetching top-rated freebies and 80%+ off deals...";

        try
        {
            var offers = await _offersService.GetOffersAsync(forceRefresh);
            _allOffers = offers.ToList();

            ApplyFilters();

            if (_allOffers.Count == 0)
            {
                HasError = true;
                StatusMessage = "Could not load offers right now. Please check your connection and try again.";
            }
            else
            {
                string modeLabel = AaaOnly ? "AAA & popular 80%+ deals" : "positively rated 80%+ deals";
                StatusMessage = $"{FreeCount} free right now • {BigSaleCount} {modeLabel}";
            }
        }
        catch (Exception ex)
        {
            HasError = true;
            StatusMessage = $"Unable to load store offers: {ex.Message}";
            ApplyFilters();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyFilters()
    {
        IEnumerable<StoreOffer> query = _allOffers;

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string term = SearchQuery.Trim();
            query = query.Where(o => o.Title.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();

        FreeOffers.Clear();
        foreach (var offer in filtered.Where(o => o.IsFree).OrderByDescending(o => o.PopularityScore))
        {
            FreeOffers.Add(offer);
        }

        IEnumerable<StoreOffer> eligibleSales = filtered
            .Where(o => !o.IsFree && o.SavingsPercent >= 80.0);

        if (AaaOnly)
        {
            eligibleSales = eligibleSales.Where(o =>
            {
                bool isEditionNoise = EditionNoiseKeywords.Any(k =>
                    o.Title.Contains(k, StringComparison.OrdinalIgnoreCase));

                if (isEditionNoise)
                    return false;

                bool isAaaPrice = o.NormalPrice >= 29.0m;
                bool isPopularHit = o.SteamRatingCount >= 10_000 && o.SteamRatingPercent >= 75;
                bool isAcclaimed = o.MetacriticScore >= 82;

                return isAaaPrice || isPopularHit || isAcclaimed;
            });
        }

        var salesList = eligibleSales.ToList();

        SteamDeals.Clear();
        foreach (var offer in salesList
                     .Where(o => o.Platform == StoreOfferPlatform.Steam)
                     .OrderByDescending(o => o.PopularityScore))
        {
            SteamDeals.Add(offer);
        }

        EpicDeals.Clear();
        foreach (var offer in salesList
                     .Where(o => o.Platform == StoreOfferPlatform.EpicGames)
                     .OrderByDescending(o => o.PopularityScore))
        {
            EpicDeals.Add(offer);
        }

        GogDeals.Clear();
        foreach (var offer in salesList
                     .Where(o => o.Platform == StoreOfferPlatform.Gog)
                     .OrderByDescending(o => o.PopularityScore))
        {
            GogDeals.Add(offer);
        }

        FreeCount = FreeOffers.Count;
        BigSaleCount = SteamDeals.Count + EpicDeals.Count + GogDeals.Count;

        if (_allOffers.Count > 0 && !HasError)
        {
            string modeLabel = AaaOnly ? "AAA & popular 80%+ deals" : "positively rated 80%+ deals";
            StatusMessage = $"{FreeCount} free right now • {BigSaleCount} {modeLabel}";
        }

        HasFreeOffers = FreeOffers.Count > 0;
        HasNoSteamDeals = !IsLoading && SteamDeals.Count == 0;
        HasNoEpicDeals = !IsLoading && EpicDeals.Count == 0;
        HasNoGogDeals = !IsLoading && GogDeals.Count == 0;
    }

    [RelayCommand]
    private async Task OpenOfferAsync(StoreOffer? offer)
    {
        if (offer == null) return;

        var directUri = await StoreOffersService.ResolveDirectLaunchUriAsync(offer);
        if (directUri != null)
        {
            await Windows.System.Launcher.LaunchUriAsync(directUri);
        }
    }

    [RelayCommand]
    private async Task OpenStoreHomeAsync(string? storeUrl)
    {
        if (StoreOffersService.IsSafeExternalUrl(storeUrl, out var safeUri) && safeUri != null)
        {
            await Windows.System.Launcher.LaunchUriAsync(safeUri);
        }
    }
}