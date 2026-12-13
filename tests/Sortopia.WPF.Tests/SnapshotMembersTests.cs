using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Models.Sorting.Serialization;
using Sortopia.Permutations;
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class SnapshotMembersTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-snapshot-members-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private sealed record Fixture(string Folder, Dictionary<int, string> Paths, List<sorterPoolSet> Observed, sortableTests Tests, string TestsPath);

    private Fixture Create(bool uf4 = false, bool genealogy = true, bool prefixed = false, int poolCount = 2, bool duplicateMembers = false, bool emptyFirstPool = false)
    {
        var folder = Path.Combine(temporary.FullName, Guid.NewGuid().ToString());
        var project = Guid.NewGuid();
        ce[] prefix = prefixed ? [ce.create(0, 1), ce.create(2, 3)] : [];
        var generator = SimpleSorterModelGen.makeUniform(rngFactory.SmxFactory, 8, prefix, 6,
            uf4 ? simpleSorterModelType.Msuf4 : simpleSorterModelType.Msrs, true);
        var models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan(0, 6, generator).Select(sorterModel.NewSimple).ToArray();
        var source = sorterModelSet.create(Guid.NewGuid(), models, 24);
        var tests = sortableTests.NewBools(sortableBinaryTests.create(Guid.NewGuid(), 8,
            Enumerable.Range(0, 256).Select(mask => sortableBoolArray.create(Enumerable.Range(0, 8).Select(bit => (mask & (1 << bit)) != 0).ToArray(), 8).SortByCes(prefix)).ToArray()));
        var mutation = sorterModelMutator.NewSimple(uf4
            ? SimpleSorterModelMutator.getMsuf4ModelMutator(8, rngFactory.SmxFactory, true, 0.4, 0.4, 1, 1, 1, mutatorVariant.V1)
            : SimpleSorterModelMutator.getMsrsModelMutator(rngFactory.SmxFactory, true, 0.4, 1, 1, 1, mutatorVariant.V1));
        var settings = new standardSgdSettings(poolCount, 3, poolCount * 3, 0, 0, 3, InitialSorterSelection.defaultValue, 4, 17, 2, 1, true, distinctSorterHashes.None,
            SorterEvalMeasure.stageBiased_UnsortedCount, true);
        var observed = new List<sorterPoolSet>();
        StandardSgd.runObservedWithSnapshots(SetModule.OfSeq(new[] { 0, 2, 4 }), FuncConvert.FromAction<sorterPoolSet>(observed.Add),
            new ParallelOptions { MaxDegreeOfParallelism = 1 }, settings, mutation, source, tests);
        var parameters = parameterSet.fromBindings(new[] {
            ParameterBinding.fromText("RngType", parameterValueType.Text, "SplitMix64"),
            ParameterBinding.fromText("MutatorVariantKey", parameterValueType.Text, "V1"),
            ParameterBinding.fromText("SeedModificationRate", parameterValueType.Floating, "0.4"),
            ParameterBinding.fromText("ModificationRate", parameterValueType.Floating, "0.4"),
            ParameterBinding.fromText("OrthoRate", parameterValueType.Floating, "1"),
            ParameterBinding.fromText("ParaRate", parameterValueType.Floating, "1"),
            ParameterBinding.fromText("SelfSymRate", parameterValueType.Floating, "1"),
            ParameterBinding.fromText("MutationMod", parameterValueType.Integer, "17") });
        // Resolve exact saved test inputs without needing run definitions or source models.
        var dependency = DataKey.create(project, "Setup", true, "source", "1", sortopiaDataType.NewSorterModelSet(""), [], parameterSet.fromBindings([]), []).Reference;
        var store = new SortopiaFileDb(folder, project);
        var testsKey = DataKey.create(project, "Setup", true, "tests", "1", sortopiaDataType.NewSortableTests(""), [], parameterSet.fromBindings([]), []);
        var savedTests = ((ISortopiaDb)store).GetOrCreate(testsKey,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSortableTests(tests))), Token);
        Assert.True(savedTests.IsOk);
        var paths = new Dictionary<int, string>();
        foreach (var generation in new[] { 0, 2, 4 })
        {
            var query = parameters.WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, generation));
            var key = DataKey.create(project, "Results", false, uf4 ? ResultsFunctionNames.standardMsuf4SimpleSgd : ResultsFunctionNames.standardMsrsSimpleSgd,
                uf4 ? SgdFunctions.standardMsuf4Simple.Version : SgdFunctions.standardMsrsSimple.Version,
                sortopiaDataType.NewSorterPoolSet(""), ListModule.OfSeq(query.ParamMap.Keys), query, ListModule.OfSeq(new[] { dependency, testsKey.Reference }));
            var snapshot = observed[generation];
            if (!genealogy) snapshot = new(snapshot.Generation, snapshot.TestsId, snapshot.Pools.Select(p => new sorterPool(p.Id, p.RawCeLength,
                p.Members.Select(m => new sorterPoolMember(m.Id, m.Model, m.MutationIndex, m.MutationMod, m.Birthday, m.Lifespan, m.ParentId, m.Evaluation, SorterPoolHistory.empty)).ToArray(), null!)).ToArray(), snapshot.Lattice);
            if (duplicateMembers) snapshot = new(snapshot.Generation, snapshot.TestsId, snapshot.Pools.Select(p =>
                new sorterPool(p.Id, p.RawCeLength, snapshot.Pools[0].Members, null!)).ToArray(), snapshot.Lattice);
            if (emptyFirstPool)
            {
                var pools = snapshot.Pools.Select((pool, index) => index == 0 ? new sorterPool(pool.Id, pool.RawCeLength, [], pool.Genealogy) : pool).ToArray();
                snapshot = SorterPoolSet.withLattice([pools.Length, 1], MapModule.OfSeq(pools.Select((pool, index) => Tuple.Create(pool.Id, latticePoint.create([index, 0])))),
                    new sorterPoolSet(snapshot.Generation, snapshot.TestsId, pools, null));
            }
            var result = ((ISortopiaDb)store).GetOrCreate(key,
                FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSet(snapshot))), Token);
            Assert.True(result.IsOk, result.IsError ? result.ErrorValue : "");
            paths[generation] = store.GetPath(key.Reference);
        }
        return new(folder, paths, observed, tests, store.GetPath(testsKey.Reference));
    }

    [Fact]
    public async Task Empty_first_pool_loads_and_other_pools_still_support_ancestry()
    {
        var fixture = Create(emptyFirstPool: true);
        using var page = new FileInspectorPageViewModel(() => { }, _ => null);
        await page.OpenFileAsync(fixture.Folder, fixture.Paths[4]);
        var model = page.SnapshotMembers!;
        await model.LoadAsync();
        model.SelectedPool = model.Pools[0];
        Assert.Empty(model.Error); Assert.Empty(model.Members);
        Assert.Null(model.SelectedMember); Assert.False(model.HasAncestors);
        model.SelectedPool = model.Pools[1];
        model.SelectedMember = model.Members.Last();
        await model.PendingAncestors;
        await model.LoadAncestorsAsync();
        Assert.Empty(model.Error); Assert.NotEmpty(model.Lineage);
    }

    [Fact]
    public async Task Snapshot_file_columns_put_generation_second_and_metadata_last_and_keep_numeric_sorting()
    {
        var fixture = Create();
        using var snapshots = new FileInspectorPageViewModel(() => { }, _ => null);
        using var ordinary = new FileInspectorPageViewModel(() => { }, _ => null);
        await snapshots.OpenRootAsync(Path.GetDirectoryName(fixture.Paths[4])!);
        await ordinary.OpenRootAsync(fixture.Folder);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var page = new FileInspectorPage();
            try
            {
                var grid = (DataGrid)page.FindName("FileList");
                foreach (var model in new[] { snapshots, ordinary, snapshots })
                {
                    page.DataContext = model;
                    page.Measure(new Size(1500, 900)); page.Arrange(new Rect(0, 0, 1500, 900)); page.UpdateLayout();
                    var columns = grid.Columns.OrderBy(column => column.DisplayIndex).ToArray();
                    Assert.Equal("Name", columns[0].Header);
                    if (ReferenceEquals(model, snapshots))
                    {
                        Assert.Equal("GenerationCurrent", columns[1].Header);
                        Assert.Equal(new[] { "Created", "Size" }, columns.TakeLast(2).Select(column => column.Header));
                        Assert.Contains(columns.Skip(2).SkipLast(2), column => Equals(column.Header, "MutationMod"));
                        grid.Items.SortDescriptions.Clear();
                        grid.Items.SortDescriptions.Add(new(columns[1].SortMemberPath, ListSortDirection.Descending));
                        Assert.Equal(new int?[] { 4, 2, 0 }, grid.Items.Cast<InspectorFile>().Select(row => row.GenerationCurrent));
                    }
                    else Assert.Equal(new[] { "Name", "Created", "Size" }, columns.Select(column => column.Header));
                }
            }
            catch (Exception e) { failure = e; }
            finally { page.DataContext = null; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Snapshot_selection_reconstructs_models_from_saved_queries_without_run_metadata(bool uf4)
    {
        var fixture = Create(uf4);
        var bytes = fixture.Paths.ToDictionary(p => p.Key, p => File.ReadAllBytes(p.Value));
        using var page = new FileInspectorPageViewModel(() => { }, _ => null);
        await page.OpenFileAsync(fixture.Folder, fixture.Paths[4]);
        Assert.Empty(page.Error); Assert.True(page.HasSnapshotMembers);
        var model = page.SnapshotMembers!;
        Assert.False(model.HasSnapshot); // Header inspection remains cheap.
        Assert.False(model.CanChooseTestedLayouts);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.True(model.CanChooseTestedLayouts);
        Assert.Empty(model.Error); Assert.Equal(2, model.Pools.Count); Assert.NotNull(model.Network);
        model.SelectedPool = model.Pools[1];
        model.SelectedMember = model.Members.Last();
        await model.LoadAncestorsAsync();
        Assert.Empty(model.Error); Assert.Equal(3, model.Lineage.Count);
        Assert.Equal("Previous snapshot", model.Lineage[0].Role);
        Assert.Equal(model.SelectedMember.Id, model.Lineage[^1].Id);
        foreach (var row in model.Lineage)
        {
            var historical = fixture.Observed.SelectMany(s => s.Pools[1].Members).First(m => m.Id == row.Id);
            Assert.Equal(MessagePackSetup.serialize(SorterModelDto.fromDomain(historical.Model)),
                MessagePackSetup.serialize(SorterModelDto.fromDomain(row.Ancestor.Model)));
            model.SelectedAncestor = row; await model.PendingPreview;
            Assert.Contains(row.Id.ToString(), model.PreviewDetails); Assert.NotNull(model.Network);
        }
        Assert.Contains("generation 2", model.AncestryStatus);
        model.SelectedAncestor = model.Lineage[0]; await model.PendingPreview;
        model.SelectedTab = 0; await model.PendingPreview;
        Assert.Equal("Selected member", model.PreviewTitle);
        Assert.Contains(model.SelectedMember.Id.ToString(), model.PreviewDetails);
        model.SelectedTab = 1; await model.PendingPreview;
        Assert.Equal("Previous snapshot", model.PreviewTitle);
        Assert.Contains(model.Lineage[0].Id.ToString(), model.PreviewDetails);
        var ancestryStatus = model.AncestryStatus;
        model.Cancel(); Assert.Equal(ancestryStatus, model.AncestryStatus);
        foreach (var saved in bytes) Assert.Equal(saved.Value, File.ReadAllBytes(fixture.Paths[saved.Key]));
        Assert.False(Directory.Exists(Path.Combine(fixture.Folder, "runParameters")));
        await page.InspectAsync(null);
        Assert.Null(page.SnapshotMembers); Assert.False(model.AncestorsCommand.CanExecute(null));
        Assert.Empty(model.Lineage); Assert.Null(model.Network);
    }

    [Fact]
    public async Task Pool_plot_counts_members_and_keeps_table_and_plot_selection_in_sync()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        foreach (var pool in model.Pools)
        {
            model.SelectedPool = pool;
            Assert.Equal(pool.Pool!.Members.Length, model.MemberPlot.Counts.Values.Sum());
            foreach (var group in model.Members.GroupBy(row => new Point(row.CeCount, row.StageCount)))
                Assert.Equal(group.LongCount(), model.MemberPlot.Counts[group.Key]);
            var member = model.Members.Last();
            model.SelectedMember = member;
            var point = new Point(member.CeCount, member.StageCount);
            Assert.Equal(point, model.SelectedMemberPosition);
            Assert.Contains($"{model.MemberPlot.Counts[point]} member(s)", model.MemberPlotSelection);
            model.SelectedTab = 1;
            model.SelectMemberPointCommand.Execute(point);
            Assert.Equal(0, model.SelectedTab); Assert.Same(member, model.SelectedMember);
            Assert.Equal(model.Members.Where(row => new Point(row.CeCount, row.StageCount) == point), model.VisibleMembers);

            var first = model.Members[0];
            var firstPoint = new Point(first.CeCount, first.StageCount);
            model.SelectMemberPointCommand.Execute(firstPoint);
            await model.PendingPreview;
            Assert.Equal(firstPoint, model.SelectedMemberPosition);
            Assert.Equal(model.Members.Where(row => new Point(row.CeCount, row.StageCount) == firstPoint), model.VisibleMembers);
            Assert.Contains(model.SelectedMember!.Id.ToString(), model.PreviewDetails);
            Assert.NotNull(model.Network);
            var selected = model.SelectedMember;
            model.SelectMemberPointCommand.Execute(new Point(-1, -1));
            Assert.Same(selected, model.SelectedMember);
        }
        model.SelectedPool = null; await model.PendingPreview;
        Assert.Empty(model.MemberPlot.Counts); Assert.Null(model.SelectedMemberPosition);
        Assert.False(model.SelectMemberPointCommand.CanExecute(null));
        Assert.Empty(model.VisibleMembers); Assert.False(model.HasMemberFilter);
    }

    [Fact]
    public async Task Plot_filter_includes_every_matching_member_and_resets_without_changing_the_pool_plot()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        var plot = model.MemberPlot;
        var matching = model.Members.GroupBy(row => new Point(row.CeCount, row.StageCount)).OrderByDescending(group => group.Count()).First();
        Assert.True(matching.Count() > 1); Assert.True(matching.Count() < model.Members.Count);
        model.SelectMemberPointCommand.Execute(matching.Key);
        Assert.True(model.HasMemberFilter); Assert.Equal(matching, model.VisibleMembers);
        Assert.Same(plot, model.MemberPlot);
        var member = matching.Last();
        model.SelectedMember = member; await model.LoadAncestorsAsync();
        var lineage = model.Lineage;
        model.SelectMemberPointCommand.Execute(matching.Key);
        Assert.Same(member, model.SelectedMember); Assert.Same(lineage, model.Lineage);
        model.ShowAllMembersCommand.Execute(null);
        Assert.False(model.HasMemberFilter); Assert.Equal(model.Members, model.VisibleMembers);
        Assert.Same(member, model.SelectedMember); Assert.Same(lineage, model.Lineage); Assert.Same(plot, model.MemberPlot);
        Assert.False(model.ShowAllMembersCommand.CanExecute(null));
        model.SelectMemberPointCommand.Execute(matching.Key);
        model.SelectedPool = model.Pools[1];
        Assert.False(model.HasMemberFilter); Assert.Equal(model.Members, model.VisibleMembers);
        model.SelectMemberPointCommand.Execute(model.MemberPlot.Counts.Keys.First());
        await model.LoadAsync(); await model.PendingPreview;
        Assert.False(model.HasMemberFilter); Assert.Equal(model.Members, model.VisibleMembers);
        Assert.Contains(model.SelectedMember!, model.VisibleMembers);
    }

    [Fact]
    public async Task Ancestors_tab_loads_its_own_plot_and_keeps_row_highlights_separate_from_member_filtering()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        var point = model.MemberPlot.Counts.Keys.First();
        model.SelectPlotPointCommand.Execute(point);
        var member = model.SelectedMember;
        var visible = model.VisibleMembers;
        model.SelectedTab = 1;
        await model.PendingAncestors;
        Assert.Empty(model.Error); Assert.NotEmpty(model.Lineage);
        Assert.Same(model.AncestorPlot, model.Plot);
        var sharedBounds = Rect.Union(model.MemberPlot.Bounds, model.AncestorPlot.Bounds);
        Assert.Equal(sharedBounds, model.PlotBounds);
        Assert.Equal(model.Lineage.Count, model.Plot.Counts.Values.Sum());
        foreach (var row in model.Lineage)
        {
            model.SelectedAncestor = row; await model.PendingPreview;
            Assert.Equal(new Point(row.CeCount, row.StageCount), model.SelectedPlotPosition);
            Assert.Contains(row.ShortId, model.PlotSelection);
            Assert.Contains(row.Id.ToString(), model.PreviewDetails);
        }
        var ancestor = model.SelectedAncestor;
        model.SelectPlotPointCommand.Execute(model.SelectedPlotPosition);
        Assert.True(model.HasAncestorFilter);
        var visibleAncestors = model.VisibleAncestors;
        Assert.Same(ancestor, model.SelectedAncestor); // Keep the exact row when ancestors share a point.
        model.SelectPlotPointCommand.Execute(new Point(-1, -1));
        Assert.Same(ancestor, model.SelectedAncestor);
        Assert.Same(member, model.SelectedMember); Assert.Same(visible, model.VisibleMembers);
        model.SelectedTab = 0; await model.PendingPreview;
        Assert.Equal(sharedBounds, model.PlotBounds);
        Assert.Same(model.MemberPlot, model.Plot); Assert.Equal(point, model.SelectedPlotPosition);
        Assert.True(model.HasMemberFilter); Assert.Equal("Selected member", model.PreviewTitle);
        model.SelectedTab = 1; await model.PendingPreview;
        Assert.Same(ancestor, model.SelectedAncestor); Assert.Same(model.AncestorPlot, model.Plot);
        Assert.Same(visibleAncestors, model.VisibleAncestors); Assert.True(model.HasAncestorFilter);
        Assert.Equal(sharedBounds, model.PlotBounds);
        model.SelectedPool = model.Pools[1]; await model.PendingPreview;
        Assert.Equal(0, model.SelectedTab); Assert.Empty(model.AncestorPlot.Counts);
        Assert.Null(model.SelectedAncestor); Assert.Empty(model.VisibleAncestors); Assert.False(model.HasAncestorFilter);
        Assert.Equal(model.MemberPlot.Bounds, model.PlotBounds);
    }

    [Fact]
    public async Task Ancestor_plot_filters_all_matching_rows_and_show_all_preserves_selection_and_preview()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        var foundSharedPosition = false;
        var foundHiddenRows = false;
        foreach (var pool in model.Pools)
        {
            model.SelectedPool = pool;
            foreach (var member in model.Members)
            {
                model.SelectedMember = member;
                Assert.False(model.HasAncestorFilter); Assert.Empty(model.VisibleAncestors);
                await model.LoadAncestorsAsync();
                Assert.Empty(model.Error); Assert.Equal(model.Lineage, model.VisibleAncestors);
                var lineage = model.Lineage;
                var plot = model.AncestorPlot;
                foreach (var group in lineage.GroupBy(row => new Point(row.CeCount, row.StageCount)))
                {
                    model.SelectPlotPointCommand.Execute(group.Key);
                    Assert.True(model.HasAncestorFilter); Assert.Equal(group, model.VisibleAncestors);
                    Assert.Same(lineage, model.Lineage); Assert.Same(plot, model.Plot);
                    Assert.Same(member, model.SelectedMember);
                    Assert.Contains($"{group.Count()} of {lineage.Count} ancestors", model.AncestorFilterSummary);
                    Assert.Contains(model.SelectedAncestor!, model.VisibleAncestors);
                    model.SelectedAncestor = group.Last(); await model.PendingPreview;
                    var selected = model.SelectedAncestor;
                    var network = model.Network;
                    var usage = model.Usage;
                    Assert.NotNull(network); Assert.NotNull(usage);
                    model.SelectPlotPointCommand.Execute(group.Key);
                    Assert.Same(selected, model.SelectedAncestor); Assert.Same(network, model.Network); Assert.Same(usage, model.Usage);
                    model.SelectPlotPointCommand.Execute(new Point(-1, -1));
                    Assert.Equal(group, model.VisibleAncestors); Assert.Same(selected, model.SelectedAncestor);
                    if (lineage.Except(group).FirstOrDefault() is { } hidden)
                    {
                        model.SelectedAncestor = hidden;
                        Assert.Same(selected, model.SelectedAncestor);
                        foundHiddenRows = true;
                    }
                    model.ShowAllAncestorsCommand.Execute(null);
                    Assert.False(model.HasAncestorFilter); Assert.Equal(lineage, model.VisibleAncestors);
                    Assert.Same(selected, model.SelectedAncestor); Assert.Same(network, model.Network); Assert.Same(usage, model.Usage);
                    Assert.False(model.ShowAllAncestorsCommand.CanExecute(null)); Assert.Same(plot, model.Plot);
                    foundSharedPosition |= group.Count() > 1;
                }
                model.SelectPlotPointCommand.Execute(plot.Counts.Keys.First());
                await model.LoadAncestorsAsync();
                Assert.False(model.HasAncestorFilter); Assert.Equal(model.Lineage, model.VisibleAncestors);
                model.SelectPlotPointCommand.Execute(model.Plot.Counts.Keys.First());
            }
        }
        Assert.True(foundSharedPosition); Assert.True(foundHiddenRows);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.False(model.HasAncestorFilter); Assert.Empty(model.VisibleAncestors);
        model.Dispose();
        Assert.False(model.ShowAllAncestorsCommand.CanExecute(null)); Assert.Empty(model.VisibleAncestors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_member_and_ancestor_models_are_recomputed_and_usage_keeps_original_comparator_indices(bool prefixed)
    {
        var fixture = Create(prefixed: prefixed);
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        Assert.Empty(model.Error);
        var inputs = ((sortableTests.Bools)fixture.Tests).Item.SortableBinaryArrays;
        void Verify(sorterModel source, int ceCount, int stageCount, int unsorted)
        {
            var ces = SorterModel.makeSorter(source, null).Ces;
            var prefixLength = SorterModel.getPrefix(source).Length;
            var swaps = new int[ces.Length];
            Array.Fill(swaps, -1, 0, prefixLength);
            var failed = 0;
            foreach (var input in inputs)
            {
                var values = input.Values;
                for (var i = prefixLength; i < ces.Length; i++)
                    if (values[ces[i].LowChannel] && !values[ces[i].HighChannel])
                    {
                        values[ces[i].LowChannel] = false; values[ces[i].HighChannel] = true; swaps[i]++;
                    }
                if (values.Zip(values.Skip(1), (a, b) => a && !b).Any(value => value)) failed++;
            }
            var used = ces.Where((_, i) => swaps[i] != 0).ToArray();
            Assert.Equal(used.Length, ceCount);
            Assert.Equal(StageBuilderSequence.toStageSequenceWithMoveInfo(8, used).Item1.StageLength, stageCount);
            Assert.Equal(failed, unsorted);
            Assert.NotNull(model.Network); Assert.NotNull(model.Usage);
            Assert.Equal(ces, model.Network.Comparators);
            Assert.Equal(swaps, model.Usage.CeUses);
            Assert.Equal(failed, model.Usage.Failed); Assert.Equal(inputs.Length, model.Usage.Tested);
            Assert.Contains(0, swaps); Assert.Contains(swaps, count => count > 0);
            Assert.Equal(prefixLength, swaps.Count(count => count == -1));
        }
        foreach (var pool in model.Pools)
        {
            model.SelectedPool = pool;
            foreach (var row in model.Members)
            {
                model.SelectedMember = row; await model.PendingPreview;
                Verify(row.Member.Model, row.CeCount, row.StageCount, row.UnsortedCount);
            }
        }
        model.SelectedTab = 1; await model.PendingAncestors;
        Assert.Empty(model.Error); Assert.NotEmpty(model.Lineage);
        foreach (var row in model.Lineage)
        {
            model.SelectedAncestor = row; await model.PendingPreview;
            Verify(row.Ancestor.Model, row.CeCount, row.StageCount, row.UnsortedCount);
        }
    }

    [Fact]
    public async Task Missing_corrupt_or_mismatched_saved_test_inputs_do_not_fall_back_to_other_inputs_or_saved_counts()
    {
        var fixture = Create();
        var bytes = File.ReadAllBytes(fixture.TestsPath);
        File.Copy(fixture.TestsPath, Path.Combine(Path.GetDirectoryName(fixture.TestsPath)!, "other-tests.msgpack"));
        File.Delete(fixture.TestsPath);
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        Assert.Contains("Cannot load snapshot test inputs", model.Error);
        Assert.False(model.HasSnapshot); Assert.Empty(model.Plot.Counts); Assert.Null(model.Usage);
        var corrupt = (byte[])bytes.Clone(); corrupt[^1] ^= 1; File.WriteAllBytes(fixture.TestsPath, corrupt);
        await model.LoadAsync();
        Assert.Contains("checksum", model.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.HasSnapshot); Assert.Null(model.Network);
        File.WriteAllBytes(fixture.TestsPath, bytes);
        var snapshot = fixture.Observed[4];
        var mismatch = new sorterPoolSet(snapshot.Generation, Guid.NewGuid(), snapshot.Pools, snapshot.Lattice);
        var exception = Assert.Throws<InvalidOperationException>(() => FileInspection.loadPoolTests(fixture.Paths[4], mismatch, Token));
        Assert.Contains("test ID", exception.Message);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.Empty(model.Error); Assert.NotNull(model.Usage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_ancestors_follow_every_saved_interval_and_recompute_the_original_models(bool uf4)
    {
        var fixture = Create(uf4);
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        Assert.True(model.LoadCommand.CanExecute(null));
        Assert.False(model.AllAncestorsCommand.CanExecute(null));
        await model.LoadAsync(); await model.PendingPreview;
        Assert.False(model.LoadCommand.CanExecute(null));
        var members = model.Members;
        model.LoadCommand.Execute(null);
        Assert.Same(members, model.Members);
        model.SelectedPool = model.Pools[1];
        model.SelectedMember = model.Members.Last();
        await model.LoadAncestorsAsync();
        var recentIds = model.Lineage.Select(row => row.Id).ToArray();
        Assert.Equal(3, recentIds.Length);
        model.AllAncestorsCommand.Execute(null);
        await model.PendingAncestors; await model.PendingPreview;
        Assert.Empty(model.Error);
        Assert.True(model.IncludeEarlierSnapshots);
        var history = fixture.Observed.SelectMany(snapshot => snapshot.Pools[1].Members)
            .GroupBy(member => member.Id).ToDictionary(group => group.Key, group => group.First());
        var expected = new List<sorterPoolMember>();
        var cursor = model.SelectedMember.Member;
        while (true)
        {
            expected.Add(cursor);
            if (cursor.ParentId is null) break;
            cursor = history[cursor.ParentId.Value];
        }
        expected.Reverse();
        Assert.Equal(5, expected.Count);
        Assert.Equal(expected.Select(member => member.Id), model.Lineage.Select(row => row.Id));
        Assert.Equal(model.Lineage.Count, model.Lineage.Select(row => row.Id).Distinct().Count());
        Assert.Equal(recentIds, model.Lineage.TakeLast(recentIds.Length).Select(row => row.Id));
        Assert.Equal("Initial ancestor", model.Lineage[0].Role);
        Assert.Null(model.Lineage[0].Ancestor.ParentId);
        Assert.All(model.Lineage.Skip(1), row => Assert.NotNull(row.BirthMutationIndex));
        foreach (var row in model.Lineage)
        {
            Assert.Equal(MessagePackSetup.serialize(SorterModelDto.fromDomain(history[row.Id].Model)),
                MessagePackSetup.serialize(SorterModelDto.fromDomain(row.Ancestor.Model)));
            model.SelectedAncestor = row; await model.PendingPreview;
            Assert.Contains(row.Id.ToString(), model.PreviewDetails);
            Assert.NotNull(model.Network); Assert.NotNull(model.Usage);
        }
        var first = model.Lineage[0];
        var position = new Point(first.CeCount, first.StageCount);
        model.SelectPlotPointCommand.Execute(position);
        Assert.Equal(model.Lineage.Where(row => row.CeCount == position.X && row.StageCount == position.Y), model.VisibleAncestors);
        model.ShowAllAncestorsCommand.Execute(null);
        model.SelectedAncestor = first;
        await model.LoadAllAncestorsAsync();
        Assert.Equal(first.Id, model.SelectedAncestor!.Id);
        Assert.False(model.LoadCommand.CanExecute(null));
        await model.LoadAncestorsAsync();
        Assert.False(model.IncludeEarlierSnapshots);
        Assert.Equal(recentIds, model.Lineage.Select(row => row.Id));
    }

    [Fact]
    public async Task All_ancestors_report_missing_or_corrupt_older_snapshots_and_allow_retry()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        model.SelectedPool = model.Pools[1]; model.SelectedMember = model.Members.Last();
        var original = File.ReadAllBytes(fixture.Paths[0]);
        File.Copy(fixture.Paths[0], Path.Combine(Path.GetDirectoryName(fixture.Paths[0])!, "unrelated.msgpack"));
        File.Delete(fixture.Paths[0]);
        await model.LoadAncestorsAsync();
        Assert.Empty(model.Error); Assert.Equal(3, model.Lineage.Count);
        await model.LoadAllAncestorsAsync();
        Assert.Contains("generation 0 is missing", model.Error);
        Assert.Empty(model.Lineage);
        Assert.True(model.AllAncestorsCommand.CanExecute(null));
        var corrupt = (byte[])original.Clone(); corrupt[^1] ^= 1; File.WriteAllBytes(fixture.Paths[0], corrupt);
        await model.LoadAllAncestorsAsync();
        Assert.Contains("checksum", model.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(model.Lineage);
        File.WriteAllBytes(fixture.Paths[0], original);
        await model.LoadAllAncestorsAsync();
        Assert.Empty(model.Error); Assert.Equal(5, model.Lineage.Count);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => FileInspection.loadAllPoolLineage(fixture.Paths[4], fixture.Observed[4], 1,
            model.SelectedMember.Id, cancellation.Token));
    }

    [Fact]
    public async Task Initial_legacy_missing_and_damaged_snapshots_have_clear_states()
    {
        var fixture = Create();
        using var initial = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[0]);
        await initial.LoadAsync(); await initial.PendingPreview;
        Assert.False(initial.CanViewAncestors); Assert.Contains("Initial snapshot", initial.AncestryStatus);
        var legacyFixture = Create(genealogy: false);
        using var legacy = new SnapshotMembersViewModel(legacyFixture.Folder, legacyFixture.Paths[4]);
        await legacy.LoadAsync(); await legacy.PendingPreview;
        Assert.NotEmpty(legacy.Members); Assert.False(legacy.CanViewAncestors); Assert.Contains("no recorded genealogy", legacy.AncestryStatus);
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync(); await model.PendingPreview;
        var previous = File.ReadAllBytes(fixture.Paths[2]);
        File.Delete(fixture.Paths[2]);
        await model.LoadAncestorsAsync();
        Assert.Contains("generation 2 is missing", model.Error); Assert.Empty(model.Lineage);
        previous[^1] ^= 1; File.WriteAllBytes(fixture.Paths[2], previous);
        await model.LoadAncestorsAsync();
        Assert.Contains("checksum", model.Error, StringComparison.OrdinalIgnoreCase); Assert.Empty(model.Lineage);
        var current = File.ReadAllBytes(fixture.Paths[4]); current[^1] ^= 1; File.WriteAllBytes(fixture.Paths[4], current);
        await model.LoadAsync();
        Assert.NotEmpty(model.Error); Assert.False(model.HasSnapshot); Assert.Empty(model.Members); Assert.Null(model.Network);
        Assert.True(model.LoadCommand.CanExecute(null));
        Assert.Empty(model.MemberPlot.Counts); Assert.Null(model.SelectedMemberPosition);
        Assert.Empty(model.VisibleMembers); Assert.False(model.HasMemberFilter);
    }

    [Fact]
    public async Task Changing_selection_or_leaving_discards_in_flight_ancestry_and_preview()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        var pending = model.LoadAllAncestorsAsync();
        model.SelectedMember = model.Members[1];
        await pending; await model.PendingPreview;
        Assert.Empty(model.Lineage); Assert.Contains(model.SelectedMember.Id.ToString(), model.PreviewDetails);
        Assert.Empty(model.Error);
        pending = model.LoadAllAncestorsAsync(); model.Dispose(); await pending; await model.PendingPreview;
        Assert.Empty(model.Lineage); Assert.Empty(model.Members); Assert.Null(model.Network);
        Assert.Empty(model.AncestorPlot.Counts); Assert.Null(model.Usage);
        Assert.Empty(model.MemberPlot.Counts); Assert.False(model.SelectMemberPointCommand.CanExecute(null));
        Assert.Empty(model.VisibleMembers); Assert.False(model.ShowAllMembersCommand.CanExecute(null));
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Messages.Add(message); }
    }

    [Theory]
    [InlineData(820)]
    [InlineData(480)]
    public void Tab_switches_and_filters_keep_the_same_plot_coordinates(int width)
    {
        var fixture = Create();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
                SnapshotMembersView? view = null;
                try
                {
                    await model.LoadAsync(); await model.LoadAncestorsAsync();
                    Assert.Empty(model.Error);
                    Assert.NotEqual(model.MemberPlot.Bounds, model.AncestorPlot.Bounds);
                    view = new SnapshotMembersView { DividerSettings = new(Path.Combine(temporary.FullName, "layout.json")), DataContext = model };
                    void Layout()
                    {
                        view.Measure(new Size(width, 900)); view.Arrange(new Rect(0, 0, width, 900)); view.UpdateLayout();
                    }
                    Layout();
                    var plot = (EvolutionPlot)view.FindName("MembersPlot");
                    var tabs = (TabControl)view.FindName("MemberTabs");
                    var plotPane = (Grid)view.FindName("MemberPlotPane");
                    var divider = (GridSplitter)view.FindName("MemberPlotDivider");
                    var network = (ScrollViewer)view.FindName("NetworkViewport");
                    var initialListWidth = tabs.ActualWidth;
                    var initialPlotWidth = plotPane.ActualWidth;
                    var networkSize = network.RenderSize;
                    var plotHeight = plot.ActualHeight;
                    void DragWidth(double distance)
                    {
                        divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                        divider.RaiseEvent(new DragDeltaEventArgs(distance, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                        divider.RaiseEvent(new DragCompletedEventArgs(distance, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                        Layout();
                        Assert.Equal(networkSize, network.RenderSize);
                        Assert.Equal(plotHeight, plot.ActualHeight, 1);
                    }
                    DragWidth(24);
                    Assert.Equal(initialListWidth + 24, tabs.ActualWidth, 1);
                    Assert.Equal(initialPlotWidth - 24, plotPane.ActualWidth, 1);
                    DragWidth(-24);
                    Assert.Equal(initialListWidth, tabs.ActualWidth, 1);
                    Assert.Equal(initialPlotWidth, plotPane.ActualWidth, 1);
                    DragWidth(-10000);
                    Assert.Equal(180, tabs.ActualWidth, 1);
                    DragWidth(10000);
                    Assert.Equal(180, plotPane.ActualWidth, 1);
                    DragWidth(initialListWidth + 24 - tabs.ActualWidth);
                    Assert.Equal(initialListWidth + 24, tabs.ActualWidth, 1);
                    var bounds = model.PlotBounds;
                    var size = plot.RenderSize;
                    var origin = plot.TranslatePoint(new Point(), view);
                    var pixels = (from x in Enumerable.Range(0, (int)size.Width / 7)
                                  from y in Enumerable.Range(0, (int)size.Height / 7)
                                  select new Point(x * 7, y * 7)).ToArray();
                    var coordinates = pixels.Select(plot.PointAt).ToArray();
                    Assert.Contains(coordinates, point => point.HasValue);
                    void CheckCoordinates()
                    {
                        Layout();
                        Assert.Equal(bounds, plot.AllBufferBounds);
                        Assert.Equal(size, plot.RenderSize); Assert.Equal(origin, plot.TranslatePoint(new Point(), view));
                        Assert.Equal(coordinates, pixels.Select(plot.PointAt));
                    }
                    model.SelectedTab = 0; await model.PendingPreview;
                    CheckCoordinates(); Assert.Same(model.MemberPlot, plot.Visits);
                    plot.SelectPointCommand!.Execute(model.SelectedMemberPosition);
                    CheckCoordinates(); Assert.True(model.HasMemberFilter);
                    model.SelectedTab = 1; await model.PendingPreview;
                    CheckCoordinates(); Assert.Same(model.AncestorPlot, plot.Visits);
                    plot.SelectPointCommand.Execute(model.SelectedPlotPosition);
                    CheckCoordinates(); Assert.True(model.HasAncestorFilter);
                    model.ShowAllAncestorsCommand.Execute(null);
                    CheckCoordinates();
                }
                catch (Exception e) { failure = e; }
                finally
                {
                    if (view is not null) view.DataContext = null;
                    model.Cancel();
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Viewer_preferences_survive_snapshot_changes_and_reopening_the_file_viewer()
    {
        var fixture = Create();
        var smallerFixture = Create(poolCount: 1);
        var settingsPath = Path.Combine(temporary.FullName, "snapshot-viewer.json");
        // Existing divider preferences from before zoom was saved remain readable.
        File.WriteAllText(settingsPath, """{"OverviewHeight":300,"MemberWidthFraction":0.55}""");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                using var model = new FileInspectorPageViewModel(() => { }, _ => null);
                FileInspectorPage? page = null;
                try
                {
                    async Task OpenSnapshot(int generation, Fixture? source = null)
                    {
                        source ??= fixture;
                        await model.OpenFileAsync(source.Folder, source.Paths[generation]);
                        await model.SnapshotMembers!.LoadAsync(); await model.SnapshotMembers.PendingAncestors;
                        await model.SnapshotMembers.PendingPreview;
                        Assert.Empty(model.SnapshotMembers.Error);
                    }
                    SnapshotMembersView OpenViewer()
                    {
                        page = new FileInspectorPage { DataContext = model };
                        var snapshot = (SnapshotMembersView)page.FindName("SnapshotMembersPanel");
                        snapshot.DividerSettings = new SnapshotViewerSettings(settingsPath);
                        return snapshot;
                    }
                    void Layout(int width = 1440, int height = 900)
                    {
                        page!.Measure(new Size(width, height)); page.Arrange(new Rect(0, 0, width, height)); page.UpdateLayout();
                    }
                    void Drag(SnapshotMembersView snapshot, string name, double x, double y)
                    {
                        var divider = (GridSplitter)snapshot.FindName(name);
                        divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                        divider.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
                        divider.RaiseEvent(new DragCompletedEventArgs(x, y, false) { RoutedEvent = Thumb.DragCompletedEvent });
                        Layout();
                    }
                    await OpenSnapshot(4);
                    var view = OpenViewer();
                    Layout();
                    var overview = (Grid)view.FindName("MemberOverview");
                    var tabs = (TabControl)view.FindName("MemberTabs");
                    var initialHeight = overview.ActualHeight;
                    var initialWidth = tabs.ActualWidth;
                    Assert.Equal(300, initialHeight, 1);
                    Assert.Equal(0.75, model.SnapshotMembers!.Zoom);
                    Assert.Equal(0, model.SnapshotMembers.DisplayMode);
                    Assert.Equal(0, model.SnapshotMembers.SelectedPool!.Index);
                    Assert.Equal(0, tabs.SelectedIndex);
                    var poolSelector = (ComboBox)view.FindName("PoolSelector");
                    poolSelector.SetCurrentValue(Selector.SelectedItemProperty, model.SnapshotMembers.Pools[1]);
                    poolSelector.GetBindingExpression(Selector.SelectedItemProperty)!.UpdateSource();
                    var membersGrid = (DataGrid)view.FindName("MembersGrid");
                    var chosenMember = model.SnapshotMembers.Members.Last();
                    membersGrid.SetCurrentValue(Selector.SelectedItemProperty, chosenMember);
                    membersGrid.GetBindingExpression(Selector.SelectedItemProperty)!.UpdateSource();
                    Assert.Same(chosenMember, model.SnapshotMembers.SelectedMember);
                    tabs.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                    tabs.GetBindingExpression(Selector.SelectedIndexProperty)!.UpdateSource();
                    await model.SnapshotMembers.PendingAncestors; await model.SnapshotMembers.PendingPreview;
                    Assert.Equal(3, model.SnapshotMembers.Lineage.Count);
                    Layout();
                    Assert.False(((Button)view.FindName("LoadMembersButton")).IsEnabled);
                    var allAncestorsButton = (Button)view.FindName("ViewAllAncestorsButton");
                    Assert.Same(model.SnapshotMembers.AllAncestorsCommand, allAncestorsButton.Command);
                    Assert.True(allAncestorsButton.IsEnabled);
                    allAncestorsButton.Command.Execute(null);
                    await model.SnapshotMembers.PendingAncestors; await model.SnapshotMembers.PendingPreview;
                    Layout();
                    Assert.Equal(5, model.SnapshotMembers.Lineage.Count);
                    var ancestorsGrid = (DataGrid)view.FindName("AncestorsGrid");
                    var chosenAncestor = model.SnapshotMembers.Lineage[1];
                    ancestorsGrid.SetCurrentValue(Selector.SelectedItemProperty, chosenAncestor);
                    ancestorsGrid.GetBindingExpression(Selector.SelectedItemProperty)!.UpdateSource();
                    await model.SnapshotMembers.PendingPreview;
                    Assert.Same(chosenAncestor, model.SnapshotMembers.SelectedAncestor);
                    var zoom = (Slider)view.FindName("NetworkZoom");
                    zoom.SetCurrentValue(RangeBase.ValueProperty, 1.2);
                    zoom.GetBindingExpression(RangeBase.ValueProperty)!.UpdateSource();
                    Assert.Equal(1.2, model.SnapshotMembers.Zoom);
                    var layouts = (StageLayoutSelector)view.FindName("StageLayouts");
                    ((RadioButton)layouts.FindName("Compact")).IsChecked = true;
                    Assert.Equal(3, model.SnapshotMembers.DisplayMode);
                    Drag(view, "SnapshotDivider", 0, 100);
                    Drag(view, "MemberPlotDivider", 45, 0);
                    var height = overview.ActualHeight;
                    var width = tabs.ActualWidth;
                    Assert.Equal(initialHeight + 100, height, 1);
                    Assert.Equal(initialWidth + 45, width, 1);
                    var saved = new SnapshotViewerSettings(settingsPath).Load();
                    Assert.Equal(height, saved.OverviewHeight, 1);
                    Assert.Equal(width / (overview.ActualWidth - 12), saved.MemberWidthFraction, 5);
                    Assert.Equal(1.2, saved.NetworkZoom);
                    Assert.Equal(1, saved.SelectedPoolIndex);
                    Assert.Equal(1, saved.SelectedTab);
                    Assert.Equal(chosenMember.Id, saved.SelectedMemberId);
                    Assert.Equal(chosenAncestor.Id, saved.SelectedAncestorId);
                    Assert.True(saved.IncludeEarlierSnapshots);
                    Assert.Equal(3, saved.DisplayMode);

                    void CheckSelection(int poolIndex = 1, bool hasAncestors = true)
                    {
                        Assert.Equal(poolIndex, model.SnapshotMembers!.SelectedPool!.Index);
                        Assert.Equal(model.SnapshotMembers.SelectedPool, ((ComboBox)view.FindName("PoolSelector")).SelectedItem);
                        Assert.Equal(hasAncestors ? 1 : 0, model.SnapshotMembers.SelectedTab);
                        Assert.True(model.SnapshotMembers.IncludeEarlierSnapshots);
                        Assert.Equal(3, model.SnapshotMembers.DisplayMode);
                        Assert.Equal(3, ((StageLayoutSelector)view.FindName("StageLayouts")).Mode);
                        Assert.Equal(3, ((NetworkDiagram)view.FindName("AncestorNetwork")).DisplayMode);
                        Assert.Equal(hasAncestors ? 1 : 0, ((TabControl)view.FindName("MemberTabs")).SelectedIndex);
                        if (hasAncestors) Assert.NotEmpty(model.SnapshotMembers.Lineage);
                        else Assert.Empty(model.SnapshotMembers.Lineage);
                        var expectedMember = model.SnapshotMembers.Members.FirstOrDefault(row => row.Id == chosenMember.Id)
                            ?? model.SnapshotMembers.Members.First();
                        var expectedAncestor = model.SnapshotMembers.Lineage.FirstOrDefault(row => row.Id == chosenAncestor.Id)
                            ?? model.SnapshotMembers.Lineage.FirstOrDefault();
                        Assert.Same(expectedMember, model.SnapshotMembers.SelectedMember);
                        Assert.Same(expectedMember, ((DataGrid)view.FindName("MembersGrid")).SelectedItem);
                        Assert.Same(expectedAncestor, model.SnapshotMembers.SelectedAncestor);
                        Assert.Same(expectedAncestor, ((DataGrid)view.FindName("AncestorsGrid")).SelectedItem);
                        if (expectedAncestor is not null)
                        {
                            Assert.Contains(expectedAncestor.Id.ToString(), model.SnapshotMembers.PreviewDetails);
                            Assert.Equal(new Point(expectedAncestor.CeCount, expectedAncestor.StageCount),
                                ((EvolutionPlot)view.FindName("MembersPlot")).SelectedPosition);
                            Assert.NotNull(model.SnapshotMembers.Network);
                        }
                        Assert.Same(model.SnapshotMembers.Plot, ((EvolutionPlot)view.FindName("MembersPlot")).Visits);
                        Assert.Equal(saved, new SnapshotViewerSettings(settingsPath).Load());
                    }

                    await OpenSnapshot(2);
                    Layout();
                    Assert.Same(model.SnapshotMembers, view.DataContext);
                    Assert.Equal(1.2, model.SnapshotMembers!.Zoom);
                    Assert.Equal(1.2, ((Slider)view.FindName("NetworkZoom")).Value);
                    Assert.Equal(1.2, ((NetworkDiagram)view.FindName("AncestorNetwork")).Zoom);
                    Assert.Equal(height, overview.ActualHeight, 1);
                    Assert.Equal(width, tabs.ActualWidth, 1);
                    CheckSelection();

                    await model.SnapshotMembers.LoadAsync(); await model.SnapshotMembers.PendingAncestors;
                    await model.SnapshotMembers.PendingPreview;
                    Layout(); CheckSelection();
                    await OpenSnapshot(4, smallerFixture);
                    Layout(); CheckSelection(poolIndex: 0);
                    await OpenSnapshot(0);
                    Layout(); CheckSelection(hasAncestors: false);
                    await OpenSnapshot(4);
                    Layout(); CheckSelection();

                    // Reconstructing the same lineage also restores the chosen ancestor.
                    await model.SnapshotMembers.LoadAllAncestorsAsync();
                    Layout(); CheckSelection();

                    page!.DataContext = null;
                    page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                    model.SnapshotMembers.Zoom = 0.75; // Reopening must restore the saved zoom, not this default.
                    model.SnapshotMembers.SelectedPool = model.SnapshotMembers.Pools[0];
                    view = OpenViewer();
                    Layout();
                    await model.SnapshotMembers.PendingAncestors; await model.SnapshotMembers.PendingPreview;
                    Layout(); CheckSelection();
                    overview = (Grid)view.FindName("MemberOverview");
                    tabs = (TabControl)view.FindName("MemberTabs");
                    Assert.Equal(height, overview.ActualHeight, 1);
                    Assert.Equal(width, tabs.ActualWidth, 1);

                    Assert.Equal(1.2, model.SnapshotMembers.Zoom);
                    Assert.Equal(1.2, ((Slider)view.FindName("NetworkZoom")).Value);
                    Assert.Equal(1.2, ((NetworkDiagram)view.FindName("AncestorNetwork")).Zoom);

                    Layout(width: 1800);
                    Assert.Equal(saved.MemberWidthFraction, tabs.ActualWidth / (overview.ActualWidth - 12), 5);
                    Layout(height: 600);
                    Assert.True(overview.ActualHeight < height,
                        $"Overview {overview.ActualHeight}, saved {height}, view {view.ActualHeight}, view slot {LayoutInformation.GetLayoutSlot(view).Height}, content {((Grid)view.FindName("SnapshotLayout")).ActualHeight}, maximum {((RowDefinition)view.FindName("OverviewRow")).MaxHeight}");
                    var networkRow = (RowDefinition)view.FindName("NetworkRow");
                    Assert.True(networkRow.ActualHeight >= networkRow.MinHeight);
                    Layout();
                    Assert.Equal(height, overview.ActualHeight, 1);
                    Assert.Equal(width, tabs.ActualWidth, 1);
                    Assert.Equal(saved, new SnapshotViewerSettings(settingsPath).Load());
                }
                catch (Exception e) { failure = e; }
                finally
                {
                    if (page is not null) page.DataContext = null;
                    model.SnapshotMembers?.Cancel();
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public async Task Network_viewport_uses_remaining_inspector_height_and_grows_when_the_window_grows()
    {
        var fixture = Create();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(fixture.Folder, fixture.Paths[4]);
        await model.SnapshotMembers!.LoadAsync(); await model.SnapshotMembers.PendingPreview;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var view = new FileInspectorPage { DataContext = model };
            try
            {
                const int width = 1440;
                var snapshot = (SnapshotMembersView)view.FindName("SnapshotMembersPanel");
                snapshot.DividerSettings = new(Path.Combine(temporary.FullName, "layout.json"));
                var network = (ScrollViewer)snapshot.FindName("NetworkViewport");
                var summary = (TextBox)snapshot.FindName("NetworkSummary");
                var details = (ScrollViewer)view.FindName("DetailsViewport");
                var branch = (Button)view.FindName("BranchSnapshotButton");
                void Layout(int height)
                {
                    view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
                    Assert.True(branch.ActualHeight > 0);
                    var snapshotTop = snapshot.TranslatePoint(new Point(), details).Y;
                    Assert.True(snapshotTop >= branch.TranslatePoint(new Point(0, branch.ActualHeight), details).Y);
                    Assert.Equal(details.ViewportHeight - snapshotTop, snapshot.ActualHeight, 1);
                    Assert.True(summary.ActualHeight > 0);
                    Assert.True(summary.TranslatePoint(new Point(), snapshot).Y >= network.TranslatePoint(new Point(0, network.ActualHeight), snapshot).Y);
                    Assert.InRange(summary.TranslatePoint(new Point(0, summary.ActualHeight), snapshot).Y, snapshot.ActualHeight - 1, snapshot.ActualHeight + 1);
                    Assert.InRange(summary.TranslatePoint(new Point(0, summary.ActualHeight), details).Y, details.ViewportHeight - 1, details.ViewportHeight + 1);
                }
                Layout(800);
                model.SnapshotMembers.Zoom = 1.5;
                Layout(800);
                var smallerHeight = network.ActualHeight;
                var smallerViewport = network.ViewportHeight;
                Assert.True(network.ScrollableHeight > 0); // The zoomed channels need scrolling in the shorter window.
                Layout(1100);
                Assert.Equal(smallerHeight + 300, network.ActualHeight, 1);
                Assert.True(network.ViewportHeight >= smallerViewport + 299); // Scrollbars may also disappear as channels fit.
                Assert.True(network.ViewportHeight > 210);
                Assert.Equal(0, network.ScrollableHeight, 1); // All channels now fit without changing zoom.
                Assert.Equal(1.5, model.SnapshotMembers.Zoom);
                var overview = (Grid)snapshot.FindName("MemberOverview");
                var divider = (GridSplitter)snapshot.FindName("SnapshotDivider");
                var initialOverviewHeight = overview.ActualHeight;
                var initialNetworkHeight = network.ActualHeight;
                // Reserve the header's measured size, including when styles or
                // accessibility settings make the branch action taller.
                var originalButtonMinHeight = branch.MinHeight;
                branch.MinHeight = branch.ActualHeight + 40;
                Layout(1100);
                Assert.Equal(initialNetworkHeight - 40, network.ActualHeight, 1);
                branch.MinHeight = originalButtonMinHeight;
                Layout(1100);
                Assert.Equal(initialNetworkHeight, network.ActualHeight, 1);
                void Drag(double distance)
                {
                    divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                    divider.RaiseEvent(new DragDeltaEventArgs(0, distance) { RoutedEvent = Thumb.DragDeltaEvent });
                    divider.RaiseEvent(new DragCompletedEventArgs(0, distance, false) { RoutedEvent = Thumb.DragCompletedEvent });
                    Layout(1100);
                }
                Drag(80);
                Assert.Equal(initialOverviewHeight + 80, overview.ActualHeight, 1);
                Assert.Equal(initialNetworkHeight - 80, network.ActualHeight, 1);
                Drag(-80);
                Assert.Equal(initialOverviewHeight, overview.ActualHeight, 1);
                Assert.Equal(initialNetworkHeight, network.ActualHeight, 1);
                Drag(-10000);
                Assert.Equal(180, overview.ActualHeight, 1);
                Assert.True(network.ActualHeight > initialNetworkHeight);
                Drag(initialOverviewHeight - overview.ActualHeight);
                if (Environment.GetEnvironmentVariable("SORTOPIA_ANCESTRY_SCREENSHOT") is { Length: > 0 } output)
                {
                    var bitmap = new RenderTargetBitmap(width, 1100, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.ChangeExtension(output, "inspector-expanded.png")); encoder.Save(file);
                }
                Layout(800);
                Assert.Equal(smallerHeight, network.ActualHeight, 1);
                Assert.Equal(smallerViewport, network.ViewportHeight, 1);
            }
            catch (Exception e) { failure = e; }
            finally { view.DataContext = null; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public async Task Member_and_ancestor_panels_render_and_bind_at_large_and_small_sizes()
    {
        var fixture = Create();
        new SnapshotViewerSettings(Path.Combine(temporary.FullName, "layout.json"))
            .Save(SnapshotViewerLayout.Default with { SelectedTab = 1 });
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync(); await model.LoadAncestorsAsync();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var errors = new BindingErrors();
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            SnapshotMembersView? view = null;
            try
            {
                view = new SnapshotMembersView { DividerSettings = new(Path.Combine(temporary.FullName, "layout.json")), DataContext = model };
                foreach (var width in new[] { 820, 480 })
                {
                    view.Measure(new Size(width, 900)); view.Arrange(new Rect(0, 0, width, 900)); view.UpdateLayout();
                    Assert.Same(model.AncestorsCommand, ((Button)view.FindName("ViewAncestorsButton")).Command);
                    var ancestors = (DataGrid)view.FindName("AncestorsGrid");
                    Assert.Equal(model.Lineage.Count, ancestors.Items.Count);
                    var tabs = (TabControl)view.FindName("MemberTabs");
                    var poolSelector = (ComboBox)view.FindName("PoolSelector");
                    var tabButton = (TabItem)tabs.Items[0];
                    var tabSurface = (FrameworkElement)tabButton.Template.FindName("Surface", tabButton);
                    static double CenterY(FrameworkElement element, UIElement relativeTo) => element.TranslatePoint(new Point(0, element.ActualHeight / 2), relativeTo).Y;
                    Assert.InRange(Math.Abs(CenterY(tabSurface, view) - CenterY(poolSelector, view)), 0, 1);
                    Assert.Equal(CenterY((TextBlock)view.FindName("SnapshotTitle"), view), CenterY((TextBlock)view.FindName("SnapshotStatus"), view), 1);
                    var plot = (EvolutionPlot)view.FindName("MembersPlot");
                    Assert.Equal((width - 12) / 2.0, tabs.ActualWidth, 1);
                    Assert.InRange(ancestors.ActualWidth, 150, width / 2.0); Assert.True(ancestors.ActualHeight > 150);
                    Assert.True(plot.TransformToAncestor(view).Transform(new Point()).X >= tabs.ActualWidth + 12);
                    Assert.InRange(plot.ActualWidth, 200, width / 2.0);
                    Assert.Same(model.AncestorPlot, plot.Visits); Assert.Equal(model.SelectedPlotPosition, plot.SelectedPosition);
                    Assert.Same(model.SelectPlotPointCommand, plot.SelectPointCommand);
                    Assert.Same(model.Network, ((NetworkDiagram)view.FindName("AncestorNetwork")).StaticNetwork);
                    Assert.Same(model.Usage, ((NetworkDiagram)view.FindName("AncestorNetwork")).Usage);
                    var layouts = (StageLayoutSelector)view.FindName("StageLayouts");
                    var diagram = (NetworkDiagram)view.FindName("AncestorNetwork");
                    var originalNetwork = model.Network;
                    var originalUsage = model.Usage;
                    var bounds = model.PlotBounds;
                    var buttons = ((WrapPanel)layouts.Content).Children.OfType<RadioButton>().ToArray();
                    Assert.Equal(4, buttons.Length);
                    Assert.True(layouts.HasTestResults);
                    foreach (var button in buttons)
                    {
                        Assert.True(button.IsEnabled);
                        button.IsChecked = true;
                        view.UpdateLayout();
                        Assert.Equal(Array.IndexOf(buttons, button), model.DisplayMode);
                        Assert.Equal(model.DisplayMode, diagram.DisplayMode);
                        Assert.Same(originalNetwork, diagram.StaticNetwork);
                        Assert.Same(originalUsage, diagram.Usage);
                        Assert.Equal(bounds, model.PlotBounds);
                        var buttonBounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                        Assert.InRange(buttonBounds.Left, 0, width);
                        Assert.InRange(buttonBounds.Right, 0, width);
                        Assert.True(buttonBounds.Height >= 24);
                    }
                    if (Environment.GetEnvironmentVariable("SORTOPIA_ANCESTRY_SCREENSHOT") is { Length: > 0 } output)
                    {
                        var bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(view);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.ChangeExtension(output, $"{width}.png")); encoder.Save(file);
                    }
                }
                var membersPlot = (EvolutionPlot)view.FindName("MembersPlot");
                var ancestorsGrid = (DataGrid)view.FindName("AncestorsGrid");
                var selectedAncestor = model.SelectedAncestor!;
                var network = model.Network;
                var usage = model.Usage;
                var ancestorPoint = new Point(selectedAncestor.CeCount, selectedAncestor.StageCount);
                membersPlot.SelectPointCommand!.Execute(ancestorPoint);
                view.Measure(new Size(480, 900)); view.Arrange(new Rect(0, 0, 480, 900)); view.UpdateLayout();
                Assert.Equal(model.Lineage.Where(row => new Point(row.CeCount, row.StageCount) == ancestorPoint), ancestorsGrid.Items.Cast<SnapshotAncestorRow>());
                Assert.Same(selectedAncestor, ancestorsGrid.SelectedItem);
                Assert.Same(network, model.Network); Assert.Same(usage, model.Usage);
                var showAllAncestors = (Button)view.FindName("ShowAllAncestorsButton");
                Assert.Equal(Visibility.Visible, ((DockPanel)showAllAncestors.Parent).Visibility);
                Assert.Same(model.ShowAllAncestorsCommand, showAllAncestors.Command);
                if (Environment.GetEnvironmentVariable("SORTOPIA_ANCESTRY_SCREENSHOT") is { Length: > 0 } ancestorOutput)
                {
                    var bitmap = new RenderTargetBitmap(480, 900, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.ChangeExtension(ancestorOutput, "ancestors-filtered.png")); encoder.Save(file);
                }
                showAllAncestors.Command.Execute(null); view.UpdateLayout();
                Assert.Equal(model.Lineage, ancestorsGrid.Items.Cast<SnapshotAncestorRow>());
                Assert.Same(selectedAncestor, ancestorsGrid.SelectedItem); Assert.Same(network, model.Network); Assert.Same(usage, model.Usage);
                Assert.Equal(Visibility.Collapsed, ((DockPanel)showAllAncestors.Parent).Visibility);
                var membersGrid = (DataGrid)view.FindName("MembersGrid");
                model.SelectedTab = 0;
                var group = model.Members.GroupBy(row => new Point(row.CeCount, row.StageCount)).OrderByDescending(rows => rows.Count()).First();
                membersPlot.SelectPointCommand!.Execute(group.Key);
                view.Measure(new Size(480, 900)); view.Arrange(new Rect(0, 0, 480, 900)); view.UpdateLayout();
                Assert.Equal(group, membersGrid.Items.Cast<SnapshotMemberRow>());
                Assert.Same(model.SelectedMember, membersGrid.SelectedItem);
                membersGrid.SelectedItem = group.Last();
                Assert.Same(group.Last(), model.SelectedMember);
                if (Environment.GetEnvironmentVariable("SORTOPIA_ANCESTRY_SCREENSHOT") is { Length: > 0 } filteredOutput)
                {
                    var bitmap = new RenderTargetBitmap(480, 900, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.ChangeExtension(filteredOutput, "filtered.png")); encoder.Save(file);
                }
                var showAll = (Button)view.FindName("ShowAllMembersButton");
                Assert.Same(model.ShowAllMembersCommand, showAll.Command);
                showAll.Command.Execute(null); view.UpdateLayout();
                Assert.Equal(model.Members, membersGrid.Items.Cast<SnapshotMemberRow>());
                Assert.Same(group.Last(), membersGrid.SelectedItem);
                Assert.Empty(errors.Messages);
                view.DataContext = null;
            }
            catch (Exception e) { failure = e; }
            finally
            {
                if (view is not null) view.DataContext = null;
                PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
    [Fact]
    public async Task All_pools_plot_filters_members_and_reconstructs_the_selected_members_own_pool()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync(); await model.PendingPreview;
        var selected = model.Pools[1];
        model.SelectedPool = selected;
        var member = model.Members.Last();
        model.SelectedPool = model.PoolChoices.Single(pool => pool.Index == -1);
        Assert.Equal("All pool members", model.PlotTitle);
        Assert.Equal(6, model.Members.Count);
        Assert.Equal(6, model.MemberPlot.Counts.Values.Sum());
        Assert.Equal(new[] { 0, 1 }, model.Members.Select(row => row.PoolIndex).Distinct());
        Assert.Contains(member, model.Members); // Switching scope reuses evaluated rows.
        model.SelectedMember = member;
        await model.PendingPreview;
        var preview = model.Network;
        var point = model.SelectedMemberPosition!.Value;
        model.SelectPlotPointCommand.Execute(point);
        Assert.Same(member, model.SelectedMember);
        Assert.Same(preview, model.Network);
        Assert.Equal(model.MemberPlot.Counts[point], model.VisibleMembers.Count);
        Assert.All(model.VisibleMembers, row => Assert.Equal(point, new Point(row.CeCount, row.StageCount)));
        Assert.True(model.HasAncestors);
        var pending = model.LoadAllAncestorsAsync();
        Assert.True(model.HasAncestors); // The tab must stay enabled while reconstruction runs.
        await pending;
        Assert.Empty(model.Error);
        Assert.Equal(5, model.Lineage.Count);
        Assert.Equal(member.Id, model.Lineage[^1].Id);
        model.RestoreViewerSelection(-1, 0, member.Id, memberPoolIndex: member.PoolIndex);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.Equal(-1, model.SelectedPool!.Index);
        Assert.Equal(member.Id, model.SelectedMember!.Id);
        Assert.Equal(1, model.SelectedMember.PoolIndex);
        Assert.Equal(6, model.MemberPlot.Counts.Values.Sum());
    }

    [Fact]
    public async Task All_pools_counts_copied_members_per_pool_and_restores_the_correct_copy()
    {
        var fixture = Create(genealogy: false, duplicateMembers: true);
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[0]);
        model.RestoreViewerSelection(-1, 0);
        await model.LoadAsync(); await model.PendingPreview;
        Assert.Equal(6, model.Members.Count);
        Assert.Equal(3, model.Members.Select(row => row.Id).Distinct().Count());
        Assert.Equal(6, model.MemberPlot.Counts.Values.Sum());
        var copy = model.Members.Last();
        model.SelectedMember = copy;
        model.SelectPlotPointCommand.Execute(model.SelectedMemberPosition);
        Assert.Same(copy, model.SelectedMember);
        Assert.Equal(2, model.VisibleMembers.Count(row => row.Id == copy.Id));
        var settings = new SnapshotViewerSettings(Path.Combine(temporary.FullName, "all-pools.json"));
        settings.Save(SnapshotViewerLayout.Default with { SelectedPoolIndex = -1, SelectedMemberId = copy.Id, SelectedMemberPoolIndex = copy.PoolIndex });
        var saved = settings.Load();
        Assert.Equal(-1, saved.SelectedPoolIndex);
        using var reopened = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[0]);
        reopened.RestoreViewerSelection(saved.SelectedPoolIndex, saved.SelectedTab, saved.SelectedMemberId,
            memberPoolIndex: saved.SelectedMemberPoolIndex);
        await reopened.LoadAsync(); await reopened.PendingPreview;
        Assert.Equal(copy.Id, reopened.SelectedMember!.Id);
        Assert.Equal(copy.PoolIndex, reopened.SelectedMember.PoolIndex);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unavailable_ancestry_stays_disabled_and_all_pools_remains_interactive(bool initial)
    {
        var fixture = Create(genealogy: initial);
        var settingsPath = Path.Combine(temporary.FullName, "disabled-ancestors.json");
        new SnapshotViewerSettings(settingsPath).Save(SnapshotViewerLayout.Default with { SelectedTab = 1 });
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[initial ? 0 : 4]);
                SnapshotMembersView? view = null;
                try
                {
                    view = new SnapshotMembersView { DividerSettings = new(settingsPath), DataContext = model };
                    void Layout() { view.Measure(new Size(1200, 900)); view.Arrange(new Rect(0, 0, 1200, 900)); view.UpdateLayout(); }
                    Layout();
                    await model.LoadAsync(); await model.PendingPreview; Layout();
                    var tabs = (TabControl)view.FindName("MemberTabs");
                    var ancestorsTab = (TabItem)view.FindName("AncestorsTab");
                    var selector = (ComboBox)view.FindName("PoolSelector");
                    var grid = (DataGrid)view.FindName("MembersGrid");
                    var plot = (EvolutionPlot)view.FindName("MembersPlot");
                    Assert.False(ancestorsTab.IsEnabled);
                    Assert.Equal(0, tabs.SelectedIndex); // Ignore a saved Ancestors selection.
                    foreach (var choice in model.PoolChoices.Concat(model.PoolChoices.Reverse()))
                    {
                        selector.SetCurrentValue(Selector.SelectedItemProperty, choice);
                        selector.GetBindingExpression(Selector.SelectedItemProperty)!.UpdateSource();
                        Layout(); await model.PendingPreview;
                        Assert.Same(choice, model.SelectedPool);
                        Assert.Same(model.MemberPlot, plot.Visits);
                        Assert.Equal(model.Members.Count, plot.Visits.Counts.Values.Sum());
                        model.SelectedTab = 1;
                        Assert.Equal(0, model.SelectedTab);
                        Assert.False(ancestorsTab.IsEnabled);
                        Assert.False(((Button)view.FindName("ViewAncestorsButton")).IsEnabled);
                        grid.SetCurrentValue(Selector.SelectedItemProperty, model.Members.Last());
                        grid.GetBindingExpression(Selector.SelectedItemProperty)!.UpdateSource();
                        await model.PendingPreview; Layout();
                        plot.SelectPointCommand!.Execute(model.SelectedMemberPosition);
                        model.ShowAllMembersCommand.Execute(null);
                        Layout();
                        Assert.Same(model.SelectedMember, grid.SelectedItem);
                        Assert.NotNull(model.Network);
                        // WPF automation must not format an entire model/pool on navigation.
                        var rowPeer = new DataGridItemAutomationPeer(model.SelectedMember!, new DataGridAutomationPeer(grid));
                        Assert.Equal($"Pool {model.SelectedMember!.PoolNumber} · member {model.SelectedMember.ShortId}", rowPeer.GetName());
                        Assert.Equal(choice.Label, choice.ToString());
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    Assert.Empty(model.Error);
                }
                catch (Exception error) { failure = error; }
                finally { if (view is not null) view.DataContext = null; model.Cancel(); dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Snapshot interactions did not finish.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public void Dispose() => temporary.Delete(true);
}
