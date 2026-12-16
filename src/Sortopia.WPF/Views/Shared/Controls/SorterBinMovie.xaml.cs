using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.Views.Shared.Controls;

public partial class SorterBinMovie : UserControl
{
    private readonly ToolTip binTip = new() { Placement = PlacementMode.RelativePoint, IsHitTestVisible = false };

    public static readonly DependencyProperty ShowDetailsProperty = DependencyProperty.Register(
        nameof(ShowDetails), typeof(bool), typeof(SorterBinMovie), new PropertyMetadata(true));
    public bool ShowDetails { get => (bool)GetValue(ShowDetailsProperty); set => SetValue(ShowDetailsProperty, value); }
    public static readonly DependencyProperty ShowPlaybackControlsProperty = DependencyProperty.Register(
        nameof(ShowPlaybackControls), typeof(bool), typeof(SorterBinMovie), new PropertyMetadata(true));
    public bool ShowPlaybackControls
    {
        get => (bool)GetValue(ShowPlaybackControlsProperty);
        set => SetValue(ShowPlaybackControlsProperty, value);
    }
    public SorterBinMovie()
    {
        InitializeComponent();
        // All squares share one visual, so moving between bins doesn't trigger a new element hover.
        binTip.PlacementTarget = HistogramPlot;
        HistogramPlot.MouseMove += (_, e) => UpdateBinTip(e.GetPosition(HistogramPlot));
        HistogramPlot.MouseLeave += (_, _) => binTip.IsOpen = false;
        HistogramPlot.TargetUpdated += (_, _) => RefreshBinTip();
        PlotViewport.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => RefreshBinTip()));
        HistogramPlot.IsVisibleChanged += (_, _) => { if (!HistogramPlot.IsVisible) binTip.IsOpen = false; };
        Unloaded += (_, _) => (DataContext as SorterBinMovieViewModel)?.Pause();
        IsVisibleChanged += (_, _) => { if (!IsVisible) (DataContext as SorterBinMovieViewModel)?.Pause(); };
        DataContextChanged += (_, e) => (e.OldValue as SorterBinMovieViewModel)?.Pause();
    }

    private void RefreshBinTip()
    {
        if (HistogramPlot.IsMouseOver) UpdateBinTip(Mouse.GetPosition(HistogramPlot));
    }

    internal string? BinToolTipAt(Point mouse) =>
        HistogramPlot.PointAt(mouse) is { } bin && HistogramPlot.Visits.Counts.TryGetValue(bin, out var count)
            ? string.Create(CultureInfo.InvariantCulture, $"[ce:{bin.Y:0}, st:{bin.X:0}, ct:{count}]")
            : null;

    private void UpdateBinTip(Point mouse)
    {
        if (BinToolTipAt(mouse) is not { } text)
        {
            binTip.IsOpen = false;
            return;
        }
        if (binTip.IsOpen && Equals(binTip.Content, text)) return;
        binTip.Content = text;
        binTip.HorizontalOffset = mouse.X + 12;
        binTip.VerticalOffset = mouse.Y + 16;
        binTip.IsOpen = true;
    }
}
