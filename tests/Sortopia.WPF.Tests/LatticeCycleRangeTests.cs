using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    [Theory]
    [InlineData(10.25)]
    [InlineData(-100.25)]
    public void Fractional_cycle_ignores_large_outliers_and_wraps_in_both_directions(double minimum)
    {
        var summary = Summary(0, 10);
        double[] values = [minimum, minimum, minimum + 2, 1000000.25, 2000000.25, 3000000.25];
        for (var index = 0; index < values.Length; index++) summary.Rows[index].MeanScore = values[index];
        using var model = new ToroidalLatticeViewModel(summary);
        model.SelectedMetric = model.Metrics[5];
        Assert.True(model.UsesFractionalCycle);
        Assert.Equal(minimum, model.Minimum); Assert.Equal(3000000.25, model.Maximum);
        Assert.Equal((minimum + 2).ToString("F2"), model.LegendMaximumLabel);
        Assert.Equal("Cycle range: ", model.LegendRangeTitle);
        Assert.Equal(12, model.LegendSteps.Count);
        foreach (var step in model.LegendSteps)
        {
            Assert.Equal(step.Value.ToString("F2"), step.Label);
            Assert.InRange(step.Value, minimum, minimum + 2);
            Assert.Same(step.Color, model.ColorFor(step.Value));
        }
        foreach (var value in new[] { minimum, minimum + .25, minimum + 1, minimum + 1.5 })
            foreach (var cycles in new[] { -100, -1, 1, 1000000 })
                Assert.Same(model.ColorFor(value), model.ColorFor(value + cycles * 2));
        foreach (var value in new[] { 1e20, double.MaxValue })
            Assert.Same(model.ColorFor(Math.Ceiling(minimum / 2) * 2), model.ColorFor(value));
        var legend = model.LegendSteps;
        model.SelectedGeneration = 10;
        Assert.Same(legend, model.LegendSteps);
    }

    [Fact]
    public void Fractional_percentile_weights_samples_and_deduplicates_overlapping_batches()
    {
        var summary = Summary(0, 10, 20);
        double[] values = [1.25, 1.25, 2.25, 200.25, 300.25, 400.25, 3.25, 4.25, 10000.25];
        for (var index = 0; index < values.Length; index++) summary.Rows[index].MeanScore = values[index];
        PoolSummaryFrames Batch(params int[] generations) => PoolSummaryFrames.Create(new(TestsId,
            summary.Rows.Where(row => generations.Contains(row.Generation)).ToArray(), summary.Lattice), Token);
        var first = Batch(0, 10);
        var combined = PoolSummaryFrames.Merge(first, Batch(10, 20), Token);
        Assert.Equal(2.25, first.Ranges[5].LowerHalfMaximum);
        Assert.Equal(4.25, combined.Ranges[5].LowerHalfMaximum);
        Assert.Equal(PoolSummaryFrames.Create(summary, Token).Ranges[5].LowerHalfMaximum, combined.Ranges[5].LowerHalfMaximum);
        Assert.Same(first.Frames[0], combined.Frames[0]);
        using var model = ToroidalLatticeViewModel.FromHistory(first);
        model.SelectedMetric = model.Metrics[5]; model.SelectedGeneration = 10;
        model.UpdateHistory(combined);
        Assert.Equal(10, model.SelectedGeneration);
        Assert.Equal(4.25.ToString("F2"), model.LegendMaximumLabel);

        // Empty pools do not participate in the percentile.
        foreach (var row in summary.Rows.Where(row => row.PoolIndex == 0))
        {
            row.MemberCount = 0; row.SuccessfulCount = 0; row.SuccessFraction = 0; row.MeanScore = -1000.5;
        }
        model.UpdateSummary(summary);
        Assert.Equal(1.25, model.Minimum);
        Assert.Equal(4.25.ToString("F2"), model.LegendMaximumLabel);
    }

    [Fact]
    public void Flat_lower_halves_and_constant_fractional_values_have_a_defined_cycle()
    {
        var range = PoolMetricRange.Read([2.25, 2.25, 2.25, 2.75, 10000.25]);
        Assert.Equal(2.25, range.LowerHalfMaximum);
        Assert.Equal(2.75, range.CycleMaximum);
        Assert.Equal(2.25, PoolMetricRange.Read([2.25]).CycleMaximum);
        Assert.False(PoolMetricRange.Read([]).HasValues);
        var summary = Summary(0);
        foreach (var row in summary.Rows) row.MeanScore = 2.25;
        using var model = new ToroidalLatticeViewModel(summary);
        model.SelectedMetric = model.Metrics[5];
        Assert.Single(model.LegendSteps);
        Assert.Same(model.LegendSteps[0].Color, model.ColorFor(2.25));
    }

    [Fact]
    public void Histogram_lowest_count_uses_the_legends_light_blue_even_for_a_single_count() => Sta(() =>
    {
        var summary = Summary(0);
        foreach (var row in summary.Rows)
        {
            row.MemberCount = 1; row.SuccessfulCount = 1;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(40 + row.PoolIndex, 8, 1)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        using var model = new SorterBinMovieViewModel(summary);
        var view = new SorterBinMovie { DataContext = model };
        view.Measure(new Size(650, 570)); view.Arrange(new Rect(0, 0, 650, 570)); view.UpdateLayout();
        var plot = (EvolutionPlot)view.FindName("HistogramPlot");
        Assert.True(plot.UseLightBlueMinimum);
        var lightBlue = Color.FromRgb(100, 181, 246);
        Assert.Equal(lightBlue, EvolutionPlot.HistogramFrequencyLegend.GradientStops[0].Color);
        Assert.Equal(lightBlue, SpectralPalette.HistogramShades[0].Color);
        static IEnumerable<GeometryDrawing> Shapes(Drawing drawing)
        {
            if (drawing is GeometryDrawing shape) yield return shape;
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children)
                    foreach (var nested in Shapes(child)) yield return nested;
        }
        var cells = Shapes(VisualTreeHelper.GetDrawing(plot)).Where(shape => shape.Geometry is RectangleGeometry).ToArray();
        Assert.Equal(3, cells.Length);
        Assert.All(cells, shape => Assert.Equal(lightBlue, Assert.IsType<SolidColorBrush>(shape.Brush).Color));
        if (Environment.GetEnvironmentVariable("SORTOPIA_CYCLIC_PREVIEW") is { Length: > 0 } preview)
        {
            var bitmap = new RenderTargetBitmap(650, 570, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(Path.GetDirectoryName(preview)!, "histogram.png")); encoder.Save(output);
        }
    });
}
