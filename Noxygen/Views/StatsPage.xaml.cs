using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Noxygen.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Windows.UI;

namespace Noxygen.Views;

public sealed partial class StatsPage : Page
{
    private const double WideLayoutMinWidth = 620;
    private const double SplitPanelsMinWidth = 960;
    private const double RightColumnSideBySideWidth = 400;

    private bool _userHasScrolledHeatmap;
    private bool _isSyncingScrollBar;
    private bool _isProgrammaticHeatmapScroll;

    public StatsViewModel ViewModel { get; } = new();

    public StatsPage()
    {
        this.InitializeComponent();
        this.DataContext = ViewModel;
        this.SizeChanged += OnPageSizeChanged;
        this.ActualThemeChanged += OnActualThemeChanged;
        HeatmapHorizontalScrollViewer.Loaded += OnHeatmapScrollViewerLoaded;
        HeatmapHorizontalScrollViewer.SizeChanged += OnHeatmapScrollViewerSizeChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.TopPlayedGames.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(RefreshAllShareBarWidths);
        SyncHeatmapGridSpacing();
    }

    private void OnChartPlotGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0)
        {
            ViewModel.SetChartPlotHeight(e.NewSize.Height);
        }
    }

    private Color? GetProbeAccentColor()
    {
        return HeatmapAccentProbe?.Background is SolidColorBrush brush
            ? brush.Color
            : null;
    }

    private void SyncHeatmapGridSpacing()
    {
        if (HeatmapUniformGridLayout == null) return;

        HeatmapUniformGridLayout.MinRowSpacing = ViewModel.HeatmapCellSpacing;
        HeatmapUniformGridLayout.MinColumnSpacing = ViewModel.HeatmapCellSpacing;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatsViewModel.HeatmapCellSpacing))
        {
            DispatcherQueue.TryEnqueue(SyncHeatmapGridSpacing);
        }
        else if (e.PropertyName == nameof(StatsViewModel.SelectedTimePeriod))
        {
            DispatcherQueue.TryEnqueue(RefreshAllShareBarWidths);
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayouts(e.NewSize.Width);
        _userHasScrolledHeatmap = false;
        ScheduleScrollToEndIfNeeded();
        RefreshAllShareBarWidths();
    }

    private void OnHeatmapScrollViewerLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.SetHeatmapViewportWidth(HeatmapHorizontalScrollViewer.ActualWidth);
        SyncHeatmapGridSpacing();
        _userHasScrolledHeatmap = false;
        ScheduleScrollToEndIfNeeded();
    }

    private void OnHeatmapScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewModel.SetHeatmapViewportWidth(e.NewSize.Width);
        SyncHeatmapGridSpacing();
        _userHasScrolledHeatmap = false;
        ScheduleScrollToEndIfNeeded();
    }

    private void OnHeatmapHorizontalViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_isSyncingScrollBar && HeatmapHorizontalScrollBar != null)
        {
            _isSyncingScrollBar = true;
            try
            {
                HeatmapHorizontalScrollBar.Value = HeatmapHorizontalScrollViewer.HorizontalOffset;
            }
            finally
            {
                _isSyncingScrollBar = false;
            }
        }

        if (!_isProgrammaticHeatmapScroll && !e.IsIntermediate)
        {
            _userHasScrolledHeatmap = true;
        }
    }

    private void OnHeatmapHorizontalScrollBarScroll(object sender, ScrollEventArgs e)
    {
        if (_isSyncingScrollBar || HeatmapHorizontalScrollViewer == null) return;

        _userHasScrolledHeatmap = true;
        _isSyncingScrollBar = true;
        try
        {
            HeatmapHorizontalScrollViewer.ChangeView(e.NewValue, null, null, disableAnimation: true);
        }
        finally
        {
            _isSyncingScrollBar = false;
        }
    }

    private void SyncHeatmapScrollBar()
    {
        if (HeatmapHorizontalScrollBar == null || HeatmapHorizontalScrollViewer == null) return;

        double scrollableWidth = Math.Max(0, HeatmapHorizontalScrollViewer.ScrollableWidth);
        _isSyncingScrollBar = true;
        try
        {
            HeatmapHorizontalScrollBar.Maximum = scrollableWidth;
            HeatmapHorizontalScrollBar.ViewportSize = HeatmapHorizontalScrollViewer.ViewportWidth;
            HeatmapHorizontalScrollBar.Value = Math.Clamp(HeatmapHorizontalScrollViewer.HorizontalOffset, 0, scrollableWidth);
            HeatmapHorizontalScrollBar.Visibility = scrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _isSyncingScrollBar = false;
        }
    }

    private void ScheduleScrollToEndIfNeeded()
    {
        if (_userHasScrolledHeatmap || HeatmapHorizontalScrollViewer == null) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_userHasScrolledHeatmap || HeatmapHorizontalScrollViewer == null) return;

            HeatmapHorizontalScrollViewer.UpdateLayout();
            double maxOffset = HeatmapHorizontalScrollViewer.ScrollableWidth;
            if (maxOffset > 0)
            {
                _isProgrammaticHeatmapScroll = true;
                try
                {
                    HeatmapHorizontalScrollViewer.ChangeView(maxOffset, null, null, disableAnimation: true);
                }
                finally
                {
                    _isProgrammaticHeatmapScroll = false;
                }
            }

            SyncHeatmapScrollBar();
        });
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.RefreshHeatmapTheme(this.ActualTheme, GetProbeAccentColor());
            ScheduleScrollToEndIfNeeded();
        });
    }

    private void OnHeatmapCellPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HeatmapDayCell cell } && cell.IsInSelectedYear)
        {
            ViewModel.SelectHeatmapDay(cell.Date, isFromHover: true);
        }
    }

    private void OnHeatmapCellTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HeatmapDayCell cell } && cell.IsInSelectedYear)
        {
            ViewModel.SelectHeatmapDay(cell.Date, isFromHover: false);
        }
    }

    private void OnResetToTodayClicked(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectHeatmapDay(DateTime.Today, isFromHover: false);
    }

    private void OnLeaderboardElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is FrameworkElement element)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                foreach (var trackGrid in FindChildren<Grid>(element))
                {
                    if (trackGrid.Tag is GamePlayStatItem && trackGrid.Children.FirstOrDefault() is Border)
                    {
                        UpdateShareBarFillWidth(trackGrid);
                    }
                }
            });
        }
    }

    private void OnShareBarTrackLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Grid trackGrid)
        {
            UpdateShareBarFillWidth(trackGrid);
        }
    }

    private void OnShareBarTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Grid trackGrid)
        {
            UpdateShareBarFillWidth(trackGrid);
        }
    }

    private void RefreshAllShareBarWidths()
    {
        if (LeaderboardCard == null) return;

        foreach (var trackGrid in FindChildren<Grid>(LeaderboardCard))
        {
            if (trackGrid.Tag is GamePlayStatItem && trackGrid.Children.FirstOrDefault() is Border)
            {
                UpdateShareBarFillWidth(trackGrid);
            }
        }
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (var desc in FindChildren<T>(child))
            {
                yield return desc;
            }
        }
    }

    private static void UpdateShareBarFillWidth(Grid trackGrid)
    {
        if (trackGrid.Children.FirstOrDefault() is not Border fillBorder)
            return;

        fillBorder.Width = 0;

        GamePlayStatItem? item = trackGrid.Tag as GamePlayStatItem ?? trackGrid.DataContext as GamePlayStatItem;
        if (item == null || item.ShareRatio <= 0)
            return;

        double trackWidth = trackGrid.ActualWidth;
        if (trackWidth <= 0)
            return;

        double targetWidth = trackWidth * Math.Clamp(item.ShareRatio, 0.0, 1.0);
        fillBorder.Width = Math.Clamp(targetWidth, 2.0, trackWidth);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _userHasScrolledHeatmap = false;
        UpdateResponsiveLayouts(this.ActualWidth);
        await ViewModel.InitializeAsync(this.ActualTheme, GetProbeAccentColor());
        if (ChartPlotGrid.ActualHeight > 0)
        {
            ViewModel.SetChartPlotHeight(ChartPlotGrid.ActualHeight);
        }
        SyncHeatmapGridSpacing();
        ScheduleScrollToEndIfNeeded();
        DispatcherQueue.TryEnqueue(RefreshAllShareBarWidths);
    }

    private void UpdateResponsiveLayouts(double width)
    {
        if (width <= 0) return;

        bool isWide = width >= WideLayoutMinWidth;
        SummaryCardsWideGrid.Visibility = isWide ? Visibility.Visible : Visibility.Collapsed;
        SummaryCardsNarrowStack.Visibility = isWide ? Visibility.Collapsed : Visibility.Visible;

        bool isSideBySide = width >= SplitPanelsMinWidth;

        ConfigureSplitPanel(
            ActivityRightCol,
            WeekdayActivityCard,
            SessionInsightsCard,
            isSideBySide,
            rightWidth: RightColumnSideBySideWidth);

        ConfigureSplitPanel(
            HeatmapRightCol,
            HeatmapCard,
            DayDetailsCard,
            isSideBySide,
            rightWidth: RightColumnSideBySideWidth);

        ConfigureSplitPanel(
            RecentSessionsCol,
            LeaderboardCard,
            RecentSessionsCard,
            isSideBySide,
            rightWidth: RightColumnSideBySideWidth);
    }

    private static void ConfigureSplitPanel(
        ColumnDefinition rightColumn,
        FrameworkElement leftElement,
        FrameworkElement rightElement,
        bool isSideBySide,
        double rightWidth)
    {
        if (isSideBySide)
        {
            rightColumn.Width = new GridLength(rightWidth);
            Grid.SetRow(leftElement, 0);
            Grid.SetColumn(leftElement, 0);
            Grid.SetColumnSpan(leftElement, 1);

            Grid.SetRow(rightElement, 0);
            Grid.SetColumn(rightElement, 1);
            Grid.SetColumnSpan(rightElement, 1);
        }
        else
        {
            rightColumn.Width = new GridLength(0);
            Grid.SetRow(leftElement, 0);
            Grid.SetColumn(leftElement, 0);
            Grid.SetColumnSpan(leftElement, 2);

            Grid.SetRow(rightElement, 1);
            Grid.SetColumn(rightElement, 0);
            Grid.SetColumnSpan(rightElement, 2);
        }
    }
}