using System.Windows;
using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.Views.Shared.Controls;

public partial class SorterBinMovie : UserControl
{
    private readonly HistogramBinToolTip binTip;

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
        binTip = new(HistogramPlot, PlotViewport);
        Unloaded += (_, _) => (DataContext as SorterBinMovieViewModel)?.Pause();
        IsVisibleChanged += (_, _) => { if (!IsVisible) (DataContext as SorterBinMovieViewModel)?.Pause(); };
        DataContextChanged += (_, e) => (e.OldValue as SorterBinMovieViewModel)?.Pause();
    }

    internal string? BinToolTipAt(Point mouse) => binTip.TextAt(mouse);
}
