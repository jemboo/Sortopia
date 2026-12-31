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

    private static IEnumerable<GeometryDrawing> HistogramShapes(Drawing drawing)
    {
        if (drawing is GeometryDrawing shape) yield return shape;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var nested in HistogramShapes(child)) yield return nested;
    }

    [Fact]
    public void Histogram_saturation_uses_logarithmic_bin_counts_and_preserves_data() => Sta(() =>
    {
        var summary = Summary(0);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulCount = 28;
            row.SuccessFraction = 28d / 32;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                [new(40, 7, 4), new(45, 8, 8), new(50, 9, 16)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(55, 10, 4)]);
        }
        using var movie = SorterBinMovieViewModel.FromHistory(PoolSummaryFrames.Create(summary), gridLegend: new(true));
        var view = new SorterBinMovie { DataContext = movie, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(500, 380));
        view.Arrange(new Rect(0, 0, 500, 380));
        view.UpdateLayout();
        var plot = (EvolutionPlot)view.FindName("HistogramPlot");
        var legend = (GradientLegend)view.FindName("ColorLegend");
        var visits = movie.Visits;
        int Bins(Color color) => HistogramShapes(VisualTreeHelper.GetDrawing(plot)).Count(shape =>
            shape.Geometry is RectangleGeometry && shape.Brush is SolidColorBrush brush && brush.Color == color);

        Assert.Equal(1, Bins(Colors.Red));
        var cutoff = DragLegendThumb(legend, "MaximumSaturationSlider", .5);
        Assert.Equal(.5, plot.MaximumSaturation, 6);
        Assert.Contains("24", Assert.IsType<string>(cutoff.Tag));
        Assert.Equal(2, Bins(Colors.Red));
        Assert.Same(visits, movie.Visits);
        Assert.Equal(("12", "48"), (legend.MinimumLabel, legend.MaximumLabel));
        var counts = VisibleTickLabels(legend).Select(label => int.Parse(label.Text)).ToArray();
        Assert.True(counts.Length > 3);
        Assert.Equal(counts.Distinct().Order(), counts);
        AssertLegendTicks(legend, counts.Select(count => (count.ToString(), Math.Log(count / 12d) / Math.Log(4))).ToArray());
        DragLegendThumb(legend, "MaximumSaturationSlider", .75);
        DragMinimumCutoff(legend, .25);
        Assert.Equal(1, Bins(Colors.Lime));
        var lower = DragMinimumCutoff(legend, .5);
        Assert.Contains("24", Assert.IsType<string>(lower.Tag));
        Assert.Equal(2, Bins(Colors.Blue));
        Assert.Equal(1, Bins(Colors.Red));
    });

    [Fact]
    public void Grid_histogram_keeps_all_pool_axes_when_filtering_to_one_or_no_bins() => Sta(() =>
    {
        var summary = Summary(0, 10);
        foreach (var row in summary.Rows)
        {
            var pool = row.PoolIndex;
            row.SuccessfulCount = pool == 2 ? 0 : 8 + pool;
            row.SuccessFraction = row.SuccessfulCount / 32d;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(pool == 2 ? [] :
                [new(40 + row.Generation + 12 * pool, 7 + row.Generation + 5 * pool, row.SuccessfulCount)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                [new(70 + pool, 20 + pool, 32 - row.SuccessfulCount)]);
        }
        using var movie = SorterBinMovieViewModel.FromHistory(PoolSummaryFrames.Create(summary), gridLegend: new(true));
        var view = new SorterBinMovie { DataContext = movie, ShowDetails = false, ShowPlaybackControls = false };
        var plot = (EvolutionPlot)view.FindName("HistogramPlot");
        var legend = (GradientLegend)view.FindName("ColorLegend");
        view.Measure(new Size(540, 400));
        view.Arrange(new Rect(0, 0, 540, 400));
        view.UpdateLayout();
        IEnumerable<Geometry> Shapes() => HistogramShapes(VisualTreeHelper.GetDrawing(plot)).Select(shape => shape.Geometry);
        (Point, Point)[] Axes() => Shapes().OfType<LineGeometry>().Select(line => (line.StartPoint, line.EndPoint)).ToArray();
        Rect[] Squares() => Shapes().OfType<RectangleGeometry>().Select(square => square.Rect).OrderBy(rect => rect.Left).ToArray();

        var axes = Axes();
        var bins = Squares();
        Assert.True(axes.Length > 2);
        Assert.Equal(2, bins.Length);
        Assert.Equal(new Rect(7, 40, 15, 22), plot.AllBufferBounds);
        movie.SelectedPool = movie.PoolOptions[1];
        view.UpdateLayout();
        Assert.Equal(axes, Axes());
        Assert.Equal(bins[0], Assert.Single(Squares()));
        Assert.Equal(("8", "9"), (legend.MinimumLabel, legend.MaximumLabel));
        Assert.Equal("[ce:40, st:7, ct:8]", view.BinToolTipAt(new Point(bins[0].Left + bins[0].Width / 2, bins[0].Top + bins[0].Height / 2)));
        movie.SelectedPool = movie.PoolOptions[3];
        view.UpdateLayout();
        Assert.Equal(axes, Axes());
        Assert.Empty(Squares());
        Assert.Equal(Visibility.Visible, legend.Visibility);
        Assert.Equal(("8", "9"), (legend.MinimumLabel, legend.MaximumLabel));

        movie.SelectedPool = movie.PoolOptions[2];
        movie.SelectedGeneration = 10;
        view.UpdateLayout();
        Assert.Equal(axes, Axes());
        Assert.Equal(new Rect(7, 40, 15, 22), plot.AllBufferBounds);
        Assert.Equal(new Point(22, 62), Assert.Single(plot.Visits.Counts).Key);
        movie.SelectedHistogram = "Unsuccessful";
        view.UpdateLayout();
        Assert.Equal(new Rect(20, 70, 2, 2), plot.AllBufferBounds);
        Assert.Single(Squares());
        var unsuccessfulAxes = Axes();
        movie.SelectedPool = movie.PoolOptions[0];
        view.UpdateLayout();
        Assert.Equal(unsuccessfulAxes, Axes());
        Assert.Equal(3, Squares().Length);
    });

    [Fact]
    public void Grid_histogram_holds_the_endpoint_scale_and_clamps_intermediate_counts_during_playback() => Sta(() =>
    {
        var summary = Summary(0, 10, 20);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulCount = row.Generation == 20 ? 0 : 24;
            row.SuccessFraction = row.SuccessfulCount / 32d;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(row.Generation switch
            {
                0 => [new(40, 7, 4), new(45, 8, 8), new(50, 9, 12)],
                10 => [new(42, 8, 2), new(45, 8, 8), new(49, 9, 14)],
                _ => []
            });
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(55, 10, 32 - row.SuccessfulCount)]);
        }
        using var movie = SorterBinMovieViewModel.FromHistory(PoolSummaryFrames.Create(summary), gridLegend: new(true));
        var view = new SorterBinMovie { DataContext = movie, ShowDetails = false, ShowPlaybackControls = false };
        var plot = (EvolutionPlot)view.FindName("HistogramPlot");
        var legend = (GradientLegend)view.FindName("ColorLegend");
        void Layout()
        {
            view.Measure(new Size(500, 380));
            view.Arrange(new Rect(0, 0, 500, 380));
            view.UpdateLayout();
        }
        void CheckRange(string minimum, string maximum, Rect expectedBounds, params Color[] colors)
        {
            Layout();
            Assert.True(plot.FitToBins);
            Assert.Equal(expectedBounds, plot.AllBufferBounds);
            Assert.Equal(Visibility.Visible, legend.Visibility);
            Assert.Equal((minimum, maximum), (legend.MinimumLabel, legend.MaximumLabel));
            var squares = HistogramShapes(VisualTreeHelper.GetDrawing(plot))
                .Where(shape => shape.Geometry is RectangleGeometry && shape.Brush is not null).ToArray();
            Assert.Equal(movie.Visits.Counts.Count, squares.Length);
            foreach (var square in squares)
            {
                var center = new Point(square.Bounds.Left + square.Bounds.Width / 2, square.Bounds.Top + square.Bounds.Height / 2);
                Assert.NotNull(view.BinToolTipAt(center));
            }
            var fills = squares.Select(shape => Assert.IsType<SolidColorBrush>(shape.Brush).Color).ToArray();
            foreach (var color in colors) Assert.Contains(color, fills);
        }
        CheckRange("12", "36", new Rect(7, 40, 2, 10), Colors.Blue, Colors.Red);
        Assert.Equal((12L, 36L), (plot.FrequencyMinimum, plot.FrequencyMaximum));
        var visits = movie.Visits;
        DragMinimumCutoff(legend, .25);
        Assert.Same(visits, movie.Visits);
        Assert.Equal(.25, plot.MinimumSaturation, 6);
        var shade = (int)Math.Round(256 * (Math.Log(2) / Math.Log(3) - .25) / .75);
        Assert.Contains(HistogramShapes(VisualTreeHelper.GetDrawing(plot)), shape =>
            shape.Brush is SolidColorBrush fill && fill.Color == SpectralPalette.Shades[shade].Color);
        movie.KeepBinOnGenerationChange = true;
        var tracked = new Point(7, 40);
        movie.SelectBinCommand.Execute(tracked);
        movie.PlayPauseCommand.Execute(null);
        movie.AdvanceFrame();
        CheckRange("12", "36", new Rect(7, 40, 2, 10), Colors.Blue, Colors.Red, SpectralPalette.Shades[shade].Color);
        Assert.Equal(.25, movie.LegendScale.MinimumSaturation, 6);
        Assert.Equal(.25, plot.MinimumSaturation, 6);
        Assert.Equal(tracked, plot.SelectedPosition);
        Assert.Equal(0, movie.SelectedBinCount);
        Assert.DoesNotContain(HistogramShapes(VisualTreeHelper.GetDrawing(plot)),
            shape => shape.Geometry is RectangleGeometry && shape.Pen is not null);
        movie.AdvanceFrame();
        CheckRange("12", "36", new Rect(7, 40, 2, 10));
        Assert.Empty(plot.Visits.Counts);
        Assert.Null(plot.PointAt(new Point(plot.ActualWidth / 2, plot.ActualHeight / 2)));
        movie.SelectedGeneration = 0;
        CheckRange("12", "36", new Rect(7, 40, 2, 10), Colors.Blue, Colors.Red);
        Assert.Equal(12, movie.SelectedBinCount);
        Assert.Contains(HistogramShapes(VisualTreeHelper.GetDrawing(plot)),
            shape => shape.Geometry is RectangleGeometry && shape.Pen is not null);
        movie.SelectedGeneration = 20;
        movie.SelectedHistogram = "Unsuccessful";
        CheckRange("24", "96", new Rect(10, 55, 0, 0), Colors.Red);
        movie.SelectedGeneration = 0;
        CheckRange("24", "96", new Rect(10, 55, 0, 0), Colors.Blue);
    });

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
        var lightBlue = Color.FromRgb(66, 165, 245);
        Assert.Equal(lightBlue, EvolutionPlot.HistogramFrequencyLegend.GradientStops[0].Color);
        Assert.Equal(lightBlue, SpectralPalette.HistogramShades[0].Color);
        var cells = HistogramShapes(VisualTreeHelper.GetDrawing(plot)).Where(shape => shape.Geometry is RectangleGeometry).ToArray();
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
