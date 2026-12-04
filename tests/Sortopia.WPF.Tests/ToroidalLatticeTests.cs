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
        // Two neighbors already have the same logical member, making its source ambiguous.
        var beforePools = initial.Pools.ToArray();
        beforePools[1] = WithMembers(beforePools[1], [..beforePools[1].Members, beforePools[3].Members[0]]);
        var before = new sorterPoolSet(0, initial.TestsId, beforePools, initial.Lattice);
        var afterPools = before.Pools.ToArray();
        var born = before.Pools[0].Members[0];
        born = new(Guid.NewGuid(), born.Model, 0, 0, 1, FSharpOption<Guid>.Some(born.Id), born.Evaluation, SorterPoolHistory.empty);
        afterPools[0] = WithMembers(afterPools[0], [..afterPools[0].Members, beforePools[3].Members[0], beforePools[8].Members[0], born]);
        afterPools[3] = WithMembers(afterPools[3], [..afterPools[3].Members, beforePools[0].Members[0]]);
        // A diagonal earlier location must not be drawn as a direct migration edge.
        afterPools[5] = WithMembers(afterPools[5], [..afterPools[5].Members, beforePools[0].Members[0]]);
        var after = SorterPoolSet.validate(new(3, initial.TestsId, afterPools, initial.Lattice));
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
        Save(new(1, before.TestsId, before.Pools, before.Lattice));
        Save(new(2, before.TestsId, before.Pools, before.Lattice), mod: 18);
        Save(new(2, before.TestsId, before.Pools, before.Lattice), function: "unrelated-evolution");
        var dependency = DataKey.create(project, "Setup", true, "other", "1", sortopiaDataType.NewSorterPoolSet(""), [], parameterSet.fromBindings([]), []).Reference;
        Save(new(2, before.TestsId, before.Pools, before.Lattice), extra: dependency);
        return new(before, after, beforePath, afterPath);
    }
    private static sorterPool WithMembers(sorterPool pool, sorterPoolMember[] members) => new(pool.Id, pool.RawCeLength, members, pool.Genealogy);

    [Fact]
    public async Task Comparison_uses_matching_invocation_and_reports_possible_sources_without_inventing_events()
    {
        var fixture = Create();
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(fixture.AfterPath)!, Guid.NewGuid() + ".msgpack"), [0xc1]);
        var files = FileInspection.listPoolSnapshots(fixture.AfterPath, Token);
        Assert.Equal(new[] { 0, 1, 3 }, files.Select(f => f.Generation));
        var bytes = files.ToDictionary(f => f.Path, f => File.ReadAllBytes(f.Path));
        using var model = new ToroidalLatticeViewModel(temporary.FullName, fixture.AfterPath, fixture.After, _ => { });
        await model.LoadComparisonsAsync();
        Assert.Empty(model.Error);
        Assert.Equal(1, model.Comparison!.Generation);
        Assert.Equal(new[] { 1, 0 }, model.Comparisons.Select(c => c.Generation));
        var arrivals = model.Compare(fixture.Before, Token);
        Assert.Equal(5, arrivals.Length);
        var ambiguous = Assert.Single(arrivals, a => a.Destination.Index == 0 && a.MemberId == fixture.Before.Pools[3].Members[0].Id);
        Assert.Equal(new[] { 1, 3 }, ambiguous.PossibleSources.Select(n => n.Index));
        Assert.Single(arrivals, a => a.Destination.Index == 0 && a.PossibleSources.Count == 1 && a.PossibleSources[0].Index == 8);
        var born = Assert.Single(arrivals, a => a.EarlierSourceCount == 0);
        Assert.Empty(born.PossibleSources);
        var diagonal = Assert.Single(arrivals, a => a.Destination.Index == 5);
        Assert.Equal(1, diagonal.EarlierSourceCount); Assert.Empty(diagonal.PossibleSources);
        Assert.DoesNotContain(model.Routes, r => r.Destination.Index == 5);
        Assert.Equal(4, model.Routes.Count);
        model.SelectPool(0); Assert.Equal(3, model.VisibleArrivals.Count);
        Assert.Contains("not recorded events", model.Status);
        foreach (var file in bytes) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => model.Compare(fixture.Before, cancelled.Token));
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
            var set = SorterPoolSet.withLattice(dimensions, mapping, new(0, fixture.Before.TestsId, pools, null!));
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
        File.Delete(fixture.BeforePath);
        model.Comparison = model.Comparisons.Single(c => c.Generation == 0);
        await model.PendingComparison;
        Assert.NotEmpty(model.Error); Assert.Empty(model.Routes); Assert.Empty(model.VisibleArrivals);
        Assert.Equal(3, model.SelectedPool!.Index); Assert.False(model.IsBusy);
        await model.LoadComparisonsAsync();
        Assert.Empty(model.Error); Assert.Single(model.Comparisons); Assert.NotEmpty(model.Routes);
        File.Delete(model.Comparisons[0].Path);
        await model.LoadComparisonsAsync();
        Assert.Empty(model.Comparisons); Assert.Null(model.Comparison); Assert.Empty(model.Routes); Assert.Empty(model.VisibleArrivals);
    }

    [Fact]
    public void Comparison_rejects_incompatible_populations_and_initial_snapshots_have_no_comparison()
    {
        var fixture = Create();
        using var model = new ToroidalLatticeViewModel("", "", fixture.After, _ => { });
        Assert.Throws<InvalidOperationException>(() => model.Compare(fixture.After, Token));
        Assert.Throws<InvalidOperationException>(() => model.Compare(new(0, Guid.NewGuid(), fixture.Before.Pools, fixture.Before.Lattice), Token));
        Assert.Throws<InvalidOperationException>(() => model.Compare(new(0, fixture.Before.TestsId, fixture.Before.Pools, null!), Token));
        var reversed = fixture.Before.Pools.Reverse().ToArray();
        var reordered = new sorterPoolSet(0, fixture.Before.TestsId, reversed, fixture.Before.Lattice);
        Assert.Equal(5, model.Compare(reordered, Token).Length);
        var moved = SorterPoolSet.withLattice([5, 3], fixture.Before.Lattice.Value.Positions, fixture.Before);
        Assert.Throws<InvalidOperationException>(() => model.Compare(moved, Token));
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
        var arrival = lattice.VisibleArrivals[0];
        lattice.InspectArrivalCommand.Execute(arrival);
        Assert.Equal(arrival.MemberId, model.SelectedMember!.Id);
        Assert.Equal(arrival.MemberId, lattice.SelectedMemberId);
        await model.PendingPreview;
        Assert.NotNull(model.Network);
        model.Dispose(); Assert.False(lattice.LoadComparisonsCommand.CanExecute(null));
        Assert.Empty(lattice.VisibleArrivals);
        using var initial = new ToroidalLatticeViewModel(temporary.FullName, fixture.BeforePath, fixture.Before, _ => { });
        await initial.LoadComparisonsAsync();
        Assert.Empty(initial.Comparisons); Assert.Contains("No earlier", initial.Status); Assert.Empty(initial.Error);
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
                    var arrivals = (DataGrid)control.FindName("ArrivalsGrid");
                    Assert.Equal(3, arrivals.Items.Count);
                    Assert.True(arrivals.Columns[0].ActualWidth >= 85);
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
