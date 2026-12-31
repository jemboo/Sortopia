using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class SorterBinMovieTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-histogram-inspector-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Guid TestsId = Guid.NewGuid();
    private static sgdPoolStatistics Row(int generation, int pool, sorterLengthHistogramBin[] successful, sorterLengthHistogramBin[] unsuccessful)
    {
        var count = successful.Sum(bin => bin.Count) + unsuccessful.Sum(bin => bin.Count);
        return new sgdPoolStatistics {
            Generation = generation, PoolIndex = pool, PoolId = new Guid($"00000000-0000-0000-0000-{pool + 1:000000000000}"),
            MemberCount = count, SuccessfulCount = successful.Sum(bin => bin.Count), SuccessFraction = (double)successful.Sum(bin => bin.Count) / count,
            RawCeLength = 100, SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(successful),
            UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(unsuccessful)
        };
    }
    private static sorterPoolSummarySet Summary() => new(TestsId, [
        Row(0, 0, [new(45, 8, 2), new(52, 10, 1)], [new(58, 12, 1)]),
        Row(0, 1, [new(45, 8, 3)], [new(52, 10, 2)]),
        Row(10, 0, [new(45, 8, 1), new(48, 9, 4)], []),
        Row(10, 1, [new(48, 9, 2)], [new(52, 10, 1)]),
        Row(40, 0, [], [new(48, 9, 3)]),
        Row(40, 1, [new(48, 9, 2)], [new(52, 10, 1)]) ], null);

    private string Save(sorterPoolSummarySet summary, string name = "Project", int? generation = null, int? repl = null)
    {
        var folder = Path.Combine(temporary.FullName, name);
        var projectId = Guid.NewGuid();
        var store = new SortopiaFileDb(folder, projectId);
        var bindings = new List<parameterBinding>();
        if (generation is { } g) bindings.Add(ParameterBinding.create(ParamKeys.generationCurrentKey, g));
        if (repl is { } r) bindings.Add(ParameterBinding.fromText("Repl", parameterValueType.Integer, r.ToString()));
        var key = DataKey.create(projectId, "Results", false, "sorter-sgd.standard.msrs.simple", "1",
            sortopiaDataType.NewSorterPoolSummarySet(""), Microsoft.FSharp.Collections.ListModule.OfSeq(bindings.Select(binding => binding.KeyName)), parameterSet.fromBindings(bindings), []);
        var saved = ((ISortopiaDb)store).GetOrCreate(key,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSummarySet(summary))), Token);
        Assert.True(saved.IsOk, saved.IsError ? saved.ErrorValue : "");
        return store.GetPath(key.Reference);
    }
    private static InspectorFile Entry(string path) => new(WorkspaceFileInspection.entry(path));

    [Fact]
    public async Task Inspector_columns_sort_saved_query_values_generations_and_creation_times_numerically()
    {
        var firstPath = Save(Summary(), generation: 2, repl: 2);
        var secondPath = Save(Summary(), generation: 10, repl: 10);
        File.SetCreationTimeUtc(firstPath, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(secondPath, new DateTime(2024, 12, 30, 0, 0, 0, DateTimeKind.Utc));
        var folder = Path.GetDirectoryName(firstPath)!;
        File.WriteAllBytes(Path.Combine(folder, "broken.msgpack"), [0xc1]);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenRootAsync(folder);
        Assert.Equal(3, model.Entries.Count);
        Assert.Empty(model.Error);
        Assert.NotEmpty(model.Entries.Single(row => row.Name == "broken.msgpack").QueryError);
        var first = model.Entries.Single(row => row.FullPath == firstPath);
        Assert.Equal(File.GetCreationTimeUtc(firstPath).ToLocalTime(), first.Created);
        Assert.Equal(2, first.GenerationCurrent);
        RunSta(() =>
        {
            var page = new FileInspectorPage { DataContext = model };
            void Layout() { page.Measure(new Size(1500, 900)); page.Arrange(new Rect(0, 0, 1500, 900)); page.UpdateLayout(); }
            Layout();
            var grid = (DataGrid)page.FindName("FileList");
            Assert.Equal(new[] { "Name", "Created", "Size", "GenerationCurrent", "Repl" }, grid.Columns.Select(column => column.Header));
            static IEnumerable<DependencyObject> Descendants(DependencyObject node)
            {
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                {
                    var child = VisualTreeHelper.GetChild(node, index); yield return child;
                    foreach (var descendant in Descendants(child)) yield return descendant;
                }
            }
            void Click(string name)
            {
                var column = grid.Columns.Single(column => Equals(column.Header, name));
                grid.ScrollIntoView(first, column); Layout();
                var header = Descendants(grid).OfType<DataGridColumnHeader>().Single(header => header.Column == column);
                // Exercise the header's actual click path in this offscreen WPF layout.
                typeof(DataGridColumnHeader).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(header, null);
                Layout();
            }
            Click("Repl");
            Assert.Equal(ListSortDirection.Ascending, grid.Columns[^1].SortDirection);
            Assert.Equal(new[] { "2", "10" }, grid.Items.Cast<InspectorFile>().Where(row => row.QueryError.Length == 0).Select(row => row.QueryCells[0].Text));
            Click("Repl");
            Assert.Equal(new[] { "10", "2" }, grid.Items.Cast<InspectorFile>().Where(row => row.QueryError.Length == 0).Select(row => row.QueryCells[0].Text));
            Click("GenerationCurrent");
            Assert.Equal(new int?[] { 2, 10 }, grid.Items.Cast<InspectorFile>().Where(row => row.IsEvolution).Select(row => row.GenerationCurrent));
            Click("Created");
            Assert.Equal(secondPath, ((InspectorFile)grid.Items[0]).FullPath);
            page.DataContext = null;
        });
    }

    [Fact]
    public void Population_pool_and_sparse_generation_selections_show_exact_weighted_bins()
    {
        using var movie = new SorterBinMovieViewModel(Summary());
        Assert.Equal(new[] { 0, 10, 40 }, movie.Generations);
        Assert.Equal("Successful", movie.SelectedHistogram);
        Assert.Null(movie.SelectedPool.Index);
        Assert.Equal(5, movie.Visits.Counts[new Point(8, 45)]);
        Assert.Equal(1, movie.Visits.Counts[new Point(10, 52)]);
        Assert.Equal(6, movie.Visits.Counts.Values.Sum());
        Assert.Equal(6, movie.FrequencyMaximum); // Generation 10 contains a bin with six members.
        var bounds = movie.AllBounds;
        movie.SelectedGeneration = 10;
        Assert.Equal(1, movie.SelectedFrameIndex);
        Assert.Equal(6, movie.Visits.Counts[new Point(9, 48)]);
        Assert.Equal(bounds, movie.AllBounds);
        movie.SelectedPool = movie.PoolOptions.Single(pool => pool.Index == 0);
        Assert.Equal(4, movie.Visits.Counts[new Point(9, 48)]);
        movie.SelectedHistogram = "Unsuccessful";
        Assert.Empty(movie.Visits.Counts);
        Assert.Equal("No unsuccessful sorters.", movie.EmptyMessage);
        movie.SelectedGeneration = 0;
        Assert.Equal(1, Assert.Single(movie.Visits.Counts).Value);
        Assert.Equal(new Point(12, 58), Assert.Single(movie.Visits.Counts).Key);
        movie.SelectBinCommand.Execute(new Point(12, 58));
        Assert.Contains("Stage count 12", movie.SelectionText);
        Assert.Contains("CE count 58", movie.SelectionText);
        Assert.Contains("1 sorters", movie.SelectionText);
        movie.SelectedGeneration = 999; // Only actual saved generations are selectable.
        Assert.Equal(0, movie.SelectedGeneration);
        movie.NextCommand.Execute(null);
        Assert.Equal(10, movie.SelectedGeneration);
        Assert.Null(movie.SelectedPosition);
    }

    [Fact]
    public void Missing_histograms_are_not_displayed_as_empty_or_partial_populations()
    {
        var summary = Summary();
        summary.Rows[0].SuccessfulLengthHistogram = null;
        summary.Rows[0].UnsuccessfulLengthHistogram = null;
        using var movie = new SorterBinMovieViewModel(summary);
        Assert.Empty(movie.Visits.Counts);
        Assert.Contains("not recorded for 1 of 2", movie.Status);
        Assert.Equal("Histograms unavailable.", movie.EmptyMessage);
        Assert.False(movie.SelectBinCommand.CanExecute(null));
        movie.SelectedPool = movie.PoolOptions.Single(pool => pool.Index == 1);
        Assert.Equal(3, Assert.Single(movie.Visits.Counts).Value);
        movie.SelectedGeneration = 40;
        movie.SelectedPool = movie.PoolOptions.Single(pool => pool.Index == 0);
        Assert.Empty(movie.Visits.Counts);
        Assert.Equal("No successful sorters.", movie.EmptyMessage);
        Assert.DoesNotContain("not recorded", movie.Status);
        using var unavailable = new SorterBinMovieViewModel(new(TestsId, [summary.Rows[0]], null));
        Assert.False(unavailable.PlayPauseCommand.CanExecute(null));
        using var grid = SorterBinMovieViewModel.FromHistory(PoolSummaryFrames.Create(summary, Token), gridLegend: new(true));
        Assert.Equal(new Rect(8, 45, 2, 7), grid.AllBounds);
        grid.SelectedPool = grid.PoolOptions.Single(pool => pool.Index == 1);
        Assert.Equal(new Rect(8, 45, 2, 7), grid.AllBounds);
        Assert.Equal(3, Assert.Single(grid.Visits.Counts).Value);
    }

    [Fact]
    public void Counted_bins_do_not_expand_members_or_overflow_int_totals()
    {
        using var movie = new SorterBinMovieViewModel(new(TestsId, [
            Row(0, 0, [new(1000000, 100000, int.MaxValue)], []),
            Row(0, 1, [new(1000000, 100000, int.MaxValue)], [])], null));
        Assert.Equal(2L * int.MaxValue, Assert.Single(movie.Visits.Counts).Value);
        Assert.Null(movie.Visits.Current);
        Assert.Equal(2L * int.MaxValue, movie.FrequencyMaximum);
    }

    [Fact]
    public void Updating_history_preserves_paused_selection_by_generation_through_backfill_and_new_frames() => RunSta(() =>
    {
        var complete = Summary();
        using var movie = new SorterBinMovieViewModel(new(TestsId, complete.Rows.Where(row => row.Generation != 10).ToArray(), null));
        var view = new SorterBinMovie { DataContext = movie };
        void Layout()
        {
            view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            view.Measure(new Size(700, 600)); view.Arrange(new Rect(0, 0, 700, 600)); view.UpdateLayout();
        }
        Layout();
        movie.SelectedHistogram = "Unsuccessful";
        movie.SelectedPool = movie.PoolOptions.Single(pool => pool.Index == 0);
        movie.SelectedGeneration = 40;
        movie.SelectBinCommand.Execute(new Point(9, 48));
        var pool = movie.SelectedPool;
        var extended = new sorterPoolSummarySet(TestsId, [.. complete.Rows, Row(80, 0, [], [new(100, 50, 7)])], null);
        movie.UpdateSummary(extended);
        Layout();
        Assert.Equal(new[] { 0, 10, 40, 80 }, movie.Generations);
        Assert.Equal(40, movie.SelectedGeneration); Assert.Equal(2, movie.SelectedFrameIndex);
        Assert.Equal("Unsuccessful", movie.SelectedHistogram); Assert.Same(pool, movie.SelectedPool);
        Assert.False(movie.IsPlaying);
        Assert.Equal(3, Assert.Single(movie.Visits.Counts).Value);
        Assert.Equal(new Point(9, 48), movie.SelectedPosition);
        Assert.Equal(7, movie.FrequencyMaximum); Assert.True(movie.AllBounds.Contains(new Point(50, 100)));
        Assert.Equal(40, ((ComboBox)view.FindName("GenerationSelector")).SelectedItem);
        Assert.Same(pool, ((ComboBox)view.FindName("PoolSelector")).SelectedItem);
        Assert.Equal("Unsuccessful", ((ComboBox)view.FindName("HistogramSelector")).SelectedItem);
        Assert.Equal(2, ((Slider)view.FindName("GenerationSlider")).Value);
        movie.UpdateSummary(new(TestsId, complete.Rows.Where(row => row.Generation < 40).ToArray(), null));
        Layout();
        Assert.Equal(10, movie.SelectedGeneration); // Only a removed frame needs a fallback.
        Assert.Equal("Unsuccessful", movie.SelectedHistogram); Assert.Same(pool, movie.SelectedPool);
    });

    [Fact]
    public void Updating_history_keeps_active_playback_and_continues_into_appended_frames() => RunSta(() =>
    {
        using var movie = new SorterBinMovieViewModel(Summary());
        movie.SelectedHistogram = "Unsuccessful";
        movie.SelectedPool = movie.PoolOptions.Single(pool => pool.Index == 1);
        movie.SelectedGeneration = 10;
        movie.PlayPauseCommand.Execute(null);
        movie.UpdateSummary(new(TestsId, [.. Summary().Rows, Row(80, 1, [], [new(48, 9, 3)])], null));
        Assert.True(movie.IsPlaying); Assert.Equal(10, movie.SelectedGeneration);
        Assert.Equal("Unsuccessful", movie.SelectedHistogram); Assert.Equal(1, movie.SelectedPool.Index);
        movie.AdvanceFrame(); Assert.Equal(40, movie.SelectedGeneration); Assert.True(movie.IsPlaying);
        movie.AdvanceFrame(); Assert.Equal(80, movie.SelectedGeneration); Assert.False(movie.IsPlaying);
        Assert.Throws<InvalidOperationException>(() => movie.UpdateSummary(new(Guid.NewGuid(), Summary().Rows, null)));
        Assert.Equal(80, movie.SelectedGeneration); Assert.Equal(4, movie.Generations.Count);
    });

    [Fact]
    public void Playback_advances_saved_frames_stops_at_end_and_pauses_on_seek_and_unload() => RunSta(() =>
    {
        using var movie = new SorterBinMovieViewModel(Summary());
        var view = new SorterBinMovie { DataContext = movie };
        movie.PlayPauseCommand.Execute(null);
        Assert.True(movie.IsPlaying);
        movie.AdvanceFrame(); Assert.Equal(10, movie.SelectedGeneration);
        movie.SelectedFrameIndex = movie.SelectedFrameIndex; // A binding echo must not interrupt playback.
        Assert.True(movie.IsPlaying);
        movie.AdvanceFrame(); Assert.Equal(40, movie.SelectedGeneration); Assert.False(movie.IsPlaying);
        Assert.False(movie.NextCommand.CanExecute(null));
        movie.PlayPauseCommand.Execute(null); Assert.Equal(0, movie.SelectedGeneration);
        movie.SelectedGeneration = 10; Assert.False(movie.IsPlaying);
        movie.PlayPauseCommand.Execute(null);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); Assert.False(movie.IsPlaying);
        movie.PlayPauseCommand.Execute(null);
        view.DataContext = null; Assert.False(movie.IsPlaying);
        movie.Dispose(); Assert.False(movie.PlayPauseCommand.CanExecute(null));
    });

    [Fact]
    public async Task Selecting_summary_files_loads_histograms_and_clears_them_on_other_files_errors_or_newer_selection()
    {
        var path = Save(Summary());
        var bytes = File.ReadAllBytes(path);
        using var inspector = new FileInspectorPageViewModel(() => { }, _ => null);
        await inspector.OpenRootAsync(temporary.FullName);
        await inspector.InspectAsync(Entry(path));
        Assert.Empty(inspector.Error); Assert.True(inspector.HasBinMovie);
        Assert.Equal(5, inspector.BinMovie!.Visits.Counts[new Point(8, 45)]);
        Assert.Contains("related summary sets", inspector.Description);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        var previous = inspector.BinMovie;
        var notes = Path.Combine(temporary.FullName, "notes.txt"); File.WriteAllText(notes, "keep");
        var old = inspector.InspectAsync(Entry(path));
        var current = inspector.InspectAsync(Entry(notes));
        await Task.WhenAll(old, current);
        Assert.False(inspector.HasBinMovie); Assert.Null(inspector.BinMovie);
        Assert.False(previous.NextCommand.CanExecute(null));
        var envelope = MessagePackSetup.deserialize<dataEnvelopeDto>(bytes);
        envelope.Payload[^1] ^= 0x01;
        File.WriteAllBytes(path, MessagePackSetup.serialize(envelope));
        await inspector.InspectAsync(Entry(path));
        Assert.Contains("checksum", inspector.Error);
        Assert.False(inspector.HasBinMovie);
        File.WriteAllBytes(path, bytes);
        await inspector.InspectAsync(Entry(path)); Assert.True(inspector.HasBinMovie);
        var renamed = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid() + ".msgpack");
        File.Copy(path, renamed);
        await inspector.InspectAsync(Entry(renamed));
        Assert.NotEmpty(inspector.Error); Assert.False(inspector.HasBinMovie);
    }

    [Fact]
    public async Task Legacy_summary_files_remain_inspectable_with_an_unavailable_histogram_message()
    {
        var summary = Summary();
        foreach (var row in summary.Rows) { row.SuccessfulLengthHistogram = null; row.UnsuccessfulLengthHistogram = null; }
        var path = Save(summary);
        using var inspector = new FileInspectorPageViewModel(() => { }, _ => null);
        await inspector.OpenRootAsync(temporary.FullName);
        await inspector.InspectAsync(Entry(path));
        Assert.Empty(inspector.Error); Assert.True(inspector.HasBinMovie);
        Assert.Equal("Histograms unavailable.", inspector.BinMovie!.EmptyMessage);
        Assert.False(inspector.BinMovie.PlayPauseCommand.CanExecute(null));
    }

    [Fact]
    public void Histogram_tooltips_show_only_occupied_bins_with_the_current_filtered_count() => RunSta(() =>
    {
        using var model = new SorterBinMovieViewModel(new sorterPoolSummarySet(TestsId, [
            Row(0, 0, [new(45, 8, 12000), new(52, 10, 2)], []),
            Row(0, 1, [new(45, 8, 345)], []),
            Row(10, 0, [new(45, 8, 1)], [new(52, 10, 3)]) ], null));
        var movie = new SorterBinMovie { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        movie.Measure(new Size(650, 570)); movie.Arrange(new Rect(0, 0, 650, 570)); movie.UpdateLayout();
        var plot = (EvolutionPlot)movie.FindName("HistogramPlot");
        var viewport = (PlotViewport)movie.FindName("PlotViewport");

        static IEnumerable<Point> Centers(Drawing drawing)
        {
            if (drawing is GeometryDrawing { Geometry: RectangleGeometry, Brush: not null })
                yield return new Point(drawing.Bounds.X + drawing.Bounds.Width / 2, drawing.Bounds.Y + drawing.Bounds.Height / 2);
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children)
                    foreach (var center in Centers(child)) yield return center;
        }

        foreach (var zoom in new[] { 1, 2 })
        {
            viewport.SelectedZoom = PlotViewport.ZoomLevels.Single(level => level.Factor == zoom);
            movie.UpdateLayout();
            var centers = Centers(VisualTreeHelper.GetDrawing(plot)).OrderBy(p => p.X).ToArray();
            Assert.Equal(2, centers.Length);
            Assert.Equal("[ce:45, st:8, ct:12345]", movie.BinToolTipAt(centers[0]));
            Assert.Equal("[ce:52, st:10, ct:2]", movie.BinToolTipAt(centers[1]));
            Assert.Null(movie.BinToolTipAt(new Point(centers[0].X, centers[1].Y)));
            Assert.Null(movie.BinToolTipAt(new Point(-1, -1)));
        }

        var squares = Centers(VisualTreeHelper.GetDrawing(plot)).OrderBy(p => p.X).ToArray();
        model.SelectedPool = model.PoolOptions.Single(pool => pool.Index == 0);
        Assert.Equal("[ce:45, st:8, ct:12000]", movie.BinToolTipAt(squares[0]));
        model.SelectedGeneration = 10;
        Assert.Equal("[ce:45, st:8, ct:1]", movie.BinToolTipAt(squares[0]));
        Assert.Null(movie.BinToolTipAt(squares[1]));
        model.SelectedHistogram = "Unsuccessful";
        Assert.Null(movie.BinToolTipAt(squares[0]));
        Assert.Equal("[ce:52, st:10, ct:3]", movie.BinToolTipAt(squares[1]));
        Assert.Null(model.SelectedPosition);
    });

    [Fact]
    public async Task Inspector_renders_the_bound_stage_by_ce_histogram_and_its_selectors()
    {
        var path = Save(Summary());
        using var inspector = new FileInspectorPageViewModel(() => { }, _ => null);
        await inspector.OpenRootAsync(Path.GetDirectoryName(path)!);
        await inspector.InspectAsync(Entry(path));
        RunSta(() =>
        {
            var page = new FileInspectorPage { DataContext = inspector };
            try
            {
                page.Measure(new Size(1280, 960)); page.Arrange(new Rect(0, 0, 1280, 960)); page.UpdateLayout();
                var movie = Assert.IsType<SorterBinMovie>(page.FindName("sorterBinMovie"));
                Assert.Same(inspector.BinMovie, movie.DataContext);
                Assert.Equal(Visibility.Visible, ((Border)page.FindName("HistogramPanel")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((TextBlock)page.FindName("KindHeading")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((TreeView)page.FindName("RunDetails")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((StackPanel)page.FindName("FileMetadataPanel")).Visibility);
                var population = (ComboBox)movie.FindName("HistogramSelector");
                var generation = (ComboBox)movie.FindName("GenerationSelector");
                var pool = (ComboBox)movie.FindName("PoolSelector");
                var plot = (EvolutionPlot)movie.FindName("HistogramPlot");
                Assert.Equal("Stage count", plot.XAxisTitle); Assert.Equal("CE count", plot.YAxisTitle);
                Assert.Same(inspector.BinMovie!.Visits, plot.Visits);
                Assert.Equal(6, plot.FrequencyMaximum);
                Assert.True(plot.ActualWidth > 200); Assert.True(plot.ActualHeight >= 280);
                Assert.Equal(3, generation.Items.Count); Assert.Equal(3, pool.Items.Count);
                population.SelectedItem = "Unsuccessful"; generation.SelectedItem = 10; page.UpdateLayout();
                Assert.Equal("Unsuccessful", inspector.BinMovie.SelectedHistogram);
                Assert.Equal(10, inspector.BinMovie.SelectedGeneration);
                Assert.Equal(1, Assert.Single(plot.Visits.Counts).Value);
                population.SelectedItem = "Successful"; generation.SelectedItem = 0; page.UpdateLayout();
                if (Environment.GetEnvironmentVariable("SORTOPIA_HISTOGRAM_SCREENSHOT") is { Length: > 0 } output)
                {
                    var image = new RenderTargetBitmap(1280, 960, 96, 96, PixelFormats.Pbgra32);
                    image.Render(page);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(output); encoder.Save(file);
                }
            }
            finally { inspector.Dispose(); page.DataContext = null; }
        });
    }

    private static void RunSta(Action action) => WpfTestThread.Run(action);
    public void Dispose() => temporary.Delete(true);
}
