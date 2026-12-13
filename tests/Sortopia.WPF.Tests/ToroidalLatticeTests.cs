using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Permutations;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed partial class ToroidalLatticeTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-summary-lattice-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Guid TestsId = Guid.NewGuid();
    private static Guid PoolId(int index) => new($"00000000-0000-0000-0000-{index + 1:000000000000}");
    private static sgdPoolStatistics Row(int generation, int pool)
    {
        var value = 10 + generation + pool * 10;
        return new() {
            Generation = generation, PoolIndex = pool, PoolId = PoolId(pool), MemberCount = 32, SuccessfulCount = 32, SuccessFraction = 1,
            RawCeLength = 100, MinimumCeLength = value, MeanCeLength = value + 2, MinimumStageLength = value / 2,
            MeanStageLength = value / 2.0 + .5, MinimumScore = value * 3, MeanScore = value * 3 + 1
        };
    }
    private static sorterPoolSummarySet Summary(params int[] generations)
    {
        var points = new[] { new[] { 0, 0 }, new[] { 3, 0 }, new[] { 1, 1 } };
        var lattice = SorterPoolLattice.create([4, 2], MapModule.OfSeq(points.Select((point, index) => Tuple.Create(PoolId(index), latticePoint.create(point)))));
        return new(TestsId, generations.SelectMany(generation => Enumerable.Range(0, 3).Select(pool => Row(generation, pool))).ToArray(), FSharpOption<sorterPoolLattice>.Some(lattice));
    }
    private string Save(SortopiaFileDb store, sorterPoolSummarySet summary, int repl = 0, Guid? dependency = null,
        string functionName = "sorter-sgd.toroidal-standard.msuf4.simple")
    {
        var generations = summary.Rows.Select(row => row.Generation).Distinct().ToArray();
        parameterBinding[] bindings = [ParameterBinding.create(ParamKeys.generationFirstKey, generations[0]),
            ParameterBinding.create(ParamKeys.generationCurrentKey, generations[^1]),
            ParameterBinding.fromText("SummaryGenerations", parameterValueType.Text, string.Join(",", generations)),
            ParameterBinding.fromText("Repl", parameterValueType.Integer, repl.ToString())];
        var project = new Guid("00000000-0000-0000-0000-000000000123");
        var inputs = dependency is { } id ? ListModule.OfSeq(new[] { new storedDataReference(project, id, Guid.NewGuid(), runExecutionPhase.Setup, sortopiaDataType.NewSorterModelSet("")) }) : ListModule.Empty<storedDataReference>();
        var key = DataKey.create(project, "Results", false, functionName, "2", sortopiaDataType.NewSorterPoolSummarySet(""),
            ListModule.OfSeq(bindings.Select(binding => binding.KeyName)), parameterSet.fromBindings(bindings), inputs);
        var saved = ((ISortopiaDb)store).GetOrCreate(key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSummarySet(summary))), Token);
        Assert.True(saved.IsOk, saved.IsError ? saved.ErrorValue : "");
        return store.GetPath(key.Reference);
    }
    private SortopiaFileDb Store() => new(temporary.FullName, new Guid("00000000-0000-0000-0000-000000000123"));
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Six_metrics_read_saved_pool_statistics_and_keep_a_history_wide_scale()
    {
        using var model = new ToroidalLatticeViewModel(Summary(0, 5, 20));
        Assert.Equal(new[] { 0, 5, 20 }, model.Generations);
        Assert.Equal(4, model.Width); Assert.Equal(2, model.Height);
        Assert.Equal(10, model.Minimum); Assert.Equal(50, model.Maximum);
        model.SelectedGeneration = 5;
        double[] expected = [15, 17, 7, 8, 45, 46];
        for (var i = 0; i < expected.Length; i++)
        {
            model.SelectedMetric = model.Metrics[i];
            Assert.Equal(expected[i], model.At(0, 0)!.Value);
        }
        model.SelectedMetric = model.Metrics[0];
        Assert.Equal(10, model.Minimum); Assert.Equal(50, model.Maximum);
        Assert.Equal(.125, model.Normalize(15));
        model.SelectedGeneration = 20;
        Assert.Equal(10, model.Minimum); Assert.Equal(50, model.Maximum);
        Assert.Equal(50, model.At(1, 1)!.Value);
    }

    [Fact]
    public void Empty_pools_have_no_metric_value_and_do_not_distort_either_color_scale()
    {
        var summary = Summary(0, 5);
        foreach (var row in summary.Rows.Where(row => row.PoolIndex == 0 || row.Generation == 5))
        {
            row.MemberCount = 0; row.SuccessfulCount = 0; row.SuccessFraction = 0;
            row.MinimumCeLength = 0; row.MeanCeLength = 0; row.MinimumStageLength = 0; row.MeanStageLength = 0;
            row.MinimumScore = 0; row.MeanScore = 0;
        }
        using var model = new ToroidalLatticeViewModel(summary);
        foreach (var metric in model.Metrics)
        {
            model.SelectedMetric = metric;
            Assert.Equal(summary.Rows.Where(row => row.MemberCount > 0).Min(metric.Read), model.Minimum);
            Assert.Equal(summary.Rows.Where(row => row.MemberCount > 0).Max(metric.Read), model.Maximum);
            Assert.Null(model.At(0, 0)!.Value);
            Assert.Equal(0, model.At(0, 0)!.Members);
            Assert.Contains("Empty pool", model.At(0, 0)!.Details);
        }
        model.SelectedColorScale = "Selected generation";
        model.SelectedGeneration = 5;
        Assert.Equal(0, model.Minimum); Assert.Equal(0, model.Maximum);
        Assert.All(model.Cells, cell => Assert.Null(cell.Value));
        Assert.Empty(model.LegendSteps);
    }

    [Fact]
    public void Selected_generation_scale_uses_each_metrics_pool_range_and_can_return_to_fixed_scale()
    {
        using var model = new ToroidalLatticeViewModel(Summary(0, 5, 20));
        Assert.Equal("12-step cycle", model.SelectedColorScale);
        Assert.True(model.UsesCyclicColors);
        model.SelectedGeneration = 5;
        model.SelectedColorScale = "Selected generation";
        (double Min, double Max)[] expected = [(15, 35), (17, 37), (7, 17), (8, 18), (45, 105), (46, 106)];
        for (var i = 0; i < expected.Length; i++)
        {
            model.SelectedMetric = model.Metrics[i];
            Assert.Equal(expected[i].Min, model.Minimum); Assert.Equal(expected[i].Max, model.Maximum);
            Assert.Equal(0, model.Normalize(model.At(0, 0)!.Value!.Value));
            Assert.Equal(1, model.Normalize(model.At(1, 1)!.Value!.Value));
        }
        model.SelectedMetric = model.Metrics[0];
        model.SelectedColorScale = "All generations (fixed)";
        Assert.Equal(5, model.SelectedGeneration);
        Assert.Equal(15, model.At(0, 0)!.Value);
        Assert.Equal(10, model.Minimum); Assert.Equal(50, model.Maximum);
        Assert.Equal(.125, model.Normalize(15));
    }

    [Fact]
    public void Generation_scale_updates_during_playback_seeking_and_restart() => Sta(() =>
    {
        using var model = new ToroidalLatticeViewModel(Summary(0, 5, 20));
        model.PlayPauseCommand.Execute(null);
        model.SelectedColorScale = "Selected generation";
        Assert.True(model.IsPlaying);
        Assert.Equal(10, model.Minimum); Assert.Equal(30, model.Maximum);
        model.AdvanceFrame(); Assert.Equal(5, model.SelectedGeneration);
        Assert.Equal(15, model.Minimum); Assert.Equal(35, model.Maximum);
        model.SelectedGeneration = 20; Assert.False(model.IsPlaying);
        Assert.Equal(30, model.Minimum); Assert.Equal(50, model.Maximum);
        model.PlayPauseCommand.Execute(null); Assert.Equal(0, model.SelectedGeneration);
        Assert.Equal(10, model.Minimum); Assert.Equal(30, model.Maximum);
        model.SelectedColorScale = "All generations (fixed)"; Assert.True(model.IsPlaying);
        model.AdvanceFrame(); Assert.Equal(5, model.SelectedGeneration);
        Assert.Equal(10, model.Minimum); Assert.Equal(50, model.Maximum);
    });

    [Fact]
    public void Missing_samples_and_unoccupied_sites_are_not_zero_values()
    {
        var summary = Summary(0, 20);
        summary.Rows = summary.Rows.Where(row => row.Generation == 0 || row.PoolIndex != 1).ToArray();
        using var model = new ToroidalLatticeViewModel(summary);
        model.SelectedColorScale = "Selected generation";
        model.SelectedGeneration = 20;
        Assert.Equal(30, model.Minimum); Assert.Equal(50, model.Maximum);
        Assert.Null(model.At(2, 0));
        Assert.Null(model.At(3, 0)!.Value);
        Assert.Same(model.At(3, 0), model.At(-1, 0));
        Assert.Same(model.At(1, 1), model.At(1, -1));
        Assert.Contains("No saved sample", model.At(3, 0)!.Details);
        model.SelectPoolCommand.Execute(model.At(0, 0));
        Assert.Contains("30", model.SelectionText);
    }

    [Fact]
    public void Playback_steps_saved_generations_pauses_on_seek_and_restarts_at_the_end() => Sta(() =>
    {
        using var model = new ToroidalLatticeViewModel(Summary(0, 5, 20));
        Assert.False(model.PreviousCommand.CanExecute(null));
        model.PlayPauseCommand.Execute(null); Assert.True(model.IsPlaying);
        model.PlaybackSpeed = 4; model.AdvanceFrame(); Assert.Equal(5, model.SelectedGeneration);
        model.SelectedGeneration = 20; Assert.False(model.IsPlaying);
        Assert.False(model.NextCommand.CanExecute(null));
        model.PlayPauseCommand.Execute(null); Assert.Equal(0, model.SelectedGeneration);
        model.AdvanceFrame(); model.AdvanceFrame(); Assert.Equal(20, model.SelectedGeneration); Assert.False(model.IsPlaying);
        model.PreviousCommand.Execute(null); Assert.Equal(5, model.SelectedGeneration);
        model.PlayPauseCommand.Execute(null); model.SelectedMetric = model.Metrics[1]; Assert.False(model.IsPlaying);
        model.PlaybackSpeed = double.NaN; Assert.Equal(4, model.PlaybackSpeed);
        model.PlayPauseCommand.Execute(null); model.Dispose(); model.AdvanceFrame(); Assert.False(model.IsPlaying);
        Assert.False(model.PlayPauseCommand.CanExecute(null));
        using var single = new ToroidalLatticeViewModel(Summary(0)); Assert.False(single.PlayPauseCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Backfilled_history_preserves_selected_generation_and_playback(bool perGeneration) => Sta(() =>
    {
        using var model = new ToroidalLatticeViewModel(Summary(5, 20));
        var scale = perGeneration ? "Selected generation" : "All generations (fixed)";
        model.SelectedColorScale = scale;
        model.PlayPauseCommand.Execute(null);
        model.UpdateSummary(Summary(0, 5, 20, 40));
        Assert.Equal(5, model.SelectedGeneration); Assert.True(model.IsPlaying);
        Assert.Equal(scale, model.SelectedColorScale);
        Assert.Equal(perGeneration ? 15 : 10, model.Minimum); Assert.Equal(perGeneration ? 35 : 70, model.Maximum);
        model.AdvanceFrame(); Assert.Equal(20, model.SelectedGeneration);
        Assert.Equal(perGeneration ? 30 : 10, model.Minimum); Assert.Equal(perGeneration ? 50 : 70, model.Maximum);
        var bad = Summary(0, 5); bad.TestsId = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => model.UpdateSummary(bad));
        Assert.Equal(20, model.SelectedGeneration);
    });

    [Fact]
    public void Constant_and_extreme_score_ranges_have_finite_colors()
    {
        var summary = Summary(0);
        foreach (var row in summary.Rows) row.MinimumScore = 7;
        using var constant = new ToroidalLatticeViewModel(summary);
        constant.SelectedMetric = constant.Metrics[4]; Assert.Equal(.5, constant.Normalize(7));
        Assert.Equal("7", Assert.Single(constant.LegendSteps).Label);
        Assert.Same(constant.ColorFor(7), constant.LegendSteps[0].Color);
        summary.Rows[0].MeanScore = -double.MaxValue; summary.Rows[1].MeanScore = double.MaxValue;
        using var extreme = new ToroidalLatticeViewModel(summary);
        extreme.SelectedMetric = extreme.Metrics[5];
        Assert.Equal(0, extreme.Normalize(-double.MaxValue)); Assert.Equal(1, extreme.Normalize(double.MaxValue)); Assert.Equal(.5, extreme.Normalize(0));
        Assert.False(extreme.UsesIntegerCycle);
        Assert.Equal(12, extreme.LegendSteps.Count);
        Assert.All(extreme.LegendSteps, step => Assert.True(double.IsFinite(step.Value)));
        Assert.Same(LatticePalette.Colors[0], extreme.ColorFor(-double.MaxValue));
        Assert.Same(LatticePalette.Colors[11], extreme.ColorFor(double.MaxValue));
    }

    [Fact]
    public void A_constant_generation_uses_the_middle_color_even_when_other_generations_differ()
    {
        var summary = Summary(0, 20);
        foreach (var row in summary.Rows.Where(row => row.Generation == 20)) row.MeanScore = 100;
        using var model = new ToroidalLatticeViewModel(summary);
        model.SelectedMetric = model.Metrics[5]; model.SelectedColorScale = "Selected generation";
        model.SelectedGeneration = 20;
        Assert.Equal(100, model.Minimum); Assert.Equal(100, model.Maximum); Assert.Equal(.5, model.Normalize(100));
        model.SelectedGeneration = 0;
        Assert.Equal(31, model.Minimum); Assert.Equal(91, model.Maximum);
    }

    [Fact]
    public async Task Summary_viewer_combines_only_matching_batches_without_loading_population_files()
    {
        var store = Store();
        var first = Save(store, Summary(0)); Save(store, Summary(5, 20));
        Save(store, Summary(100), repl: 1); Save(store, Summary(200), dependency: Guid.NewGuid());
        var history = FileInspection.loadPoolSummaryHistory(first, Token);
        Assert.Equal(2, history.Files.Length);
        Assert.Equal(new[] { 0, 5, 20 }, history.Summary.Rows.Select(row => row.Generation).Distinct());
        Assert.False(Directory.Exists(Path.Combine(temporary.FullName, "data", "results", "SorterPoolSet")));
        using var inspector = new FileInspectorPageViewModel(() => { }, _ => null);
        await inspector.OpenRootAsync(temporary.FullName);
        await inspector.InspectAsync(new(WorkspaceFileInspection.entry(first)));
        Assert.Empty(inspector.Error); Assert.NotNull(inspector.Lattice);
        Assert.Equal(new[] { 0, 5, 20 }, inspector.Lattice.Generations);
        Assert.NotNull(inspector.BinMovie); Assert.Null(inspector.SnapshotMembers);
        Assert.Null(typeof(sorterPoolSet).GetProperty("MigrationLog"));
    }

    [Fact]
    public void Matching_overlap_is_deduplicated_and_conflicting_overlap_is_rejected()
    {
        var store = Store(); var first = Save(store, Summary(0, 5)); Save(store, Summary(5, 20));
        Assert.Equal(9, FileInspection.loadPoolSummaryHistory(first, Token).Summary.Rows.Length);
        var conflict = Summary(0); conflict.Rows[0].MeanScore++;
        Save(store, conflict);
        Assert.Throws<InvalidOperationException>(() => FileInspection.loadPoolSummaryHistory(first, Token));
    }

    [Fact]
    public void New_summary_batches_extend_the_heat_map_without_resetting_selection() => Sta(() =>
    {
        var store = Store(); var path = Save(store, Summary(0, 5));
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        Exception? failure = null;
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                using var inspector = new FileInspectorPageViewModel(() => { }, _ => null);
                var view = new SorterPoolSetGridPage { DataContext = inspector };
                await inspector.OpenFileAsync(temporary.FullName, path);
                Assert.Empty(inspector.Error);
                var model = Assert.IsType<ToroidalLatticeViewModel>(inspector.Lattice);
                model.SelectedGeneration = 5; model.SelectedMetric = model.Metrics[3];
                model.SelectPoolCommand.Execute(model.At(3, 0));
                var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(model.Generations) && model.Generations.Count == 3) updated.TrySetResult();
                };
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Save(store, Summary(20));
                await updated.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
                Assert.Same(model, inspector.Lattice);
                Assert.Equal(new[] { 0, 5, 20 }, model.Generations);
                Assert.Equal(5, model.SelectedGeneration); Assert.Same(model.Metrics[3], model.SelectedMetric);
                Assert.Equal(PoolId(1), model.SelectedCell!.Id); Assert.Empty(inspector.Error);
                Assert.Equal(5, inspector.BinMovie!.SelectedGeneration);
                Assert.Equal(1, inspector.BinMovie.SelectedPool.Index);
                Assert.Same(model, inspector.GridPlayback);
                model.PlayPauseCommand.Execute(null);
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.False(model.IsPlaying);
            }
            catch (Exception error) { failure = error; }
            finally { dispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    });

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Messages.Add(message); }
    }
    [Fact]
    public void Integer_colors_repeat_every_twelve_units_with_actual_values_in_the_legend()
    {
        using var model = new ToroidalLatticeViewModel(Summary(0, 20));
        Assert.True(model.UsesIntegerCycle);
        Assert.Equal(new[] { "10", "20", "30" }, model.LegendSteps.Select(step => step.Label));
        foreach (var value in Enumerable.Range(-24, 72))
        {
            Assert.Same(model.ColorFor(value), model.ColorFor(value + 12));
            Assert.NotSame(model.ColorFor(value), model.ColorFor(value + 1));
        }
        Assert.All(model.LegendSteps, step => Assert.Same(model.ColorFor(step.Value), step.Color));
        var color = model.ColorFor(30);
        model.SelectedGeneration = 20;
        Assert.Equal(new[] { "30", "40", "50" }, model.LegendSteps.Select(step => step.Label));
        Assert.Same(color, model.LegendSteps[0].Color);
    }

    [Fact]
    public void Integer_legend_tracks_sparse_generations_during_playback_seek_and_backfill() => Sta(() =>
    {
        var summary = Summary(0, 500, 5000);
        int[] values = [61, 67, 73, 61, 63, 87, 49, 49, 49];
        for (var i = 0; i < values.Length; i++) summary.Rows[i].MinimumCeLength = values[i];
        using var model = new ToroidalLatticeViewModel(summary);
        void Check(params int[] expected)
        {
            Assert.Equal(expected.Select(value => value.ToString()), model.LegendSteps.Select(step => step.Label));
            Assert.Equal(expected.First().ToString(), model.LegendMinimumLabel);
            Assert.Equal(expected.Last().ToString(), model.LegendMaximumLabel);
            Assert.All(model.Cells.Where(cell => cell.Value.HasValue), cell =>
                Assert.Contains(model.LegendSteps, step => step.Value == cell.Value && step.Color == model.ColorFor(step.Value)));
        }
        Assert.Equal(49, model.Minimum);
        Assert.Equal(87, model.Maximum);
        Check(61, 67, 73);
        Assert.Same(model.LegendSteps[0].Color, model.LegendSteps[2].Color);
        model.PlayPauseCommand.Execute(null);
        model.AdvanceFrame();
        Check(61, 63, 87);
        model.SelectedGeneration = 5000;
        Check(49);
        model.SelectedGeneration = 0;
        summary.Rows[2].MemberCount = 0;
        summary.Rows[2].SuccessfulCount = 0;
        summary.Rows[2].SuccessFraction = 0;
        model.UpdateSummary(summary);
        Check(61, 67);
        model.SelectedMetric = model.Metrics[2];
        Check(5, 10);
    });

    [Fact]
    public void Wide_integer_frames_group_repeated_colors_and_keep_every_value_in_the_tooltip()
    {
        var lattice = SorterPoolLattice.create([12, 4], MapModule.OfSeq(Enumerable.Range(0, 48)
            .Select(index => Tuple.Create(PoolId(index), latticePoint.create([index % 12, index / 12])))));
        var rows = Enumerable.Range(0, 48).Select(index =>
        {
            var row = Row(0, index);
            row.MinimumScore = index - 12;
            return row;
        }).ToArray();
        using var model = new ToroidalLatticeViewModel(new(TestsId, rows, FSharpOption<sorterPoolLattice>.Some(lattice)));
        model.SelectedMetric = model.Metrics[4];
        Assert.Equal(12, model.LegendSteps.Count);
        foreach (var cell in model.Cells)
        {
            var value = cell.Value!.Value;
            var step = Assert.Single(model.LegendSteps, step => step.Color == model.ColorFor(value));
            Assert.Contains(value.ToString("0"), step.Description.Split(", "));
        }
        Assert.Equal("-12\n…\n24", model.LegendSteps[0].Label);
    }

    [Fact]
    public void Fractional_values_cycle_over_the_lower_half_and_keep_fixed_or_frame_scaling()
    {
        var summary = Summary(0, 12);
        foreach (var row in summary.Rows) row.MeanScore = 42.25 + row.Generation + row.PoolIndex * 6;
        using var model = new ToroidalLatticeViewModel(summary);
        model.SelectedMetric = model.Metrics[5];
        Assert.False(model.UsesIntegerCycle);
        void CheckBands(double minimum, double step, bool cyclic = false)
        {
            Assert.Equal(12, model.LegendSteps.Count);
            for (var index = 0; index < 12; index++)
            {
                var entry = model.LegendSteps[index];
                Assert.Equal(minimum + index * step, entry.Value);
                Assert.Equal(entry.Value.ToString("F2"), entry.Label);
                Assert.Same(LatticePalette.Colors[index], entry.Color);
                Assert.Same(entry.Color, model.ColorFor(entry.Value));
                Assert.Same(entry.Color, model.ColorFor(entry.Value + step / 2));
            }
            Assert.Same(model.LegendSteps[cyclic ? 0 : model.LegendSteps.Count - 1].Color, model.ColorFor(minimum + step * 12));
        }
        CheckBands(42.25, 1, cyclic: true);
        var fixedLegend = model.LegendSteps;
        model.SelectedGeneration = 12;
        Assert.Same(fixedLegend, model.LegendSteps);
        model.SelectedColorScale = "Selected generation";
        CheckBands(54.25, 1);
        model.SelectedGeneration = 0;
        CheckBands(42.25, 1);
        model.SelectedColorScale = "All generations (fixed)";
        CheckBands(42.25, 2);

        foreach (var row in summary.Rows) row.MeanScore = 42.00000001 + row.PoolIndex * .00000006;
        model.UpdateSummary(summary);
        Assert.Equal(12, model.LegendSteps.Select(entry => entry.Value).Distinct().Count());
        Assert.All(model.LegendSteps, entry => Assert.Equal(42d.ToString("F2"), entry.Label));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rendered_cells_and_legend_swatches_match_for_integer_and_fractional_values(bool fractional) => Sta(() =>
    {
        var lattice = SorterPoolLattice.create([12, 2], MapModule.OfSeq(Enumerable.Range(0, 24)
            .Select(index => Tuple.Create(PoolId(index), latticePoint.create([index % 12, index / 12])))));
        var rows = Enumerable.Range(0, 24).Select(index => { var row = Row(0, index); row.MeanCeLength = fractional ? 42.25 + index * .125 : 42 + index; return row; }).ToArray();
        using var model = new ToroidalLatticeViewModel(new(TestsId, rows, FSharpOption<sorterPoolLattice>.Some(lattice)));
        model.SelectedMetric = model.Metrics[1];
        var view = new ToroidalLatticeView { DataContext = model };
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        var diagram = (ToroidalLatticeDiagram)view.FindName("LatticeDiagram");
        var bitmap = new RenderTargetBitmap(900, 700, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        if (Environment.GetEnvironmentVariable("SORTOPIA_CYCLIC_PREVIEW") is { Length: > 0 } preview)
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(Path.GetDirectoryName(preview)!, fractional ? "fractional.png" : "integer.png")); encoder.Save(output);
        }
        Color Pixel(Point point)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }
        foreach (var cell in model.Cells)
        {
            var rect = diagram.CellBounds(cell);
            var point = diagram.TranslatePoint(new Point(rect.Left + 6, rect.Top + 6), view);
            Assert.Equal(model.ColorFor(cell.Value!.Value).Fill.Color, Pixel(point));
        }
        var legend = (ItemsControl)view.FindName("ColorLegendSteps");
        Assert.Equal(12, legend.Items.Count);
        double? swatchTop = null;
        for (var index = 0; index < legend.Items.Count; index++)
        {
            var presenter = (ContentPresenter)legend.ItemContainerGenerator.ContainerFromIndex(index);
            var panel = (StackPanel)VisualTreeHelper.GetChild(presenter, 0);
            var swatch = (Border)panel.Children[0];
            var label = (TextBlock)panel.Children[1];
            Assert.Equal(model.LegendSteps[index].Label, label.Text);
            var top = swatch.TranslatePoint(new Point(), view).Y;
            swatchTop ??= top;
            Assert.Equal(swatchTop.Value, top);
            Assert.True(label.TranslatePoint(new Point(), view).Y >= swatch.TranslatePoint(new Point(0, swatch.ActualHeight), view).Y);
            Assert.Equal(model.LegendSteps[index].Color.Fill.Color, Pixel(swatch.TranslatePoint(new Point(6, 6), view)));
        }
    });

    [Fact]
    public void Heat_map_renders_rectangular_cells_and_controls_without_binding_errors()
    {
        for (var pass = 0; pass < 2; pass++) Sta(() =>
        {
            using var errors = new BindingErrors(); PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            try
            {
                using var model = new ToroidalLatticeViewModel(Summary(0, 5, 20));
                var view = new ToroidalLatticeView { DataContext = model };
                void Layout() { view.Measure(new Size(800, 650)); view.Arrange(new Rect(0, 0, 800, 650)); view.UpdateLayout(); }
                Layout();
                var diagram = (ToroidalLatticeDiagram)view.FindName("LatticeDiagram");
                foreach (var cell in model.Cells)
                {
                    var rect = diagram.CellBounds(cell);
                    Assert.Same(cell, diagram.NodeAt(new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)));
                }
                var metric = (ComboBox)view.FindName("MetricSelector"); Assert.Equal(6, metric.Items.Count);
                metric.SelectedItem = model.Metrics[1]; Layout(); Assert.Same(model.Metrics[1], model.SelectedMetric);
                var generation = (ComboBox)view.FindName("GenerationSelector"); generation.SelectedItem = 5; Layout(); Assert.Equal(5, model.SelectedGeneration);
                var scale = (ComboBox)view.FindName("ColorScaleSelector"); Assert.Equal(3, scale.Items.Count);
                var legend = (ItemsControl)view.FindName("ColorLegendSteps");
                Assert.Equal(3, legend.Items.Count);
                scale.SelectedItem = "Selected generation"; Layout(); Assert.Equal("Selected generation", model.SelectedColorScale);
                Assert.Same(model.LegendSteps, legend.ItemsSource);
                Assert.Equal(17, model.Minimum); Assert.Equal(37, model.Maximum);
                ((Button)view.FindName("PlayPauseButton")).Command.Execute(null); Assert.True(model.IsPlaying);
                ((ComboBox)view.FindName("PlaybackSpeedSelector")).SelectedItem = 2d; Layout(); Assert.Equal(2, model.PlaybackSpeed);
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); Assert.False(model.IsPlaying);
                model.PlayPauseCommand.Execute(null); view.DataContext = null; Assert.False(model.IsPlaying);
                view.DataContext = model; model.SelectedColorScale = "12-step cycle"; Layout();
                var bitmap = new RenderTargetBitmap(800, 650, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                Assert.Empty(errors.Messages);
                if (Environment.GetEnvironmentVariable("SORTOPIA_LATTICE_PREVIEW") is { Length: > 0 } preview)
                {
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output = File.Create(preview); encoder.Save(output);
                }
            }
            finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }
        });
    }
    public void Dispose() => temporary.Delete(true);
}
