using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.Permutations;
using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    [Fact]
    public void Grid_saturates_five_percent_of_displayed_pools_and_occupied_squares_independently() => Sta(() =>
    {
        var lattice = SorterPoolLattice.create([12, 10], MapModule.OfSeq(Enumerable.Range(0, 120)
            .Select(i => Tuple.Create(PoolId(i), latticePoint.create([i % 12, i / 12])))));
        var rows = Enumerable.Range(0, 120).Select(i =>
        {
            var row = Row(0, i);
            row.MinimumCeLength = 40 + i;
            row.SuccessfulCount = i < 60 ? i + 1 : i < 100 ? 1 : 0;
            row.MemberCount = Math.Max(1, row.SuccessfulCount);
            row.SuccessFraction = i < 100 ? 1 : 0;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                i < 100 ? [new(40 + i % 60, 7, row.SuccessfulCount)] : []);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(i < 100 ? [] : [new(999, 15, 1)]);
            return row;
        }).ToArray();
        var history = PoolSummaryFrames.Create(new(TestsId, rows, FSharpOption<sorterPoolLattice>.Some(lattice)));
        using var grid = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var movie = SorterBinMovieViewModel.FromHistory(history, new(true));
        var blue = SpectralPalette.Shades[0];
        var red = SpectralPalette.Shades[^1];
        Assert.Equal(100, grid.Cells.Count(c => c.Value.HasValue));
        Assert.Equal(5, grid.Cells.Count(c => c.Value is double value && grid.ColorFor(value).Fill == blue));
        Assert.Equal(5, grid.Cells.Count(c => c.Value is double value && grid.ColorFor(value).Fill == red));
        Assert.Equal(4d / 99, grid.LegendScale.MinimumSaturation, 6);
        Assert.Equal(95d / 99, grid.LegendScale.MaximumSaturation, 6);

        var view = new SorterBinMovie { DataContext = movie, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(800, 400));
        view.Arrange(new Rect(0, 0, 800, 400));
        view.UpdateLayout();
        var plot = (EvolutionPlot)view.FindName("HistogramPlot");
        var squares = HistogramShapes(VisualTreeHelper.GetDrawing(plot))
            .Where(shape => shape.Geometry is RectangleGeometry && shape.Brush is not null).ToArray();
        Assert.Equal(60, squares.Length);
        Assert.Equal(3, squares.Count(square => square.Brush == blue));
        Assert.Equal(3, squares.Count(square => square.Brush == red));
    });

    [Theory]
    [InlineData(2, 3, 5)]
    [InlineData(3, 3, 6)]
    [InlineData(4, 4, 4)]
    [InlineData(8, 2, 8)]
    public void Grid_saturation_uses_the_nearest_whole_group_of_tied_values(int high, int next, int expected) => Sta(() =>
    {
        double[] values = [.. Enumerable.Repeat(0d, 100 - high - next),
            .. Enumerable.Repeat(1d, next), .. Enumerable.Repeat(1e15, high)];
        var scale = new LegendColorScale(true);
        scale.SetRange(0, 1e15, integers: true);
        scale.AdjustForGeneration(0, PoolMetricRange.Read(values.Select(x => (double?)x)));
        Assert.Equal(expected, values.Count(x => LatticePalette.GradientColor(
            scale.Range.PositionOf(x), scale.MinimumSaturation, scale.MaximumSaturation).Fill.Color == Colors.Red));
        scale.AdjustForGeneration(1, PoolMetricRange.Read(values.Select(x => (double?)(1e15 - x))));
        Assert.Equal(expected, values.Count(x => LatticePalette.GradientColor(
            scale.Range.PositionOf(1e15 - x), scale.MinimumSaturation, scale.MaximumSaturation).Fill.Color == Colors.Blue));
    });

    // Two cells at each end of a 40-cell frame. Keep the outermost values
    // fixed while moving the interior to opposite ends of the range.
    private static sorterPoolSummarySet MovingCutoffSummary()
    {
        var lattice = SorterPoolLattice.create([8, 5], MapModule.OfSeq(Enumerable.Range(0, 40)
            .Select(i => Tuple.Create(PoolId(i), latticePoint.create([i % 8, i / 8])))));
        int[][] lengths = [[10, 10, 30, 50, 50], [10, 11, 15, 19, 50], [10, 41, 45, 49, 50]];
        int[][] powers = [[0, 0, 5, 10, 10], [0, 6, 7, 8, 10], [0, 1, 3, 5, 10]];
        var rows = Enumerable.Range(0, 3).SelectMany(frame => Enumerable.Range(0, 40).Select(i =>
        {
            var row = Row(frame * 5, i);
            var group = i switch { 0 => 0, 1 => 1, 38 => 3, 39 => 4, _ => 2 };
            row.MinimumCeLength = lengths[frame][group];
            row.MemberCount = row.SuccessfulCount = 1 << powers[frame][group];
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                [new(60 + i, 7, row.SuccessfulCount)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
            return row;
        })).ToArray();
        return new(TestsId, rows, FSharpOption<sorterPoolLattice>.Some(lattice));
    }

    [Fact]
    public void Grid_legends_recalculate_both_cutoffs_with_unchanged_endpoints() => Sta(() =>
    {
        var history = PoolSummaryFrames.Create(MovingCutoffSummary());
        using var grid = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var movie = SorterBinMovieViewModel.FromHistory(history, new(true));
        using var sync = new GridSelectionSynchronization(grid, movie);
        var map = new ToroidalLatticeView { DataContext = grid, ShowDetails = false, ShowPlaybackControls = false };
        var histogram = new SorterBinMovie { DataContext = movie, ShowDetails = false, ShowPlaybackControls = false };
        void Layout()
        {
            foreach (var view in new UserControl[] { map, histogram })
            {
                view.Measure(new Size(600, 450));
                view.Arrange(new Rect(0, 0, 600, 450));
                view.UpdateLayout();
            }
        }
        Layout();
        var gridLegend = (GradientLegend)map.FindName("ColorLegend");
        var histogramLegend = (GradientLegend)histogram.FindName("ColorLegend");
        var plot = (EvolutionPlot)histogram.FindName("HistogramPlot");
        void Check(GradientLegend legend, double low, double high)
        {
            Assert.Equal(low, ((Slider)legend.FindName("MinimumSaturationSlider")).Value, 6);
            Assert.Equal(high, ((Slider)legend.FindName("MaximumSaturationSlider")).Value, 6);
        }
        Check(gridLegend, 0, 1);
        Check(histogramLegend, 0, 1);
        grid.PlayPauseCommand.Execute(null);
        grid.AdvanceFrame();
        Layout();
        Assert.Equal(5, movie.SelectedGeneration);
        Assert.Equal((10d, 50d), (grid.Minimum, grid.Maximum));
        Assert.Equal((1L, 1024L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        Check(gridLegend, .025, .225);
        Check(histogramLegend, .6, .8);
        Assert.Equal(Colors.Lime, grid.ColorFor(15).Fill.Color);
        Assert.Equal(.6, plot.MinimumSaturation, 6);
        Assert.Equal(.8, plot.MaximumSaturation, 6);

        DragMinimumCutoff(gridLegend, .1);
        DragLegendThumb(histogramLegend, "MaximumSaturationSlider", .9);
        grid.UpdateHistory(history);
        movie.UpdateHistory(history);
        Check(gridLegend, .1, .225);
        Check(histogramLegend, .6, .9);
        movie.SelectedGeneration = 10;
        Layout();
        Check(gridLegend, .775, .975);
        Check(histogramLegend, .1, .5);
        Assert.Equal(Colors.Lime, grid.ColorFor(45).Fill.Color);
    });

    [Fact]
    public void Grid_auto_fit_handles_sparse_constant_and_large_distributions() => Sta(() =>
    {
        var scale = new LegendColorScale(true);
        int generation = 0;
        void Fit(params double[] values)
        {
            var range = PoolMetricRange.Read(values.Select(v => (double?)v));
            scale.SetRange(range.Minimum, range.Maximum, integers: false);
            scale.AdjustForGeneration(generation++, range);
            Assert.True(scale.MinimumSaturation < scale.MaximumSaturation);
        }
        Fit(Enumerable.Range(0, 10000).Select(i => (double)i * i).ToArray());
        Assert.Equal(Math.Pow(499d / 9999, 2), scale.MinimumSaturation, 8);
        Assert.Equal(Math.Pow(9500d / 9999, 2), scale.MaximumSaturation, 8);
        foreach (var values in new double[][] { [], [8], [2, 2, 2], [7, 8], [-double.MaxValue, 0, double.MaxValue] })
        {
            scale.MinimumSaturation = .2;
            scale.MaximumSaturation = .7;
            Fit(values);
            Assert.Equal((0d, 1d), (scale.MinimumSaturation, scale.MaximumSaturation));
        }
    });
}
