using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.Views.Shared.Controls;

public partial class GradientLegend : UserControl
{
    public static readonly DependencyProperty MinimumLabelProperty = DependencyProperty.Register(
        nameof(MinimumLabel), typeof(string), typeof(GradientLegend), new PropertyMetadata(""));
    public static readonly DependencyProperty MaximumLabelProperty = DependencyProperty.Register(
        nameof(MaximumLabel), typeof(string), typeof(GradientLegend), new PropertyMetadata(""));

    public string MinimumLabel { get => (string)GetValue(MinimumLabelProperty); set => SetValue(MinimumLabelProperty, value); }
    public string MaximumLabel { get => (string)GetValue(MaximumLabelProperty); set => SetValue(MaximumLabelProperty, value); }

    public GradientLegend() => InitializeComponent();

    private void EndpointSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the end marks centered on the bar as the number of digits changes.
        Scale.Margin = new Thickness(FirstTick.ActualWidth / 2, 0, LastTick.ActualWidth / 2, 0);
    }

    private void ResetThumb(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not Slider { DataContext: LegendColorScale scale }) return;
        if (sender == MinimumSaturationSlider) scale.MinimumSaturation = 0;
        else scale.MaximumSaturation = 1;
        e.Handled = true;
    }
}

public sealed class LegendTicksConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [LegendRange range, double width] || width <= 0) return Array.Empty<LegendTick>();
        // Budget room for the digits and a gap. The panel measures each actual label.
        var spacing = range.WholeNumbers ? 28 : 38;
        return range.CreateTicks(Math.Clamp((int)(width / spacing), 2, 64));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Center labels on their scale positions without imposing a minimum width on the pane.</summary>
public sealed class LegendTickPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(0, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Each end label extends halfway into the bar. Leave space for both before
        // deciding which intermediate labels fit.
        const double gap = 8;
        var ends = ItemsControl.GetItemsOwner(this).Margin;
        var nextLeft = ends.Left + gap;
        var rightLimit = finalSize.Width - ends.Right - gap;
        foreach (ContentPresenter child in InternalChildren)
        {
            var tick = (LegendTick)child.Content;
            var width = child.DesiredSize.Width;
            var left = tick.Position * finalSize.Width - width / 2;
            var fits = left >= nextLeft && left + width <= rightLimit;
            child.Visibility = fits ? Visibility.Visible : Visibility.Hidden;
            if (fits) nextLeft = left + width + gap;
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
        }
        return finalSize;
    }
}
