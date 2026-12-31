using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Sortopia.WPF.Views.Shared.Controls;

// All squares share one visual, so moving between bins doesn't trigger a new element hover.
internal sealed class HistogramBinToolTip
{
    private readonly EvolutionPlot plot;
    private readonly ToolTip tip = new() { Placement = PlacementMode.RelativePoint, IsHitTestVisible = false };

    internal HistogramBinToolTip(EvolutionPlot plot, PlotViewport viewport)
    {
        this.plot = plot;
        tip.PlacementTarget = plot;
        plot.MouseMove += (_, e) => Update(e.GetPosition(plot));
        plot.MouseLeave += (_, _) => tip.IsOpen = false;
        plot.TargetUpdated += (_, _) => Refresh();
        viewport.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Refresh()));
        plot.IsVisibleChanged += (_, _) => { if (!plot.IsVisible) tip.IsOpen = false; };
    }

    private void Refresh()
    {
        if (plot.IsMouseOver) Update(Mouse.GetPosition(plot));
    }

    internal string? TextAt(Point mouse) =>
        plot.PointAt(mouse) is { } bin && plot.Visits.Counts.TryGetValue(bin, out var count)
            ? string.Create(CultureInfo.InvariantCulture, $"[ce:{bin.Y:0}, st:{bin.X:0}, ct:{count}]")
            : null;

    private void Update(Point mouse)
    {
        if (TextAt(mouse) is not { } text)
        {
            tip.IsOpen = false;
            return;
        }
        if (tip.IsOpen && Equals(tip.Content, text)) return;
        tip.Content = text;
        tip.HorizontalOffset = mouse.X + 12;
        tip.VerticalOffset = mouse.Y + 16;
        tip.IsOpen = true;
    }
}
