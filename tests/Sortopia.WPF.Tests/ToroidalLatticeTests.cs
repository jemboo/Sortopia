using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Permutations;
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class ToroidalLatticeTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-lattice-view-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private sealed record Fixture(sorterPoolSet Before, sorterPoolSet After, string BeforePath, string AfterPath);

    private Fixture Create()
    {
        var project = Guid.NewGuid();
        var tests = sortableTests.NewBools(sortableBinaryTests.create(Guid.NewGuid(), 4,
            Enumerable.Range(0, 16).Select(mask => sortableBoolArray.create(Enumerable.Range(0, 4).Select(bit => (mask & (1 << bit)) != 0).ToArray(), 4)).ToArray()));
        var generator = SimpleSorterModelGen.makeUniform(rngFactory.SmxFactory, 4, [], 6, simpleSorterModelType.Msrs, true);
        var models = sorterModelSet.create(Guid.NewGuid(), SimpleSorterModelGen.makeSorterModelsFromIndexSpan(0, 24, generator).Select(sorterModel.NewSimple).ToArray(), 12);
        var initial = ToroidalPoolSet.create(new ParallelOptions { MaxDegreeOfParallelism = 1 }, 4, 3, models, tests);
        // Shared identities cannot reveal which neighbor actually delivered a copy.
        var beforePools = initial.Pools.ToArray();
        beforePools[1] = WithMembers(beforePools[1], [..beforePools[1].Members, beforePools[3].Members[0]]);
        var before = new sorterPoolSet(0, initial.TestsId, beforePools, initial.Lattice, Log(0));
        var afterPools = before.Pools.ToArray();
        var born = before.Pools[0].Members[0];
        born = new(Guid.NewGuid(), born.Model, 0, 0, 1, FSharpOption<Guid>.Some(born.Id), born.Evaluation, SorterPoolHistory.empty);
        afterPools[0] = WithMembers(afterPools[0], [..afterPools[0].Members, beforePools[3].Members[0], beforePools[8].Members[0], born]);
        afterPools[3] = WithMembers(afterPools[3], [..afterPools[3].Members, beforePools[0].Members[0]]);
        // Recorded steps must not become a diagonal inference.
        afterPools[4] = WithMembers(afterPools[4], [..afterPools[4].Members, beforePools[0].Members[0]]);
        afterPools[5] = WithMembers(afterPools[5], [..afterPools[5].Members, beforePools[0].Members[0]]);
        sorterPoolMigrationEvent Copy(int generation, int source, int destination, Guid member, bool already = false, bool retained = true)
            => new(generation, beforePools[source].Id, beforePools[destination].Id, member, already, retained);
        var after = SorterPoolSet.validate(new(3, initial.TestsId, afterPools, initial.Lattice, Log(1,
            Copy(2, 3, 0, beforePools[3].Members[0].Id), Copy(2, 8, 0, beforePools[8].Members[0].Id),
            Copy(2, 0, 3, beforePools[0].Members[0].Id), Copy(2, 1, 0, Guid.NewGuid(), retained: false),
            Copy(2, 0, 4, beforePools[0].Members[0].Id), Copy(3, 1, 0, beforePools[3].Members[0].Id, already: true),
            Copy(3, 4, 5, beforePools[0].Members[0].Id))));
        var store = new SortopiaFileDb(temporary.FullName, project);
        var testsKey = DataKey.create(project, "Setup", true, "tests", "1", sortopiaDataType.NewSortableTests(""), [], parameterSet.fromBindings([]), []);
        var testResult = ((ISortopiaDb)store).GetOrCreate(testsKey,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSortableTests(tests))), Token);
        Assert.True(testResult.IsOk);
        string Save(sorterPoolSet snapshot, int mod = 17, string function = "lattice-test", storedDataReference? extra = null)
        {
            var parameters = parameterSet.fromBindings(new[] { ParameterBinding.create(ParamKeys.generationCurrentKey, snapshot.Generation), ParameterBinding.create(ParamKeys.mutationModKey, mod) });
            var key = DataKey.create(project, "Results", false, function, "1", sortopiaDataType.NewSorterPoolSet(""), ListModule.OfSeq(parameters.ParamMap.Keys), parameters,
                ListModule.OfSeq(extra is null ? new[] { testsKey.Reference } : new[] { testsKey.Reference, extra }));
            var result = ((ISortopiaDb)store).GetOrCreate(key,
                FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSet(snapshot))), Token);
            Assert.True(result.IsOk, result.IsError ? result.ErrorValue : "");
            return store.GetPath(key.Reference);
        }
        var beforePath = Save(before); var afterPath = Save(after);
        Save(new(1, before.TestsId, before.Pools, before.Lattice, Log(0, Copy(1, 3, 0, beforePools[3].Members[0].Id, retained: false))));
        Save(new(2, before.TestsId, before.Pools, before.Lattice, null), mod: 18);
        Save(new(2, before.TestsId, before.Pools, before.Lattice, null), function: "unrelated-evolution");
        var dependency = DataKey.create(project, "Setup", true, "other", "1", sortopiaDataType.NewSorterPoolSet(""), [], parameterSet.fromBindings([]), []).Reference;
        Save(new(2, before.TestsId, before.Pools, before.Lattice, null), extra: dependency);
        return new(before, after, beforePath, afterPath);
    }
    private static sorterPool WithMembers(sorterPool pool, sorterPoolMember[] members) => new(pool.Id, pool.RawCeLength, members, pool.Genealogy);
    private static FSharpOption<sorterPoolMigrationLog> Log(int start, params sorterPoolMigrationEvent[] events)
        => FSharpOption<sorterPoolMigrationLog>.Some(new(start, ListModule.OfSeq(events.Reverse())));

    private static sorterPoolSet PlaybackPopulation(Fixture fixture, int count = 3)
    {
        var pools = fixture.After.Pools;
        sorterPoolMigrationEvent[] events = [
            new(2, pools[0].Id, pools[3].Id, pools[0].Members[0].Id, false, true),
            new(7, pools[3].Id, pools[0].Id, pools[3].Members[0].Id, false, false),
            new(11, pools[8].Id, pools[0].Id, pools[8].Members[0].Id, false, true)];
        return new(12, fixture.After.TestsId, pools, fixture.After.Lattice, Log(0, events.Take(count).ToArray()));
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Playback_and_steps_use_recorded_generations_and_stop_at_boundaries()
    {
        var fixture = Create();
        RunSta(() =>
        {
            using var model = new ToroidalLatticeViewModel("", "", PlaybackPopulation(fixture), _ => { });
            model.SelectPool(0);
            Assert.Null(model.Generation!.Generation);
            model.NextCommand.Execute(null);
            Assert.Equal(2, model.Generation.Generation); Assert.False(model.PreviousCommand.CanExecute(null));
            model.NextCommand.Execute(null); Assert.Equal(7, model.Generation.Generation);
            model.PreviousCommand.Execute(null); Assert.Equal(2, model.Generation.Generation);
            model.Generation = model.Generations[0];
            model.PreviousCommand.Execute(null);
            Assert.Equal(11, model.Generation.Generation); Assert.False(model.NextCommand.CanExecute(null));
            model.PlayPauseCommand.Execute(null);
            Assert.True(model.IsPlaying); Assert.Equal("Pause", model.PlayPauseLabel); Assert.Equal(2, model.Generation.Generation);
            model.Generation = model.Generation; // WPF binding echoes must not pause playback.
            Assert.True(model.IsPlaying);
            Assert.Equal(2, Assert.Single(model.VisibleTransfers).Generation);
            model.AdvanceFrame(); Assert.True(model.IsPlaying); Assert.Equal(7, model.Generation.Generation);
            Assert.False(Assert.Single(model.VisibleTransfers).Event.Retained);
            Assert.Contains("2 / 3", model.PlaybackStatus);
            model.AdvanceFrame(); Assert.False(model.IsPlaying); Assert.Equal("Play", model.PlayPauseLabel);
            Assert.Equal(11, model.Generation.Generation); Assert.Single(model.Routes);
            model.AdvanceFrame(); Assert.Equal(11, model.Generation.Generation);
            model.Generation = model.Generations[0]; model.PlayPauseCommand.Execute(null);
            Assert.Equal(2, model.Generation.Generation);
            model.PlayPauseCommand.Execute(null); Assert.False(model.IsPlaying);
        });
    }

    [Fact]
    public void Playback_pauses_for_manual_inspection_stepping_cancellation_and_disposal()
    {
        var fixture = Create();
        RunSta(() =>
        {
            using var model = new ToroidalLatticeViewModel("", "", PlaybackPopulation(fixture), _ => { });
            model.SelectPool(0); model.PlayPauseCommand.Execute(null);
            model.NextCommand.Execute(null);
            Assert.False(model.IsPlaying); Assert.Equal(7, model.Generation!.Generation);
            model.PlayPauseCommand.Execute(null);
            Assert.Equal(7, model.Generation.Generation); // Continue from a paused middle frame.
            model.PreviousCommand.Execute(null); Assert.False(model.IsPlaying); Assert.Equal(2, model.Generation.Generation);
            model.PlayPauseCommand.Execute(null); model.SelectedTransfer = model.VisibleTransfers[0];
            Assert.False(model.IsPlaying);
            model.PlayPauseCommand.Execute(null); Assert.Null(model.SelectedTransfer);
            model.Generation = model.Generations[0]; Assert.False(model.IsPlaying);
            model.PlayPauseCommand.Execute(null); model.SelectPool(3); Assert.False(model.IsPlaying);
            model.PlayPauseCommand.Execute(null); model.Cancel(); Assert.False(model.IsPlaying);
            var generation = model.Generation;
            model.AdvanceFrame(); Assert.Same(generation, model.Generation);
            model.PlayPauseCommand.Execute(null); model.Dispose();
            Assert.False(model.IsPlaying); Assert.False(model.PlayPauseCommand.CanExecute(null));
            Assert.False(model.PreviousCommand.CanExecute(null)); Assert.False(model.NextCommand.CanExecute(null));
            model.AdvanceFrame(); Assert.Null(model.Generation);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Empty_and_single_generation_logs_have_no_automatic_playback(int count)
    {
        var fixture = Create();
        using var model = new ToroidalLatticeViewModel("", "", PlaybackPopulation(fixture, count), _ => { });
        Assert.False(model.PlayPauseCommand.CanExecute(null));
        Assert.Equal(count == 1, model.NextCommand.CanExecute(null));
        Assert.Equal(count == 1, model.PreviousCommand.CanExecute(null));
        if (count == 1)
        {
            model.NextCommand.Execute(null); Assert.Equal(2, model.Generation!.Generation);
            Assert.False(model.NextCommand.CanExecute(null)); Assert.False(model.PreviousCommand.CanExecute(null));
        }
        else Assert.Contains("No recorded", model.PlaybackStatus);
    }

    [Fact]
    public void Dispatcher_timer_advances_playback_without_manual_ticks()
    {
        var fixture = Create();
        RunSta(() =>
        {
            using var model = new ToroidalLatticeViewModel("", "", fixture.After, _ => { });
            model.SelectPool(0);
            var frame = new DispatcherFrame();
            var deadline = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(5) };
            deadline.Tick += (_, _) => frame.Continue = false;
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Generation) && model.Generation?.Generation == 3) frame.Continue = false;
            };
            try
            {
                model.PlaybackSpeed = 0.25;
                deadline.Start(); model.PlayPauseCommand.Execute(null);
                model.PlaybackSpeed = 4;
                Assert.True(model.IsPlaying); Assert.Equal(2, model.Generation!.Generation);
                Dispatcher.PushFrame(frame);
                Assert.Equal(3, model.Generation!.Generation); Assert.False(model.IsPlaying);
                Assert.All(model.VisibleTransfers, transfer => Assert.Equal(3, transfer.Generation));
            }
            finally { deadline.Stop(); }
        });
    }

    [Fact]
    public async Task Recorded_events_resolve_sources_preserve_discarded_copies_and_filter_generations()
    {
        var fixture = Create();
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(fixture.AfterPath)!, Guid.NewGuid() + ".msgpack"), [0xc1]);
        var files = FileInspection.listPoolSnapshots(fixture.AfterPath, Token);
        Assert.Equal(new[] { 0, 1, 3 }, files.Select(f => f.Generation));
        var bytes = files.ToDictionary(f => f.Path, f => File.ReadAllBytes(f.Path));
        using var model = new ToroidalLatticeViewModel(temporary.FullName, fixture.AfterPath, fixture.After, _ => { });
        model.SelectPool(0);
        Assert.Equal(6, model.VisibleTransfers.Count);
        await model.LoadComparisonsAsync();
        Assert.Empty(model.Error);
        Assert.Equal(1, model.Comparison!.Generation);
        Assert.Equal(new[] { 1, 0 }, model.Comparisons.Select(c => c.Generation));
        var shared = model.VisibleTransfers.Where(t => t.MemberId == fixture.Before.Pools[3].Members[0].Id).ToArray();
        Assert.Equal(new[] { 3, 1 }, shared.Select(t => t.Source.Index));
        Assert.Equal(new[] { 2, 3 }, shared.Select(t => t.Generation));
        Assert.True(shared[1].Event.AlreadyPresent);
        Assert.Equal(5, model.Routes.Count);
        var discarded = Assert.Single(model.VisibleTransfers, t => !t.Event.Retained);
        Assert.DoesNotContain(model.Nodes, n => n.MemberIds.Contains(discarded.MemberId));
        model.InspectTransferCommand.Execute(discarded); Assert.Contains("no longer exists", model.Status);
        model.Generation = model.Generations.Single(g => g.Generation == 3);
        Assert.Equal(1, Assert.Single(model.VisibleTransfers).Source.Index); Assert.Single(model.Routes);
        model.Generation = model.Generations[0]; model.SelectedTransfer = shared[0];
        Assert.Equal(3, Assert.Single(model.Routes).Source.Index);
        model.Comparison = model.Comparisons.Single(c => c.Generation == 0);
        await model.PendingComparison;
        Assert.Empty(model.Error); Assert.Equal(7, model.VisibleTransfers.Count);
        Assert.Equal(8, FileInspection.loadPoolMigrationEvents(fixture.AfterPath, fixture.After, 0, Token).Length);
        foreach (var file in bytes) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => FileInspection.loadPoolMigrationEvents(fixture.AfterPath, fixture.After, 0, cancelled.Token));
    }

    [Fact]
    public void Neighbors_wrap_both_axes_and_ignore_empty_self_and_duplicate_sites()
    {
        var fixture = Create();
        using var full = new ToroidalLatticeViewModel("", "", fixture.After, _ => { });
        Assert.Equal(new[] { 1, 3, 4, 8 }, full.Neighbors(full.Nodes[0]).Select(n => n.Index).Order());
        Assert.Equal(full.Nodes[11], full.At(-1, -1));
        foreach (var dimensions in new[] { new[] { 1, 1 }, new[] { 2, 1 }, new[] { 4, 3 } })
        {
            var count = dimensions[0] == 1 ? 1 : 2;
            var pools = fixture.Before.Pools.Take(count).ToArray();
            var mapping = MapModule.OfSeq(pools.Select((pool, i) => Tuple.Create(pool.Id, latticePoint.create(new[] { i, 0 }))));
            var set = SorterPoolSet.withLattice(dimensions, mapping, new(0, fixture.Before.TestsId, pools, null, null));
            using var model = new ToroidalLatticeViewModel("", "", set, _ => { });
            Assert.Equal(count - 1, model.Neighbors(model.Nodes[0]).Count);
            Assert.Equal(SorterPoolSet.getNeighbors(pools[0].Id, set).Select(p => p.Id).Order(), model.Neighbors(model.Nodes[0]).Select(n => n.Id).Order());
        }
    }

    [Fact]
    public async Task Missing_comparison_clears_old_arrows_and_allows_retry_without_losing_pool_selection()
    {
        var fixture = Create();
        using var model = new ToroidalLatticeViewModel(temporary.FullName, fixture.AfterPath, fixture.After, _ => { });
        model.SelectPool(3);
        await model.LoadComparisonsAsync();
        Assert.NotEmpty(model.Routes);
        File.Delete(model.Comparisons.Single(c => c.Generation == 1).Path);
        model.Comparison = model.Comparisons.Single(c => c.Generation == 0);
        await model.PendingComparison;
        Assert.NotEmpty(model.Error); Assert.Empty(model.Routes); Assert.Empty(model.VisibleTransfers);
        Assert.Equal(3, model.SelectedPool!.Index); Assert.False(model.IsBusy);
        await model.LoadComparisonsAsync();
        Assert.Empty(model.Error); Assert.NotEmpty(model.Routes);
    }

    [Fact]
    public async Task Legacy_snapshots_show_unavailable_history_and_never_infer_paths()
    {
        var fixture = Create();
        var legacy = new sorterPoolSet(3, fixture.After.TestsId, fixture.After.Pools, fixture.After.Lattice, null);
        using var model = new ToroidalLatticeViewModel(temporary.FullName, fixture.AfterPath, legacy, _ => { });
        model.SelectPool(0); await model.LoadComparisonsAsync();
        Assert.False(model.HasRecordedHistory); Assert.Empty(model.Routes); Assert.Empty(model.VisibleTransfers);
        Assert.False(model.LoadComparisonsCommand.CanExecute(null)); Assert.Contains("not recorded", model.Status);
        Assert.False(model.PlayPauseCommand.CanExecute(null)); Assert.False(model.PreviousCommand.CanExecute(null)); Assert.False(model.NextCommand.CanExecute(null));
        Assert.Throws<InvalidOperationException>(() => FileInspection.loadPoolMigrationEvents(fixture.AfterPath, legacy, 0, Token));
        var gap = new sorterPoolSet(3, fixture.After.TestsId, fixture.After.Pools, fixture.After.Lattice, Log(3));
        Assert.Throws<InvalidOperationException>(() => FileInspection.loadPoolMigrationEvents(fixture.AfterPath, gap, 0, Token));
    }

    [Fact]
    public async Task Snapshot_selection_and_comparison_inspection_share_pool_and_member_selection()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(temporary.FullName, fixture.AfterPath);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.Empty(model.Error); Assert.True(model.HasLattice); Assert.True(model.ShowLattice);
        var lattice = model.Lattice!;
        lattice.SelectPoolCommand.Execute(lattice.Nodes[3]);
        Assert.Equal(3, model.SelectedPool!.Index); Assert.Equal(3, lattice.SelectedPool!.Index);
        Assert.Equal(model.SelectedMember!.Id, lattice.SelectedMemberId);
        model.SelectedPool = model.Pools[8];
        Assert.Equal(8, lattice.SelectedPool.Index);
        await lattice.LoadComparisonsAsync();
        lattice.SelectPoolCommand.Execute(lattice.Nodes[0]);
        var arrival = lattice.VisibleTransfers[0];
        lattice.InspectTransferCommand.Execute(arrival);
        Assert.Equal(arrival.MemberId, model.SelectedMember!.Id);
        Assert.Equal(arrival.MemberId, lattice.SelectedMemberId);
        await model.PendingPreview;
        Assert.NotNull(model.Network);
        model.Dispose(); Assert.False(lattice.LoadComparisonsCommand.CanExecute(null));
        Assert.Empty(lattice.VisibleTransfers);
        using var initial = new ToroidalLatticeViewModel(temporary.FullName, fixture.BeforePath, fixture.Before, _ => { });
        await initial.LoadComparisonsAsync();
        Assert.Empty(initial.Routes); Assert.Contains("0 copies", initial.Status); Assert.Empty(initial.Error);
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Messages.Add(message); }
    }

    [Fact]
    public void Diagram_resources_can_be_shared_across_dispatchers()
    {
        var fixture = Create();
        for (var i = 0; i < 2; i++)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var model = new ToroidalLatticeViewModel("", "", fixture.After, _ => { });
                    model.SelectPool(0); model.SelectedMemberId = fixture.After.Pools[0].Members[0].Id;
                    var diagram = new ToroidalLatticeDiagram { Model = model };
                    diagram.Measure(new Size(500, 400)); diagram.Arrange(new Rect(0, 0, 500, 400));
                    var image = new RenderTargetBitmap(500, 400, 96, 96, PixelFormats.Pbgra32); image.Render(diagram);
                }
                catch (Exception e) { failure = e; }
            });
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Fact]
    public void Lattice_view_renders_wraparound_links_and_selects_pools_without_binding_errors()
    {
        var fixture = Create();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                using var errors = new BindingErrors();
                PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
                using var model = new SnapshotMembersViewModel(temporary.FullName, fixture.AfterPath);
                SnapshotMembersView? view = null;
                try
                {
                    await model.LoadAsync(); await model.PendingPreview;
                    view = new SnapshotMembersView { DividerSettings = new(Path.Combine(temporary.FullName, "layout.json")), DataContext = model };
                    await model.Lattice!.LoadComparisonsAsync();
                    model.Lattice.SelectPoolCommand.Execute(model.Lattice.Nodes[0]);
                    void Layout() { view.Measure(new Size(1200, 900)); view.Arrange(new Rect(0, 0, 1200, 900)); view.UpdateLayout(); }
                    Layout();
                    var control = (ToroidalLatticeView)view.FindName("PoolLatticeView");
                    var diagram = (ToroidalLatticeDiagram)control.FindName("LatticeDiagram");
                    Assert.Equal(Visibility.Visible, control.Visibility);
                    Assert.Same(model.Lattice, diagram.Model);
                    Assert.True(diagram.ActualHeight >= 85);
                    foreach (var node in model.Lattice.Nodes) Assert.Same(node, diagram.NodeAt(diagram.Center(node)));
                    Assert.Equal(2, diagram.Segments(model.Lattice.Nodes[3], model.Lattice.Nodes[0]).Length);
                    Assert.Equal(2, diagram.Segments(model.Lattice.Nodes[8], model.Lattice.Nodes[0]).Length);
                    Assert.Single(diagram.Segments(model.Lattice.Nodes[1], model.Lattice.Nodes[0]));
                    model.ShowLattice = false; Layout(); Assert.Equal(Visibility.Collapsed, control.Visibility);
                    model.ShowLattice = true; Layout();
                    ((Expander)control.FindName("MigrationDetails")).IsExpanded = true; Layout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Layout();
                    var arrivals = (DataGrid)control.FindName("TransfersGrid");
                    Assert.Equal(6, arrivals.Items.Count);
                    Assert.True(arrivals.Columns[1].ActualWidth >= 85);
                    var lattice = model.Lattice;
                    var play = (Button)control.FindName("PlayPauseButton");
                    Assert.Same(lattice.PlayPauseCommand, play.Command);
                    Assert.Same(lattice.PreviousCommand, ((Button)control.FindName("PreviousGenerationButton")).Command);
                    Assert.Same(lattice.NextCommand, ((Button)control.FindName("NextGenerationButton")).Command);
                    var speed = (ComboBox)control.FindName("PlaybackSpeedSelector");
                    Assert.Equal(new[] { 0.25, 0.5, 1, 2, 4 }, speed.Items.Cast<double>());
                    Assert.Equal(1d, speed.SelectedItem);
                    speed.SelectedItem = 0.5; Layout();
                    Assert.Equal(0.5, lattice.PlaybackSpeed); Assert.False(lattice.IsPlaying);
                    Assert.Contains("1500 ms", Assert.IsType<string>(speed.ToolTip));
                    play.Command.Execute(null); Layout();
                    Assert.True(lattice.IsPlaying); Assert.Equal("Pause", play.Content);
                    Assert.Equal(2, ((LatticeGenerationChoice)((ComboBox)control.FindName("MigrationGenerationSelector")).SelectedItem).Generation);
                    Assert.Equal(5, arrivals.Items.Count);
                    speed.SelectedItem = 4d; Layout();
                    Assert.Equal(4d, lattice.PlaybackSpeed); Assert.True(lattice.IsPlaying);
                    Assert.Equal(2, lattice.Generation!.Generation); Assert.Equal(5, arrivals.Items.Count);
                    lattice.PlaybackSpeed = 2; Layout(); Assert.Equal(2d, speed.SelectedItem);
                    lattice.PlaybackSpeed = double.NaN; Assert.Equal(2d, lattice.PlaybackSpeed);
                    lattice.AdvanceFrame(); Layout();
                    Assert.False(lattice.IsPlaying); Assert.Equal("Play", play.Content);
                    Assert.Equal(3, ((LatticeGenerationChoice)((ComboBox)control.FindName("MigrationGenerationSelector")).SelectedItem).Generation);
                    Assert.Equal(3, Assert.IsType<LatticeTransfer>(Assert.Single(arrivals.Items.Cast<object>())).Generation);
                    Assert.Equal(lattice.Nodes[1], Assert.Single(lattice.Routes).Source);
                    play.Command.Execute(null); Layout(); Assert.True(lattice.IsPlaying);
                    model.ShowLattice = false; Layout(); Assert.False(lattice.IsPlaying);
                    model.ShowLattice = true; Layout();
                    lattice.PlayPauseCommand.Execute(null);
                    control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); Assert.False(lattice.IsPlaying);
                    lattice.PlayPauseCommand.Execute(null);
                    control.DataContext = null; Assert.False(lattice.IsPlaying);
                    control.DataContext = lattice;
                    lattice.PlayPauseCommand.Execute(null);
                    var reload = lattice.LoadComparisonsAsync();
                    Assert.False(lattice.IsPlaying); Assert.False(lattice.PlayPauseCommand.CanExecute(null));
                    Assert.False(lattice.PreviousCommand.CanExecute(null)); Assert.False(lattice.NextCommand.CanExecute(null));
                    await reload;
                    Assert.False(lattice.IsPlaying); Assert.True(lattice.PlayPauseCommand.CanExecute(null));
                    Assert.Equal(2d, lattice.PlaybackSpeed); Assert.Equal(2d, speed.SelectedItem);
                    lattice.PlayPauseCommand.Execute(null); model.Cancel(); Assert.False(lattice.IsPlaying);
                    lattice.PlaybackSpeed = 1;
                    lattice.Generation = lattice.Generations[0]; Layout();
                    Assert.Empty(errors.Messages);
                    // Optional local visual artifact for manual inspection; no files in normal runs.
                    if (Environment.GetEnvironmentVariable("SORTOPIA_LATTICE_PREVIEW") is { Length: > 0 } preview)
                    {
                        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(21, 29, 40)), Child = view };
                        host.Measure(new Size(1200, 900)); host.Arrange(new Rect(0, 0, 1200, 900)); host.UpdateLayout();
                        var image = new RenderTargetBitmap(1200, 900, 96, 96, PixelFormats.Pbgra32); image.Render(host);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                        using var file = File.Create(preview); encoder.Save(file);
                    }
                }
                catch (Exception e) { failure = e; }
                finally
                {
                    if (view is not null) view.DataContext = null;
                    PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public void Dispose() => temporary.Delete(true);
}
