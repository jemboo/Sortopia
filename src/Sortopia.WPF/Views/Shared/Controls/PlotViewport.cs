using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Sortopia.WPF.Views.Shared.Controls;

public sealed record PlotZoom(double Factor, string Label);

/// <summary>Fits a plot to its available space, with scrolling at larger zoom levels.</summary>
[ContentProperty(nameof(Plot))]
public sealed class PlotViewport : UserControl
{
    public static IReadOnlyList<PlotZoom> ZoomLevels { get; } = Array.AsReadOnly<PlotZoom>([
        new(1, "Fit"), new(1.25, "125%"), new(1.5, "150%"), new(2, "200%"),
        new(3, "300%"), new(4, "400%"), new(8, "800%"), new(16, "1600%")]);

    public static readonly DependencyProperty PlotProperty = DependencyProperty.Register(nameof(Plot),
        typeof(FrameworkElement), typeof(PlotViewport), new PropertyMetadata(null, (sender, args) =>
            ((PlotViewport)sender).host.Child = (FrameworkElement?)args.NewValue));
    public static readonly DependencyProperty SelectedZoomProperty = DependencyProperty.Register(nameof(SelectedZoom),
        typeof(PlotZoom), typeof(PlotViewport), new FrameworkPropertyMetadata(ZoomLevels[0],
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (sender, _) => ((PlotViewport)sender).UpdateZoom()));
    public static readonly DependencyProperty PreferredHeightProperty = DependencyProperty.Register(nameof(PreferredHeight),
        typeof(double), typeof(PlotViewport), new FrameworkPropertyMetadata(300d, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is double height && double.IsFinite(height) && height > 0);

    public FrameworkElement? Plot { get => (FrameworkElement?)GetValue(PlotProperty); set => SetValue(PlotProperty, value); }
    public PlotZoom SelectedZoom { get => (PlotZoom)GetValue(SelectedZoomProperty); set => SetValue(SelectedZoomProperty, value); }
    public double PreferredHeight { get => (double)GetValue(PreferredHeightProperty); set => SetValue(PreferredHeightProperty, value); }

    private readonly Border host = new();
    private readonly ScrollViewer viewport;

    public PlotViewport()
    {
        Focusable = false;
        ClipToBounds = true;
        MinHeight = 90;
        viewport = new ScrollViewer {
            Content = host, CanContentScroll = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Content = viewport;
        viewport.ScrollChanged += (_, args) =>
        {
            if (args.ViewportWidthChange != 0 || args.ViewportHeightChange != 0) UpdateExtent();
        };
        SizeChanged += (_, _) => UpdateExtent();
    }

    // General inspector pages place plots in a StackPanel; keep a useful default height there.
    protected override Size MeasureOverride(Size constraint) => base.MeasureOverride(new Size(
        double.IsFinite(constraint.Width) ? constraint.Width : 500,
        double.IsFinite(constraint.Height) ? constraint.Height : PreferredHeight));

    private void UpdateZoom()
    {
        var fit = SelectedZoom.Factor == 1;
        viewport.HorizontalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        viewport.VerticalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        UpdateExtent();
        if (fit) { viewport.ScrollToHorizontalOffset(0); viewport.ScrollToVerticalOffset(0); }
    }

    private void UpdateExtent()
    {
        if (viewport.ViewportWidth <= 0 || viewport.ViewportHeight <= 0) return;
        // Resize the plot itself so labels stay crisp and its hit testing uses the rendered coordinates.
        host.Width = viewport.ViewportWidth * SelectedZoom.Factor;
        host.Height = viewport.ViewportHeight * SelectedZoom.Factor;
    }
}
