using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class SnapshotMembersTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-snapshot-members-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private sealed record Fixture(string Folder, Dictionary<int, string> Paths, List<sorterPoolSet> Observed);

    private Fixture Create(bool uf4 = false, bool genealogy = true)
    {
        var folder = Path.Combine(temporary.FullName, Guid.NewGuid().ToString());
        var project = Guid.NewGuid();
        var generator = SimpleSorterModelGen.makeUniform(rngFactory.SmxFactory, 8, [], 6,
            uf4 ? simpleSorterModelType.Msuf4 : simpleSorterModelType.Msrs, true);
        var models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan(0, 6, generator).Select(sorterModel.NewSimple).ToArray();
        var source = sorterModelSet.create(Guid.NewGuid(), models, 24);
        var tests = sortableTests.NewBools(sortableBinaryTests.create(Guid.NewGuid(), 8,
            Enumerable.Range(0, 256).Select(mask => sortableBoolArray.create(Enumerable.Range(0, 8).Select(bit => (mask & (1 << bit)) != 0).ToArray(), 8)).ToArray()));
        var mutation = sorterModelMutator.NewSimple(uf4
            ? SimpleSorterModelMutator.getMsuf4ModelMutator(8, rngFactory.SmxFactory, true, 0.4, 0.4, 1, 1, 1, mutatorVariant.V1)
            : SimpleSorterModelMutator.getMsrsModelMutator(rngFactory.SmxFactory, true, 0.4, 1, 1, 1, mutatorVariant.V1));
        var settings = new standardSgdSettings(2, 3, 0, 3, 0, initialPoolSelection.Random, 4, 17, 2, 1, true, false,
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
        // Persisted dependency identity must be preserved without loading setup or run definitions.
        var dependency = DataKey.create(project, "Setup", true, "source", "1", sortopiaDataType.NewSorterModelSet(""), [], parameterSet.fromBindings([]), []).Reference;
        var store = new SortopiaFileDb(folder, project);
        var paths = new Dictionary<int, string>();
        foreach (var generation in new[] { 0, 2, 4 })
        {
            var query = parameters.WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, generation));
            var key = DataKey.create(project, "Results", false, uf4 ? ResultsFunctionNames.standardMsuf4SimpleSgd : ResultsFunctionNames.standardMsrsSimpleSgd,
                uf4 ? SgdFunctions.standardMsuf4Simple.Version : SgdFunctions.standardMsrsSimple.Version,
                sortopiaDataType.NewSorterPoolSet(""), ListModule.OfSeq(query.ParamMap.Keys), query, ListModule.Singleton(dependency));
            var snapshot = observed[generation];
            if (!genealogy) snapshot = new(snapshot.Generation, snapshot.TestsId, snapshot.Pools.Select(p => new sorterPool(p.Id, p.RawCeLength,
                p.Members.Select(m => new sorterPoolMember(m.Id, m.Model, m.MutationIndex, m.MutationMod, m.Birthday, m.ParentId, m.Evaluation, SorterPoolHistory.empty)).ToArray(), null!)).ToArray());
            var result = ((ISortopiaDb)store).GetOrCreate(key,
                FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSet(snapshot))), Token);
            Assert.True(result.IsOk, result.IsError ? result.ErrorValue : "");
            paths[generation] = store.GetPath(key.Reference);
        }
        return new(folder, paths, observed);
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
        await model.LoadAsync(); await model.PendingPreview;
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
            Assert.Equal(pool.Pool.Members.Length, model.MemberPlot.Counts.Values.Sum());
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
        Assert.Empty(model.MemberPlot.Counts); Assert.Null(model.SelectedMemberPosition);
        Assert.Empty(model.VisibleMembers); Assert.False(model.HasMemberFilter);
    }

    [Fact]
    public async Task Changing_selection_or_leaving_discards_in_flight_ancestry_and_preview()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync();
        var pending = model.LoadAncestorsAsync();
        model.SelectedMember = model.Members[1];
        await pending; await model.PendingPreview;
        Assert.Empty(model.Lineage); Assert.Contains(model.SelectedMember.Id.ToString(), model.PreviewDetails);
        Assert.Empty(model.Error);
        pending = model.LoadAncestorsAsync(); model.Dispose(); await pending; await model.PendingPreview;
        Assert.Empty(model.Lineage); Assert.Empty(model.Members); Assert.Null(model.Network);
        Assert.Empty(model.MemberPlot.Counts); Assert.False(model.SelectMemberPointCommand.CanExecute(null));
        Assert.Empty(model.VisibleMembers); Assert.False(model.ShowAllMembersCommand.CanExecute(null));
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Messages.Add(message); }
    }

    [Fact]
    public async Task Member_and_ancestor_panels_render_and_bind_at_large_and_small_sizes()
    {
        var fixture = Create();
        using var model = new SnapshotMembersViewModel(fixture.Folder, fixture.Paths[4]);
        await model.LoadAsync(); await model.LoadAncestorsAsync();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var errors = new BindingErrors();
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            try
            {
                var view = new SnapshotMembersView { DataContext = model };
                foreach (var width in new[] { 820, 480 })
                {
                    view.Measure(new Size(width, 900)); view.Arrange(new Rect(0, 0, width, 900)); view.UpdateLayout();
                    Assert.Same(model.AncestorsCommand, ((Button)view.FindName("ViewAncestorsButton")).Command);
                    var ancestors = (DataGrid)view.FindName("AncestorsGrid");
                    Assert.Equal(model.Lineage.Count, ancestors.Items.Count);
                    var tabs = (TabControl)view.FindName("MemberTabs");
                    var plot = (EvolutionPlot)view.FindName("MembersPlot");
                    Assert.Equal((width - 12) / 2.0, tabs.ActualWidth, 1);
                    Assert.InRange(ancestors.ActualWidth, 150, width / 2.0); Assert.True(ancestors.ActualHeight > 150);
                    Assert.True(plot.TransformToAncestor(view).Transform(new Point()).X >= tabs.ActualWidth + 12);
                    Assert.InRange(plot.ActualWidth, 200, width / 2.0);
                    Assert.Same(model.MemberPlot, plot.Visits); Assert.Equal(model.SelectedMemberPosition, plot.SelectedPosition);
                    Assert.Same(model.SelectMemberPointCommand, plot.SelectPointCommand);
                    Assert.Same(model.Network, ((NetworkDiagram)view.FindName("AncestorNetwork")).StaticNetwork);
                    if (Environment.GetEnvironmentVariable("SORTOPIA_ANCESTRY_SCREENSHOT") is { Length: > 0 } output)
                    {
                        var bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(view);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.ChangeExtension(output, $"{width}.png")); encoder.Save(file);
                    }
                }
                var membersGrid = (DataGrid)view.FindName("MembersGrid");
                var membersPlot = (EvolutionPlot)view.FindName("MembersPlot");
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
            finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
    public void Dispose() => temporary.Delete(true);
}
