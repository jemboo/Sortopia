using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    [Fact]
    public void Rectangle_filters_both_populations_bin_highlights_and_snapshot_networks() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(Path.GetDirectoryName(fixture.SummaryPath)!, fixture.SummaryPath);
        var map = model.Lattice!;
        var histogram = model.BinMovie!;
        var diagram = new ToroidalLatticeDiagram { Model = map };
        diagram.Measure(new Size(400, 400));
        diagram.Arrange(new Rect(0, 0, 400, 400));
        foreach (var population in histogram.HistogramKinds)
        {
            histogram.SelectedHistogram = population;
            var bin = histogram.Visits.Counts.First();
            histogram.SelectBinCommand.Execute(bin.Key);
            await model.PendingGridSnapshot;
            Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
            map.SelectRegion(new Int32Rect(0, 0, 2, 1));
            await model.GridBinNetworks.PendingPreview;
            Assert.Equal(bin.Key, histogram.SelectedPosition);
            Assert.Equal(bin.Value * 2 / 3, histogram.SelectedBinCount);
            Assert.True(map.HighlightedPoolIds!.SetEquals([PoolId(0), PoolId(1)]));
            Assert.Equal(histogram.SelectedBinCount, model.GridBinNetworks.Members.Count);
            Assert.All(model.GridBinNetworks.Members, member => Assert.Contains(member.PoolId, map.HighlightedPoolIds));
            Assert.Contains("Highlighted pools 2", model.GridBinSummary);

            // Bin networks and highlights must follow the moving rectangle before release.
            var start = diagram.CellBounds(map.At(1, 0)!);
            var finish = new Point(start.Left + 10, start.Top - 10);
            Assert.True(diagram.BeginSelection(new Point(start.Left + 10, start.Top + 10)));
            diagram.PreviewSelection(finish);
            await model.GridBinNetworks.PendingPreview;
            Assert.Equal(new Int32Rect(0, 1, 2, 1), map.SelectedRegion);
            Assert.Equal(PoolId(2), Assert.Single(map.HighlightedPoolIds!));
            Assert.Equal(bin.Value / 3, histogram.SelectedBinCount);
            Assert.Contains("Highlighted pools 1", model.GridBinSummary);
            Assert.Equal(histogram.SelectedBinCount, model.GridBinNetworks.Members.Count);
            Assert.All(model.GridBinNetworks.Members, member => Assert.Equal(PoolId(2), member.PoolId));
            diagram.EndSelection(finish);
            // Expand the bottom edge over the other row, then undo the live change.
            var mapBounds = diagram.MapBounds;
            var edge = new Point(mapBounds.Left + mapBounds.Width / 2, mapBounds.Top + mapBounds.Height / 2);
            Assert.True(diagram.BeginSelection(edge));
            diagram.PreviewSelection(new Point(edge.X, mapBounds.Bottom));
            await model.GridBinNetworks.PendingPreview;
            Assert.Equal(bin.Value, histogram.SelectedBinCount);
            Assert.Equal(3, map.HighlightedPoolIds!.Count);
            Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
            diagram.CancelSelection();
            Assert.Equal(bin.Value / 3, histogram.SelectedBinCount);
            Assert.Equal(PoolId(2), Assert.Single(map.HighlightedPoolIds!));
            Assert.Equal(bin.Value / 3, model.GridBinNetworks.Members.Count);
            map.ClearRegionCommand.Execute(null);
            Assert.Equal(bin.Value, histogram.SelectedBinCount);
            Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
        }
    });

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 1)]
    [InlineData(-1, -1)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(1, 1)]
    public void Region_edges_and_corners_resize_live_with_the_opposite_side_fixed(int horizontal, int vertical) => Sta(() =>
    {
        var history = PoolSummaryFrames.Create(MovingCutoffSummary());
        using var map = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var histogram = SorterBinMovieViewModel.FromHistory(history, new(true));
        using var sync = new GridSelectionSynchronization(map, histogram);
        var diagram = new ToroidalLatticeDiagram { Model = map };
        diagram.Measure(new Size(520, 360));
        diagram.Arrange(new Rect(0, 0, 520, 360));
        var bounds = diagram.MapBounds;
        var dx = bounds.Width / map.Width;
        var dy = bounds.Height / map.Height;
        var original = new Int32Rect(2, 1, 4, 3);
        map.SelectRegion(original);
        Assert.Equal(12, histogram.Visits.Counts.Count);
        // Start slightly off the line. A sideways slip on an edge must not change the other dimension.
        var start = new Point(bounds.Left + (4 + 2 * horizontal) * dx + 2,
            bounds.Bottom - (2.5 + 1.5 * vertical) * dy - 2);
        Assert.True(diagram.BeginSelection(start));
        var expanded = start + new Vector((horizontal == 0 ? 1 : horizontal) * dx, -(vertical == 0 ? 1 : vertical) * dy);
        diagram.PreviewSelection(expanded);
        Assert.Equal(horizontal == 0 ? Cursors.SizeNS : vertical == 0 ? Cursors.SizeWE :
            horizontal == vertical ? Cursors.SizeNESW : Cursors.SizeNWSE, diagram.Cursor);
        var expected = new Int32Rect(2 + Math.Min(0, horizontal), 1 + Math.Min(0, vertical),
            4 + Math.Abs(horizontal), 3 + Math.Abs(vertical));
        Assert.Equal(expected, map.SelectedRegion);
        Assert.Equal(expected.Width * expected.Height, histogram.Visits.Counts.Count);
        var visits = histogram.Visits;
        diagram.PreviewSelection(expanded + new Vector(1, 1));
        Assert.Same(visits, histogram.Visits);

        diagram.PreviewSelection(start + new Vector(horizontal * 2000, -vertical * 2000));
        Assert.Equal(new Int32Rect(horizontal < 0 ? 0 : 2, vertical < 0 ? 0 : 1,
            horizontal == 0 ? 4 : 6, vertical == 0 ? 3 : 4), map.SelectedRegion);
        diagram.PreviewSelection(start + new Vector(-horizontal * 2000, vertical * 2000));
        var smallest = new Int32Rect(horizontal < 0 ? 5 : 2, vertical < 0 ? 3 : 1,
            horizontal == 0 ? 4 : 1, vertical == 0 ? 3 : 1);
        Assert.Equal(smallest, map.SelectedRegion);
        Assert.Equal(smallest.Width * smallest.Height, histogram.Visits.Counts.Count);
        diagram.EndSelection(expanded);
        Assert.Equal(expected, map.SelectedRegion);
        Assert.Equal(expected.Width * expected.Height, histogram.Visits.Counts.Count);
        Assert.Null(map.SelectedCell);
    });

    [Fact]
    public void Region_survives_playback_and_refresh_without_including_missing_histograms_outside_it() => Sta(() =>
    {
        var summary = Summary(0, 5);
        foreach (var row in summary.Rows)
        {
            if (row.PoolIndex == 1) continue;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                row.Generation == 0 || row.PoolIndex == 2 ? [new(40, 7, 32)] : [new(50, 8, 32)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        var history = PoolSummaryFrames.Create(summary);
        using var map = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var histogram = SorterBinMovieViewModel.FromHistory(history, new(true));
        histogram.KeepBinOnGenerationChange = true;
        using var sync = new GridSelectionSynchronization(map, histogram);
        Assert.Equal("Histograms unavailable.", histogram.EmptyMessage);
        map.SelectRegion(new Int32Rect(0, 0, 2, 2));
        Assert.Equal(64, Assert.Single(histogram.Visits.Counts).Value);
        histogram.SelectBinCommand.Execute(new Point(7, 40));
        map.PlayPauseCommand.Execute(null);
        map.AdvanceFrame();
        Assert.Equal(5, histogram.SelectedGeneration);
        Assert.Equal(32, histogram.SelectedBinCount);
        Assert.Equal(PoolId(2), Assert.Single(map.HighlightedPoolIds!));
        sync.BeginUpdate();
        histogram.UpdateHistory(history);
        map.UpdateHistory(history);
        sync.EndUpdate();
        Assert.Equal(32, histogram.SelectedBinCount);
        Assert.Equal(2, histogram.Visits.Counts.Count);
        map.SelectRegion(new Int32Rect(2, 0, 1, 2));
        Assert.Empty(histogram.Visits.Counts);
        Assert.Equal("No samples in this region.", histogram.EmptyMessage);
        Assert.Null(map.HighlightedPoolIds);
        map.ClearRegionCommand.Execute(null);
        Assert.Equal("Histograms unavailable.", histogram.EmptyMessage);
    });

    [Fact]
    public void Moving_a_region_from_an_empty_site_keeps_the_grab_offset_and_can_be_cancelled() => Sta(() =>
    {
        var summary = Summary(0);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(40 + row.PoolIndex, 7, 32)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        var history = PoolSummaryFrames.Create(summary);
        using var map = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var histogram = SorterBinMovieViewModel.FromHistory(history, new(true));
        using var sync = new GridSelectionSynchronization(map, histogram);
        var diagram = new ToroidalLatticeDiagram { Model = map };
        diagram.Measure(new Size(500, 300));
        diagram.Arrange(new Rect(0, 0, 500, 300));
        var bounds = diagram.MapBounds;
        Point Center(int x, int y) => new(bounds.Left + (x + .5) * bounds.Width / map.Width,
            bounds.Bottom - (y + .5) * bounds.Height / map.Height);
        var original = new Int32Rect(0, 0, 2, 1);
        map.SelectRegion(original);
        histogram.SelectBinCommand.Execute(new Point(7, 40));
        Assert.Null(diagram.NodeAt(Center(1, 0)));
        Assert.True(diagram.BeginSelection(Center(1, 0)));
        diagram.PreviewSelection(Center(2, 0));
        Assert.Equal(new Int32Rect(1, 0, 2, 1), map.SelectedRegion);
        Assert.Empty(histogram.Visits.Counts);
        diagram.PreviewSelection(Center(10, 10));
        Assert.Equal(new Int32Rect(2, 1, 2, 1), map.SelectedRegion);
        diagram.PreviewSelection(Center(2, 1));
        Assert.Equal(new Int32Rect(1, 1, 2, 1), map.SelectedRegion);
        Assert.Equal(new Point(7, 42), Assert.Single(histogram.Visits.Counts).Key);
        Assert.Equal(0, histogram.SelectedBinCount);
        diagram.CancelSelection();
        Assert.Equal(original, map.SelectedRegion);
        Assert.Equal(32, histogram.SelectedBinCount);
        Assert.Equal(PoolId(0), Assert.Single(map.HighlightedPoolIds!));

        // A click still inspects one pool. Shift-drag can start a replacement anywhere.
        Assert.True(diagram.BeginSelection(Center(0, 0)));
        diagram.EndSelection(Center(0, 0));
        Assert.Equal(PoolId(0), map.SelectedCell!.Id);
        Assert.Equal(original, map.SelectedRegion);
        Assert.True(diagram.BeginSelection(Center(0, 0), replace: true));
        diagram.PreviewSelection(Center(2, 1));
        Assert.Equal(original, map.SelectedRegion);
        diagram.EndSelection(Center(2, 1));
        Assert.Equal(new Int32Rect(0, 0, 3, 2), map.SelectedRegion);
        Assert.Equal(2, histogram.Visits.Counts.Count);
    });

    [Fact]
    public void Zoomed_region_drag_clamps_to_the_map_and_distinguishes_a_click_or_cancel() => Sta(() =>
    {
        var history = PoolSummaryFrames.Create(MovingCutoffSummary());
        using var map = ToroidalLatticeViewModel.FromHistory(history, new(true));
        using var histogram = SorterBinMovieViewModel.FromHistory(history, new(true));
        using var sync = new GridSelectionSynchronization(map, histogram);
        var view = new ToroidalLatticeView { DataContext = map, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(650, 430));
        view.Arrange(new Rect(0, 0, 650, 430));
        view.UpdateLayout();
        var viewport = (PlotViewport)view.FindName("PlotViewport");
        var diagram = (ToroidalLatticeDiagram)viewport.Plot!;
        viewport.SelectedZoom = PlotViewport.ZoomLevels.Single(zoom => zoom.Factor == 2);
        view.UpdateLayout();
        var cell = map.At(3, 2)!;
        var bounds = diagram.CellBounds(cell);
        var start = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        Assert.False(diagram.BeginSelection(new Point(-1, -1)));
        Assert.True(diagram.BeginSelection(start));
        diagram.EndSelection(start + new Vector(1, 0));
        Assert.Same(cell, map.SelectedCell);
        Assert.Equal(cell.Index, histogram.SelectedPool.Index);
        Assert.Null(map.SelectedRegion);
        var outside = new Point(diagram.ActualWidth + 10, -10);
        Assert.True(diagram.BeginSelection(start));
        diagram.EndSelection(outside);
        Assert.Equal(new Int32Rect(3, 2, 5, 3), map.SelectedRegion);
        Assert.Equal(15, histogram.Visits.Counts.Count);
        // The region already touches the upper-right limit. Dragging the
        // corner farther out must not act like a click on the underlying pool.
        Assert.True(diagram.BeginSelection(diagram.MapBounds.TopRight - new Vector(2, -2)));
        diagram.EndSelection(outside);
        Assert.Same(cell, map.SelectedCell);
        Assert.Equal(new Int32Rect(3, 2, 5, 3), map.SelectedRegion);
        var edge = new Point(diagram.MapBounds.Right, start.Y);
        Assert.True(diagram.BeginSelection(edge));
        diagram.PreviewSelection(edge - new Vector(bounds.Width * 2, 0));
        Assert.Equal(new Int32Rect(3, 2, 3, 3), map.SelectedRegion);
        Assert.Equal(9, histogram.Visits.Counts.Count);
        diagram.CancelSelection();
        Assert.Equal(15, histogram.Visits.Counts.Count);
        Assert.True(diagram.BeginSelection(start));
        diagram.PreviewSelection(new Point(-5, diagram.ActualHeight + 5));
        Assert.Equal(new Int32Rect(0, 0, 5, 3), map.SelectedRegion);
        Assert.Contains(new Point(7, 60), histogram.Visits.Counts.Keys);
        diagram.CancelSelection();
        Assert.Equal(new Int32Rect(3, 2, 5, 3), map.SelectedRegion);
        Assert.DoesNotContain(new Point(7, 60), histogram.Visits.Counts.Keys);
        map.SelectPoolCommand.Execute(map.At(0, 0));
        Assert.Equal(PoolId(0), map.SelectedCell!.Id);
        Assert.Equal(15, histogram.Visits.Counts.Count);
        map.ClearRegionCommand.Execute(null);
        Assert.Equal(40, histogram.Visits.Counts.Count);
        Assert.Equal("All pools", histogram.SelectedPool.Label);
    });
}
