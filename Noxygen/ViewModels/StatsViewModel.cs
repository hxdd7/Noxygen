using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Noxygen.Models;
using Noxygen.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.ViewManagement;
using Brush = Microsoft.UI.Xaml.Media.Brush;
using Color = Windows.UI.Color;

namespace Noxygen.ViewModels;

public enum StatsTimePeriod
{
    LastWeek = 0,
    LastMonth = 1,
    LastYear = 2,
    AllTime = 3
}

public partial class StatsViewModel : ObservableObject
{
    private const double BaseCellSize = 17.0;
    private const double MaxCellSize = 26.0;
    private const double BaseCellSpacing = 4.0;
    private const double MaxCellSpacing = 7.0;
    private const double DefaultChartPlotHeight = 152.0;

    private static readonly DayOfWeek[] OrderedWeekdays =
    {
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    };

    private static readonly string[] ShortWeekdayLabels =
    {
        "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"
    };

    private readonly PlaytimeTrackerService _trackerService = new();
    private readonly GameDataService _dataService = new();
    private readonly UISettings _uiSettings = new();
    private readonly DispatcherQueue _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

    private List<PlaytimeSession> _allSessions = new();
    private List<Game> _allGames = new();
    private ElementTheme _currentTheme = ElementTheme.Default;
    private Color? _themeAccentColor;
    private DateTime _inspectedDate = DateTime.Today;
    private DateTime? _pinnedDate;
    private double _viewportWidth;
    private double _chartPlotHeight = DefaultChartPlotHeight;

    [ObservableProperty]
    private StatsTimePeriod _selectedTimePeriod = StatsTimePeriod.LastWeek;

    [ObservableProperty]
    private string _totalPlaytimeFormatted = "0 mins";

    [ObservableProperty]
    private string _averageDailyFormatted = "0 mins";

    [ObservableProperty]
    private int _totalSessionsCount;

    [ObservableProperty]
    private string _favoriteGameTitle = "None yet";

    [ObservableProperty]
    private string _allTimeFavoriteSubtitle = "All-time top: None yet";

    [ObservableProperty]
    private string _periodFavoriteGameTitle = "None yet";

    [ObservableProperty]
    private string _averageSessionFormatted = "0 mins";

    [ObservableProperty]
    private string _longestSessionFormatted = "0 mins";

    [ObservableProperty]
    private string _gamingStreakFormatted = "0 days";

    private string _mostActiveDayFormatted = "—";
    public string MostActiveDayFormatted
    {
        get => _mostActiveDayFormatted;
        set => SetProperty(ref _mostActiveDayFormatted, value);
    }

    [ObservableProperty]
    private bool _isLastWeekPeriod = true;

    [ObservableProperty]
    private string _lastWeekSpanLabel = "Last wk (Thu–Sun)";

    [ObservableProperty]
    private string _currentWeekSpanLabel = "This wk (Mon–Wed)";

    [ObservableProperty]
    private GridLength _priorWindowColSpanLeft = new(3, GridUnitType.Star);

    [ObservableProperty]
    private GridLength _priorWindowColSpanRight = new(4, GridUnitType.Star);

    [ObservableProperty]
    private string _peakWeekdayText = "Peak: —";

    [ObservableProperty]
    private string _weekdayScaleText = "Scale: 0 mins max avg";

    [ObservableProperty]
    private string _weekdayScaleMaxText = "0 mins";

    [ObservableProperty]
    private string _weekdayScaleMidText = "0 mins";

    [ObservableProperty]
    private string _heatmapSummaryText = "0 playtime in the last year";

    [ObservableProperty]
    private string _selectedDayTitle = "Today";

    [ObservableProperty]
    private string _selectedDaySubtitle = DateTime.Today.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string _selectedDayTotalFormatted = "0 mins";

    [ObservableProperty]
    private bool _isSelectedDayEmpty = true;

    [ObservableProperty]
    private bool _showTodayButton;

    [ObservableProperty]
    private double _heatmapCellSize = BaseCellSize;

    [ObservableProperty]
    private double _heatmapCellSpacing = BaseCellSpacing;

    [ObservableProperty]
    private double _heatmapMonthSlotWidth = BaseCellSize + BaseCellSpacing;

    [ObservableProperty]
    private Brush _heatEmptyBrush = new SolidColorBrush(Colors.Transparent);

    [ObservableProperty]
    private Brush _heatUnder30MinBrush = new SolidColorBrush(Color.FromArgb(36, 76, 194, 255));

    [ObservableProperty]
    private Brush _heatLevel1Brush = new SolidColorBrush(Color.FromArgb(78, 76, 194, 255));

    [ObservableProperty]
    private Brush _heatLevel2Brush = new SolidColorBrush(Color.FromArgb(128, 76, 194, 255));

    [ObservableProperty]
    private Brush _heatLevel3Brush = new SolidColorBrush(Color.FromArgb(176, 76, 194, 255));

    [ObservableProperty]
    private Brush _heatLevel4Brush = new SolidColorBrush(Color.FromArgb(218, 76, 194, 255));

    [ObservableProperty]
    private Brush _heatLevel5Brush = new SolidColorBrush(Color.FromArgb(255, 76, 194, 255));

    public ObservableCollection<HeatmapDayCell> HeatmapDays { get; } = new();
    public ObservableCollection<HeatmapMonthItem> HeatmapMonths { get; } = new();
    public ObservableCollection<DayGamePlayItem> SelectedDayGames { get; } = new();
    public ObservableCollection<GamePlayStatItem> TopPlayedGames { get; } = new();
    public ObservableCollection<WeekdayBarItem> WeekdayBars { get; } = new();
    public ObservableCollection<RecentSessionItem> RecentSessions { get; } = new();

    public StatsViewModel()
    {
        for (int i = 0; i < OrderedWeekdays.Length; i++)
        {
            WeekdayBars.Add(new WeekdayBarItem
            {
                DayLabel = ShortWeekdayLabels[i],
                Minutes = 0,
                ActiveDayCount = 0,
                BarHeight = 0,
                TooltipText = $"{ShortWeekdayLabels[i]}: No playtime recorded"
            });
        }

        UpdateLastWeekSplitIndicator();
        UpdateAccentScaleBrushes();
        _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
    }

    private void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        _dispatcherQueue?.TryEnqueue(() =>
        {
            UpdateAccentScaleBrushes();
            if (_allSessions.Count > 0 || HeatmapDays.Count > 0)
            {
                BuildRollingLastYearHeatmap();
                SelectHeatmapDay(_inspectedDate, isFromHover: true);
            }
        });
    }

    partial void OnSelectedTimePeriodChanged(StatsTimePeriod value)
    {
        RecalculateStats();
    }

    public void SetChartPlotHeight(double height)
    {
        if (height <= 0 || Math.Abs(height - _chartPlotHeight) < 1.0)
        {
            return;
        }

        _chartPlotHeight = height;
        var filteredSessions = FilterSessionsByPeriod(
            _allSessions.Where(s => s != null && s.Duration.TotalMinutes >= 1),
            SelectedTimePeriod);
        BuildWeekdayBars(filteredSessions);
    }

    public void SetHeatmapViewportWidth(double width)
    {
        if (width <= 0 || Math.Abs(width - _viewportWidth) < 1.0)
        {
            return;
        }

        _viewportWidth = width;
        if (_allSessions.Count > 0 || HeatmapDays.Count > 0)
        {
            BuildRollingLastYearHeatmap();
            SelectHeatmapDay(_inspectedDate, isFromHover: true);
        }
    }

    public async Task InitializeAsync(ElementTheme theme = ElementTheme.Default, Color? accentColor = null)
    {
        _currentTheme = theme;
        if (accentColor.HasValue)
        {
            _themeAccentColor = accentColor.Value;
        }

        _pinnedDate = null;
        _allSessions = await _trackerService.LoadSessionsAsync() ?? new List<PlaytimeSession>();
        _allGames = await _dataService.LoadGamesAsync() ?? new List<Game>();

        UpdateAccentScaleBrushes();
        RecalculateStats();
        BuildRollingLastYearHeatmap();
        SelectHeatmapDay(DateTime.Today, isFromHover: false);
    }

    public void RefreshHeatmapTheme(ElementTheme theme, Color? accentColor = null)
    {
        _currentTheme = theme;
        if (accentColor.HasValue)
        {
            _themeAccentColor = accentColor.Value;
        }

        UpdateAccentScaleBrushes();
        if (_allSessions.Count > 0 || HeatmapDays.Count > 0)
        {
            BuildRollingLastYearHeatmap();
            SelectHeatmapDay(_inspectedDate, isFromHover: false);
        }
    }

    private void UpdateAccentScaleBrushes()
    {
        bool isDark = _currentTheme == ElementTheme.Dark ||
            (_currentTheme == ElementTheme.Default && Microsoft.UI.Xaml.Application.Current?.RequestedTheme == ApplicationTheme.Dark);

        Color accent = GetCurrentAccentColor();

        if (Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var subtleObj) == true &&
            subtleObj is Brush)
        {
            HeatEmptyBrush = new SolidColorBrush(Colors.Transparent);
        }
        else
        {
            HeatEmptyBrush = isDark
                ? new SolidColorBrush(Color.FromArgb(255, 42, 42, 42))
                : new SolidColorBrush(Color.FromArgb(255, 226, 226, 226));
        }

        HeatUnder30MinBrush = new SolidColorBrush(Color.FromArgb(36, accent.R, accent.G, accent.B));
        HeatLevel1Brush = new SolidColorBrush(Color.FromArgb(78, accent.R, accent.G, accent.B));
        HeatLevel2Brush = new SolidColorBrush(Color.FromArgb(128, accent.R, accent.G, accent.B));
        HeatLevel3Brush = new SolidColorBrush(Color.FromArgb(176, accent.R, accent.G, accent.B));
        HeatLevel4Brush = new SolidColorBrush(Color.FromArgb(218, accent.R, accent.G, accent.B));
        HeatLevel5Brush = new SolidColorBrush(Color.FromArgb(255, accent.R, accent.G, accent.B));
    }

    public void SelectHeatmapDay(DateTime date, bool isFromHover = false)
    {
        DateTime targetDate = date.Date;

        if (!isFromHover)
        {
            _pinnedDate = (_pinnedDate.HasValue && _pinnedDate.Value == targetDate && targetDate != DateTime.Today)
                ? DateTime.Today
                : targetDate;

            if (_pinnedDate.Value == DateTime.Today)
            {
                _pinnedDate = null;
            }
        }

        _inspectedDate = targetDate;
        ShowTodayButton = _inspectedDate != DateTime.Today;

        bool isDark = _currentTheme == ElementTheme.Dark ||
            (_currentTheme == ElementTheme.Default && Microsoft.UI.Xaml.Application.Current?.RequestedTheme == ApplicationTheme.Dark);

        Brush highlightBrush = isDark
            ? new SolidColorBrush(Color.FromArgb(95, 203, 213, 225))
            : new SolidColorBrush(Color.FromArgb(105, 71, 85, 105));

        var transparentBrush = new SolidColorBrush(Colors.Transparent);

        foreach (var cell in HeatmapDays)
        {
            cell.SelectionBorderBrush = (cell.IsInSelectedYear && cell.Date == _inspectedDate)
                ? highlightBrush
                : transparentBrush;
        }

        SelectedDayTitle = _inspectedDate == DateTime.Today
            ? "Today"
            : _inspectedDate == DateTime.Today.AddDays(-1)
                ? "Yesterday"
                : _inspectedDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

        SelectedDaySubtitle = _inspectedDate.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture);

        var daySessions = _allSessions
            .Where(s => s != null && s.Duration.TotalMinutes >= 1 && s.StartTime.Date == _inspectedDate)
            .ToList();

        SelectedDayGames.Clear();

        if (daySessions.Count == 0)
        {
            SelectedDayTotalFormatted = "0 mins";
            IsSelectedDayEmpty = true;
            return;
        }

        double dayTotalMins = daySessions.Sum(s => s.Duration.TotalMinutes);
        SelectedDayTotalFormatted = FormatPlaytime(dayTotalMins);
        IsSelectedDayEmpty = false;

        var groupedGames = daySessions
            .GroupBy(s => s.GameTitle)
            .Select(g =>
            {
                double mins = g.Sum(s => s.Duration.TotalMinutes);
                var matchedGame = _allGames.FirstOrDefault(
                    game => string.Equals(game.Title, g.Key, StringComparison.OrdinalIgnoreCase));

                return new DayGamePlayItem
                {
                    Title = g.Key,
                    Minutes = mins,
                    PlaytimeFormatted = FormatPlaytime(mins),
                    IconUrl = matchedGame?.IconUrl ?? string.Empty
                };
            })
            .OrderByDescending(x => x.Minutes)
            .ToList();

        foreach (var item in groupedGames)
        {
            SelectedDayGames.Add(item);
        }
    }

    private void UpdateResponsiveCellMetrics(int columnCount)
    {
        if (columnCount <= 1 || _viewportWidth <= 0)
        {
            HeatmapCellSize = BaseCellSize;
            HeatmapCellSpacing = BaseCellSpacing;
            HeatmapMonthSlotWidth = BaseCellSize + BaseCellSpacing;
            return;
        }

        double baseStride = BaseCellSize + BaseCellSpacing;
        double baseTotalWidth = (columnCount * baseStride) - BaseCellSpacing;

        if (_viewportWidth <= baseTotalWidth)
        {
            HeatmapCellSize = BaseCellSize;
            HeatmapCellSpacing = BaseCellSpacing;
            HeatmapMonthSlotWidth = baseStride;
            return;
        }

        double targetStride = Math.Floor(_viewportWidth / columnCount);
        double maxStride = MaxCellSize + MaxCellSpacing;
        double clampedStride = Math.Clamp(targetStride, baseStride, maxStride);

        double spacing = Math.Clamp(Math.Floor(clampedStride * 0.22), BaseCellSpacing, MaxCellSpacing);
        double cellSize = Math.Max(BaseCellSize, clampedStride - spacing);

        HeatmapCellSize = cellSize;
        HeatmapCellSpacing = spacing;
        HeatmapMonthSlotWidth = cellSize + spacing;
    }

    private void BuildRollingLastYearHeatmap()
    {
        HeatmapDays.Clear();
        HeatmapMonths.Clear();

        UpdateAccentScaleBrushes();

        DateTime endDate = DateTime.Today;
        DateTime startDate = endDate.AddYears(-1);

        var rangeSessions = _allSessions
            .Where(s => s != null && s.Duration.TotalMinutes >= 1)
            .Where(s => s.StartTime.Date >= startDate && s.StartTime.Date <= endDate)
            .ToList();

        double totalMinutesInRange = rangeSessions.Sum(s => s.Duration.TotalMinutes);
        HeatmapSummaryText = $"{FormatPlaytime(totalMinutesInRange)} in the last year";

        var minutesByDate = rangeSessions
            .GroupBy(s => s.StartTime.Date)
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Duration.TotalMinutes));

        DateTime gridStart = startDate.AddDays(-(int)startDate.DayOfWeek);
        DateTime lastWeekStart = endDate.AddDays(-(int)endDate.DayOfWeek);

        Color accentColor = GetCurrentAccentColor();

        var columns = new List<(DateTime WeekStart, List<HeatmapDayCell> Cells)>();
        for (DateTime weekStart = gridStart; weekStart <= lastWeekStart; weekStart = weekStart.AddDays(7))
        {
            var colCells = new List<HeatmapDayCell>(7);
            for (int dayOffset = 0; dayOffset < 7; dayOffset++)
            {
                DateTime date = weekStart.AddDays(dayOffset);
                if (date > endDate)
                {
                    break;
                }

                bool inRange = date >= startDate && date <= endDate;
                double mins = inRange && minutesByDate.TryGetValue(date, out var m) ? m : 0;

                string tooltip = !inRange
                    ? string.Empty
                    : mins > 0
                        ? $"{FormatPlaytime(mins)} on {date:MMM d, yyyy}"
                        : $"No playtime on {date:MMM d, yyyy}";

                Brush fillBrush = !inRange
                    ? new SolidColorBrush(Colors.Transparent)
                    : CreateTierBrush(mins, accentColor);

                colCells.Add(new HeatmapDayCell
                {
                    Date = date,
                    Minutes = mins,
                    IsInSelectedYear = inRange,
                    FillBrush = fillBrush,
                    CellOpacity = !inRange ? 0.0 : 1.0,
                    CellSize = HeatmapCellSize,
                    CellSpacing = HeatmapCellSpacing,
                    TooltipText = tooltip
                });
            }

            if (colCells.Count > 0)
            {
                columns.Add((weekStart, colCells));
            }
        }

        UpdateResponsiveCellMetrics(columns.Count);

        foreach (var (_, colCells) in columns)
        {
            foreach (var cell in colCells)
            {
                cell.CellSize = HeatmapCellSize;
                cell.CellSpacing = HeatmapCellSpacing;
            }
        }

        int lastLabeledMonth = -1;
        for (int colIdx = 0; colIdx < columns.Count; colIdx++)
        {
            DateTime weekStart = columns[colIdx].WeekStart;
            DateTime representativeDay = weekStart < startDate ? startDate : weekStart;

            if (representativeDay.Month != lastLabeledMonth)
            {
                HeatmapMonths.Add(new HeatmapMonthItem
                {
                    Label = representativeDay.ToString("MMM", CultureInfo.InvariantCulture),
                    SlotWidth = HeatmapMonthSlotWidth,
                    AlignRight = false
                });
                lastLabeledMonth = representativeDay.Month;
            }
            else
            {
                HeatmapMonths.Add(new HeatmapMonthItem
                {
                    Label = string.Empty,
                    SlotWidth = HeatmapMonthSlotWidth,
                    AlignRight = false
                });
            }

            foreach (var cell in columns[colIdx].Cells)
            {
                HeatmapDays.Add(cell);
            }
        }
    }

    private Color GetCurrentAccentColor()
    {
        if (_themeAccentColor.HasValue)
        {
            return _themeAccentColor.Value;
        }

        if (Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue("AccentFillColorDefaultBrush", out var brushObj) == true &&
            brushObj is SolidColorBrush solidBrush)
        {
            return solidBrush.Color;
        }

        try
        {
            return _uiSettings.GetColorValue(UIColorType.Accent);
        }
        catch
        {
            return Color.FromArgb(255, 76, 194, 255);
        }
    }

    private Brush CreateTierBrush(double minutes, Color accentColor)
    {
        if (minutes <= 0)
        {
            return HeatEmptyBrush;
        }

        if (minutes < 30)
        {
            return HeatUnder30MinBrush;
        }

        byte alpha = minutes switch
        {
            < 60 => 78,
            < 120 => 128,
            < 180 => 176,
            < 240 => 218,
            _ => 255
        };

        return new SolidColorBrush(Color.FromArgb(alpha, accentColor.R, accentColor.G, accentColor.B));
    }

    private List<PlaytimeSession> FilterSessionsByPeriod(IEnumerable<PlaytimeSession> sessions, StatsTimePeriod period)
    {
        var validSessions = sessions
            .Where(s => s != null && s.Duration.TotalMinutes >= 1)
            .ToList();

        if (validSessions.Count == 0 || period == StatsTimePeriod.AllTime)
        {
            return validSessions;
        }

        DateTime now = DateTime.Now;
        DateTime cutoff = period switch
        {
            StatsTimePeriod.LastWeek => now.AddDays(-7),
            StatsTimePeriod.LastMonth => now.AddMonths(-1),
            StatsTimePeriod.LastYear => now.AddYears(-1),
            _ => DateTime.MinValue
        };

        DateTime firstPlaytime = validSessions.Min(s => s.StartTime);
        DateTime effectiveStart = cutoff < firstPlaytime ? firstPlaytime : cutoff;

        return validSessions
            .Where(s => s.StartTime >= effectiveStart && s.StartTime <= now)
            .ToList();
    }

    private void UpdateLastWeekSplitIndicator()
    {
        int todayIndex = Array.IndexOf(OrderedWeekdays, DateTime.Today.DayOfWeek);
        if (todayIndex < 0)
        {
            todayIndex = 0;
        }

        int splitIndex = (todayIndex + 1) % 7;
        int currentWeekCols = splitIndex;
        int lastWeekCols = 7 - splitIndex;

        CurrentWeekSpanLabel = currentWeekCols > 0
            ? $"This wk ({ShortWeekdayLabels[0]}{(currentWeekCols > 1 ? $"–{ShortWeekdayLabels[currentWeekCols - 1]}" : "")})"
            : string.Empty;

        LastWeekSpanLabel = lastWeekCols > 0
            ? $"Last wk ({ShortWeekdayLabels[splitIndex]}{(lastWeekCols > 1 ? $"–{ShortWeekdayLabels[6]}" : "")})"
            : string.Empty;

        PriorWindowColSpanLeft = new GridLength(Math.Max(0, currentWeekCols), GridUnitType.Star);
        PriorWindowColSpanRight = new GridLength(Math.Max(0, lastWeekCols), GridUnitType.Star);
    }

    private void RecalculateStats()
    {
        IsLastWeekPeriod = SelectedTimePeriod == StatsTimePeriod.LastWeek;
        UpdateLastWeekSplitIndicator();

        var validAllSessions = _allSessions
            .Where(s => s != null && s.Duration.TotalMinutes >= 1)
            .ToList();

        var allTimeGrouped = validAllSessions
            .GroupBy(s => s.GameTitle)
            .Select(g => new
            {
                Title = g.Key,
                TotalMinutes = g.Sum(s => s.Duration.TotalMinutes)
            })
            .OrderByDescending(x => x.TotalMinutes)
            .FirstOrDefault();

        FavoriteGameTitle = allTimeGrouped?.Title ?? "No sessions recorded";
        AllTimeFavoriteSubtitle = allTimeGrouped != null
            ? $"All-time top: {allTimeGrouped.Title}"
            : "All-time top: None yet";

        GamingStreakFormatted = FormatStreak(CalculateCurrentStreak(validAllSessions));

        RecentSessions.Clear();
        foreach (var session in validAllSessions.OrderByDescending(s => s.StartTime).Take(6))
        {
            var matchedGame = _allGames.FirstOrDefault(
                g => string.Equals(g.Title, session.GameTitle, StringComparison.OrdinalIgnoreCase));

            RecentSessions.Add(new RecentSessionItem
            {
                GameTitle = session.GameTitle,
                IconUrl = matchedGame?.IconUrl ?? string.Empty,
                DurationFormatted = FormatPlaytime(session.Duration.TotalMinutes),
                WhenFormatted = FormatRelativeDay(session.StartTime.Date)
            });
        }

        var filteredSessions = FilterSessionsByPeriod(validAllSessions, SelectedTimePeriod);

        if (filteredSessions.Count == 0)
        {
            TotalPlaytimeFormatted = "0 mins";
            AverageDailyFormatted = "0 mins";
            AverageSessionFormatted = "0 mins";
            LongestSessionFormatted = "0 mins";
            MostActiveDayFormatted = "—";
            TotalSessionsCount = 0;
            PeriodFavoriteGameTitle = "No sessions in period";
            PeakWeekdayText = "Peak: —";
            WeekdayScaleText = "Scale: 0 mins max avg";
            WeekdayScaleMaxText = "0 mins";
            WeekdayScaleMidText = "0 mins";
            TopPlayedGames.Clear();
            BuildWeekdayBars(Array.Empty<PlaytimeSession>());
            return;
        }

        TotalSessionsCount = filteredSessions.Count;

        double totalMinutes = filteredSessions.Sum(s => s.Duration.TotalMinutes);
        TotalPlaytimeFormatted = FormatPlaytime(totalMinutes);

        int divisorDays = SelectedTimePeriod switch
        {
            StatsTimePeriod.LastWeek => 7,
            StatsTimePeriod.LastMonth => 30,
            StatsTimePeriod.LastYear => 365,
            _ => Math.Max(1, (DateTime.Today - filteredSessions.Min(s => s.StartTime.Date)).Days + 1)
        };

        AverageDailyFormatted = FormatPlaytime(totalMinutes / divisorDays);
        AverageSessionFormatted = FormatPlaytime(totalMinutes / filteredSessions.Count);
        LongestSessionFormatted = FormatPlaytime(filteredSessions.Max(s => s.Duration.TotalMinutes));

        var bestSingleDay = filteredSessions
            .GroupBy(s => s.StartTime.Date)
            .Select(g => new
            {
                Date = g.Key,
                TotalMinutes = g.Sum(s => s.Duration.TotalMinutes)
            })
            .OrderByDescending(x => x.TotalMinutes)
            .ThenByDescending(x => x.Date)
            .FirstOrDefault();

        MostActiveDayFormatted = bestSingleDay != null && bestSingleDay.TotalMinutes > 0
            ? $"{FormatPlaytime(bestSingleDay.TotalMinutes)} · {bestSingleDay.Date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}"
            : "—";

        BuildWeekdayBars(filteredSessions);

        var grouped = filteredSessions
            .GroupBy(s => s.GameTitle)
            .Select(g =>
            {
                double totalMins = g.Sum(s => s.Duration.TotalMinutes);
                var matchedGame = _allGames.FirstOrDefault(
                    game => string.Equals(game.Title, g.Key, StringComparison.OrdinalIgnoreCase));

                double share = totalMinutes > 0 ? totalMins / totalMinutes : 0;

                return new GamePlayStatItem
                {
                    Title = g.Key,
                    TotalMinutes = totalMins,
                    TotalHoursFormatted = FormatPlaytime(totalMins),
                    SessionCount = g.Count(),
                    SharePercent = (int)Math.Round(share * 100),
                    ShareRatio = share > 0 ? Math.Clamp(share, 0.02, 1.0) : 0.0,
                    ShareBarWidth = Math.Max(6, share * 360),
                    IconUrl = matchedGame?.IconUrl ?? string.Empty
                };
            })
            .OrderByDescending(x => x.TotalMinutes)
            .ToList();

        PeriodFavoriteGameTitle = grouped.FirstOrDefault()?.Title ?? "No sessions in period";

        TopPlayedGames.Clear();
        foreach (var item in grouped)
        {
            TopPlayedGames.Add(item);
        }
    }

    private void BuildWeekdayBars(IEnumerable<PlaytimeSession> sessions)
    {
        if (WeekdayBars.Count != OrderedWeekdays.Length)
        {
            WeekdayBars.Clear();
            for (int i = 0; i < OrderedWeekdays.Length; i++)
            {
                WeekdayBars.Add(new WeekdayBarItem { DayLabel = ShortWeekdayLabels[i] });
            }
        }

        var minutesByCalendarDate = sessions
            .Where(s => s != null && s.Duration.TotalMinutes >= 1)
            .GroupBy(s => s.StartTime.Date)
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Duration.TotalMinutes));

        var averagesByDay = new Dictionary<DayOfWeek, (double AvgMins, int ActiveDays)>();

        foreach (var dow in OrderedWeekdays)
        {
            var activeDayTotals = minutesByCalendarDate
                .Where(kvp => kvp.Key.DayOfWeek == dow && kvp.Value > 0)
                .Select(kvp => kvp.Value)
                .ToList();

            int activeDays = activeDayTotals.Count;
            double avgMins = activeDays > 0 ? activeDayTotals.Average() : 0.0;
            averagesByDay[dow] = (avgMins, activeDays);
        }

        double maxAvgMins = OrderedWeekdays.Max(d => averagesByDay[d].AvgMins);
        double scaleMaxMins = maxAvgMins;

        WeekdayScaleMaxText = scaleMaxMins > 0 ? FormatPlaytime(scaleMaxMins) : "0 mins";
        WeekdayScaleMidText = scaleMaxMins > 0 ? FormatPlaytime(scaleMaxMins * 0.5) : "0 mins";
        WeekdayScaleText = maxAvgMins > 0
            ? $"Scale: {FormatPlaytime(maxAvgMins)} max avg"
            : "Scale: 0 mins max avg";

        var peakEntry = OrderedWeekdays
            .Select(d => new { Day = d, averagesByDay[d].AvgMins, averagesByDay[d].ActiveDays })
            .OrderByDescending(x => x.AvgMins)
            .FirstOrDefault();

        PeakWeekdayText = (peakEntry != null && peakEntry.AvgMins > 0)
            ? $"Peak: {CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(peakEntry.Day)} ({FormatPlaytime(peakEntry.AvgMins)} avg)"
            : "Peak: —";

        double maxBarHeight = Math.Max(40.0, _chartPlotHeight - 8.0);

        for (int i = 0; i < OrderedWeekdays.Length; i++)
        {
            var dow = OrderedWeekdays[i];
            var (avgMins, activeDays) = averagesByDay[dow];

            double height = scaleMaxMins > 0 && avgMins > 0
                ? Math.Max(6.0, (avgMins / scaleMaxMins) * maxBarHeight)
                : 0.0;

            string fullDayName = CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(dow);
            WeekdayBars[i].Minutes = avgMins;
            WeekdayBars[i].ActiveDayCount = activeDays;
            WeekdayBars[i].BarHeight = height;
            WeekdayBars[i].TooltipText = activeDays > 0
                ? $"{fullDayName}: {FormatPlaytime(avgMins)} avg ({activeDays} {(activeDays == 1 ? "active day" : "active days")})"
                : $"{fullDayName}: No playtime recorded";
        }
    }

    private static int CalculateCurrentStreak(IEnumerable<PlaytimeSession> sessions)
    {
        var activeDates = sessions
            .Select(s => s.StartTime.Date)
            .ToHashSet();

        if (activeDates.Count == 0)
        {
            return 0;
        }

        DateTime cursor = activeDates.Contains(DateTime.Today)
            ? DateTime.Today
            : (activeDates.Contains(DateTime.Today.AddDays(-1)) ? DateTime.Today.AddDays(-1) : DateTime.MinValue);

        if (cursor == DateTime.MinValue)
        {
            return 0;
        }

        int streak = 0;
        while (activeDates.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    private static string FormatStreak(int days) =>
        days == 1 ? "1 day" : $"{days} days";

    private static string FormatRelativeDay(DateTime date)
    {
        if (date == DateTime.Today) return "Today";
        if (date == DateTime.Today.AddDays(-1)) return "Yesterday";
        return date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    public static string FormatPlaytime(double totalMinutes)
    {
        if (totalMinutes <= 0)
        {
            return "0 mins";
        }

        if (totalMinutes < 60)
        {
            return $"{Math.Max(1, Math.Round(totalMinutes))} mins";
        }

        double totalHours = totalMinutes / 60.0;

        if (totalHours >= 24)
        {
            int days = (int)(totalHours / 24);
            int remainingHours = (int)(totalHours % 24);
            return remainingHours > 0
                ? $"{days} {(days == 1 ? "day" : "days")} {remainingHours} hrs"
                : $"{days} {(days == 1 ? "day" : "days")}";
        }

        return $"{Math.Round(totalHours, 1)} hrs";
    }
}

public class HeatmapMonthItem
{
    public string Label { get; set; } = string.Empty;
    public double SlotWidth { get; set; } = 21.0;
    public bool AlignRight { get; set; }

    public TextAlignment AlignRightTextAlignment =>
        AlignRight ? TextAlignment.Right : TextAlignment.Left;

    public HorizontalAlignment AlignRightHorizontalAlignment =>
        AlignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public Thickness LabelMargin =>
        AlignRight ? new Thickness(-4, 0, 0, 0) : new Thickness(0);
}

public partial class HeatmapDayCell : ObservableObject
{
    public DateTime Date { get; set; }
    public double Minutes { get; set; }
    public bool IsInSelectedYear { get; set; }
    public Brush FillBrush { get; set; } = new SolidColorBrush(Colors.Transparent);
    public double CellOpacity { get; set; } = 1.0;
    public double CellSize { get; set; } = 17.0;
    public double CellSpacing { get; set; } = 4.0;
    public string TooltipText { get; set; } = string.Empty;

    [ObservableProperty]
    private Brush _selectionBorderBrush = new SolidColorBrush(Colors.Transparent);
}

public class DayGamePlayItem
{
    public string Title { get; set; } = string.Empty;
    public double Minutes { get; set; }
    public string PlaytimeFormatted { get; set; } = "0 mins";
    public string IconUrl { get; set; } = string.Empty;
    public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);
    public bool ShowFallbackIcon => !HasIcon;
}

public partial class WeekdayBarItem : ObservableObject
{
    public string DayLabel { get; set; } = string.Empty;
    public double Minutes { get; set; }
    public int ActiveDayCount { get; set; }

    [ObservableProperty]
    private string _tooltipText = string.Empty;

    [ObservableProperty]
    private double _barHeight;
}

public class RecentSessionItem
{
    public string GameTitle { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string DurationFormatted { get; set; } = "0 mins";
    public string WhenFormatted { get; set; } = string.Empty;
    public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);
    public bool ShowFallbackIcon => !HasIcon;
}

public class GamePlayStatItem
{
    public string Title { get; set; } = string.Empty;
    public double TotalMinutes { get; set; }
    public string TotalHoursFormatted { get; set; } = "0 mins";
    public int SessionCount { get; set; }
    public int SharePercent { get; set; }
    public double ShareRatio { get; set; }
    public double ShareBarWidth { get; set; }
    public string IconUrl { get; set; } = string.Empty;
    public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);
    public bool ShowFallbackIcon => !HasIcon;
    public string SessionsFormatted => $"{SessionCount} {(SessionCount == 1 ? "session" : "sessions")}";
    public string MetaSummaryFormatted => $"{SessionsFormatted} · {SharePercent}% of playtime";
}