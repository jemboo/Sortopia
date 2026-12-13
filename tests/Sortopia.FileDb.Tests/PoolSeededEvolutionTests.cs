using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    private (string Folder, string Path, sorterPoolSet Source) PoolBranch(bool msrs, string selection, int capacity = 2, bool wrongFamily = false, int snapshotCount = 2, bool exact = false, bool wrongExactTests = false, int? sourceGeneration = null)
    {
        var (world, producer) = SgdWorkspace(msrs: msrs, sgd: new(2, 2, FSharpOption<int>.Some(1)), sourceCount: 8,
            resultsSpans: [new() { keyName = "SorterPoolCount", values = ["2"] }, new() { keyName = "InitialSorterModelCount", values = ["4"] }]);
        Completed(Prepare(world, producer).Execution);
        var index = new WorkspaceDocumentIndex(world);
        var sourceFolder = Path.Combine(Root, index.FindProject(producer.Definition.id).RelativeFolder);
        var sourcePath = Assert.Single(Directory.GetFiles(Path.Combine(sourceFolder, "runParameters"), "*.msgpack"));
        Completed(RunParameterExecution.executeFile(sourcePath, null!, Token));
        var sourceItem = RunParameterFiles.loadFile(sourcePath);
        var source = RunOutputFiles.loadSnapshot(sourceFolder, sourceItem, sourceGeneration ?? (exact ? 2 : 4), Token);
        var testsProject = index.Projects.Single(project => project.Document.Definition.projectName == "SortableTests").Document;
        var prefix = producer.ResolvedRuns()[0].SetupParameterSpans.Value.Single(span => span.KeyName == "PrefixLibId").Values.Single();
        var poolType = sortopiaDataType.NewSorterPoolSet("");
        var testsType = sortopiaDataType.NewSortableTests("");
        var setupDefaults = sourceItem.Parameters.ParamMap.Values.Concat(new[] {
            Bind("SnapshotInterval", "2"), Bind("GenerationCurrent", "4"), Bind("PrefixLibId", prefix, parameterValueType.PrefixLibId) });
        var setup = new setupConfig("Setup", SetupFunctionNames.poolSource, "1", [
            new(poolType, producer.Definition.id, ["GenerationCurrent"], null), new(testsType, testsProject.Definition.id, ["PrefixLibId"], null)], ListModule.OfSeq(setupDefaults));
        if (exact)
        {
            // A later snapshot already exists; an exact branch must still use generation 2.
            var snapshot = SnapshotBranch.read(RunOutputFiles.snapshotPath(sourceFolder, sourceItem, 2), FSharpOption<Guid>.Some(sourceItem.RunId), Token);
            Assert.Equal(2, snapshot.Generation);
            Assert.Equal(runExecutionPhase.Setup, snapshot.Tests.Phase);
            Assert.Equal(producer.Definition.id, snapshot.Tests.ProjectId);
            var testsReference = wrongExactTests
                ? Assert.Single(DataEnvelope.dependencies(DataEnvelope.readHeader(new SortopiaFileDb(sourceFolder, sourceItem.ProjectId).GetPath(snapshot.Tests), Token).Envelope))
                : snapshot.Tests;
            setup = new("Setup", SetupFunctionNames.poolSource, "1", ListModule.OfSeq(new[] { snapshot.Snapshot, testsReference }
                .Select(reference => new setupDataTypeConfig(reference.DataType, reference.ProjectId, [], SnapshotBranch.source(reference).SourceData))), []);
        }
        if (sourceGeneration is { } generation)
            setup = new(setup.DatabaseName, setup.FunctionName, setup.FunctionVersion, ListModule.OfSeq(setup.Outputs.Select(entry =>
                new setupDataTypeConfig(entry.DataType, entry.SourceProjectId,
                    ListModule.OfSeq(entry.QueryParameterKeys.Select(key => key == "GenerationCurrent" ? "SourceGeneration" : key)), entry.SourceData))),
                ListModule.OfSeq(setup.ParameterDefaults.Where(binding => binding.KeyName != "GenerationCurrent")
                    .Append(ParameterBinding.create(ParamKeys.sourceGenerationKey, generation))));
        var targetMsrs = wrongFamily ? !msrs : msrs;
        var name = targetMsrs ? ResultsFunctionNames.fromPoolsMsrsSimpleSgd : ResultsFunctionNames.fromPoolsMsuf4SimpleSgd;
        var defaults = SgdParameters.Where(binding => binding.KeyName is not ("InitialSorterSelection" or "InitialSorterModelCount" or "SorterCountPerPool")
                && (!targetMsrs || binding.KeyName != "SeedModificationRate"))
            .Concat(new[] { Bind("SorterCountPerPool", capacity.ToString()), ParameterBinding.create(ParamKeys.initialPoolSelectionKey, InitialPoolSelection.fromString(selection)) });
        var consumer = Project("PoolBranch", new("Pool-seeded SGD", new("Results", name, ResultsFunctionCatalog.require(name).Version, [new(poolType, [])], ListModule.OfSeq(defaults)), FSharpOption<setupConfig>.Some(setup)));
        var run = RunDto.fromDomain(consumer.ResolvedRuns()[0]);
        run.sgd = FSharpOption<sgdRunConfig>.Some(new(2, snapshotCount, FSharpOption<int>.Some(1)));
        consumer = WorkspaceFixtures.WithRuns(consumer, [RunDto.toDomain(consumer.Snapshot(), run)]);
        var module = WorkspaceFixtures.InheritedModule(Guid.NewGuid(), "PoolBranches", ModuleDefaults.configuration(true),
            ModuleOverridesDto.toDomain(hierarchyKind.Branch, new moduleOverridesDto { resultsFunctionName = name, setupFunctionName = SetupFunctionNames.poolSource }), [], [consumer]);
        var saved = WorkspaceFileStore.LoadWorkspace(Root);
        var edited = saved.CreateEditDocument();
        edited = new(edited.Definition, [..edited.Modules, module]);
        var updated = WorkspaceFileStore.SaveDocument(edited, saved, Token).Workspace.CreateEditDocument();
        consumer = new WorkspaceDocumentIndex(updated).FindProject(consumer.Definition.id).Document;
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(updated).FindProject(consumer.Definition.id).RelativeFolder);
        var report = Prepare(updated, consumer).Execution;
        if (wrongExactTests)
        {
            Assert.Equal(runExecutionStatus.Failed, report.Status);
            Assert.Contains("saved SortableTests dependency", report.Error);
            Assert.Empty(DataFiles(folder, "setup"));
            return (folder, "", source);
        }
        Completed(report);
        return (folder, Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack")), source);
    }

    [Fact]
    public void Exact_pool_sources_reject_another_reference_even_when_it_contains_the_same_tests() =>
        PoolBranch(false, "Random(rng=LCG, seed=17)", exact: true, wrongExactTests: true);

    [Theory]
    [InlineData(false, "Random(rng=LCG, seed=17)")]
    [InlineData(true, "Random(rng=SplitMix64, seed=42)")]
    [InlineData(false, "Best(aggregation=Mean, measure=CeLen(fUnsorted=false, fRefl=false))")]
    [InlineData(true, "Best(aggregation=BestMember, measure=CeLen(fUnsorted=false, fRefl=false))")]
    [InlineData(false, "Random(rng=LCG, seed=17)", true)]
    [InlineData(true, "Random(rng=LCG, seed=17)", true)]
    public void Pool_seeded_functions_copy_an_exact_snapshot_and_start_at_zero(bool msrs, string selection, bool exact = false)
    {
        var branch = PoolBranch(msrs, selection, exact: exact);
        var folder = Isolate(branch.Folder);
        var path = Path.Combine(folder, "runParameters", Path.GetFileName(branch.Path));
        var item = RunParameterFiles.loadFile(path);
        Assert.Equal(InitialPoolSelection.fromString(selection), item.Parameters.TryFind(ParamKeys.initialPoolSelectionKey).Value);
        Assert.Null(item.Parameters.TryFindText("InitialSorterModelCount"));
        Assert.Null(item.Parameters.TryFindText("InitialSorterSelection"));
        Assert.Contains(item.SetupInputs, input => input.DataType.IsSorterPoolSet);
        Assert.DoesNotContain(item.SetupInputs, input => input.DataType.IsSorterModelSet);
        var originals = Directory.GetFiles(Path.Combine(folder, "data", "setup"), "*.msgpack", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        var initial = RunOutputFiles.loadSnapshot(folder, item, 0, Token);
        var selected = Assert.Single(InitialPoolSelection.select(InitialPoolSelection.fromString(selection), 1, branch.Source));
        var pool = Assert.Single(initial.Pools);
        Assert.Equal(0, initial.Generation);
        Assert.Equal(branch.Source.TestsId, initial.TestsId);
        Assert.Equal(selected.Id, pool.Id);
        Assert.Equal(selected.RawCeLength, pool.RawCeLength);
        Assert.Equal(selected.Members.Select(member => member.Id), pool.Members.Select(member => member.Id));
        foreach (var member in pool.Members)
        {
            var original = selected.Members.Single(value => value.Id == member.Id);
            Assert.Equal(original.Model, member.Model);
            Assert.Equal(original.Evaluation, member.Evaluation);
            Assert.Equal(original.MutationIndex, member.MutationIndex);
            Assert.Equal(0, member.Birthday);
            Assert.Null(member.ParentId);
            Assert.Equal(member.Id, member.History.RootId);
            Assert.Empty(member.History.Steps);
        }
        Assert.Equal(0, pool.Genealogy.Value.BaseGeneration);
        Assert.Equal(4, RunOutputFiles.loadSnapshot(folder, item, 4, Token).Generation);
        foreach (var original in originals) Assert.Equal(original.Value, File.ReadAllBytes(original.Key));
        var retry = RunParameterExecution.executeFile(path, null!, Token); Completed(retry);
        Assert.All(retry.Results.Single().StoredOutputs, output => Assert.True(output.Reused));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, 4)]
    [InlineData(true, true, 4)]
    [InlineData(false, false, 4)]
    public void Pool_seeded_cancellation_and_extension_match_uninterrupted_evolution(bool msrs, bool exact = false, int? sourceGeneration = null)
    {
        var branch = PoolBranch(msrs, "Best(aggregation=Mean, measure=CeLen(fUnsorted=false, fRefl=false))", exact: exact, sourceGeneration: sourceGeneration);
        var folder = Isolate(branch.Folder);
        var path = Path.Combine(folder, "runParameters", Path.GetFileName(branch.Path));
        var item = RunParameterFiles.loadFile(path);
        var baseline = Path.Combine(temporary.FullName, "Uninterrupted pools");
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(baseline, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        List<int> progress = [];
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var interrupted = ExecuteWithGenerations(path, progress, cancellation.Token, generation => { if (generation == 1) cancellation.Cancel(); });
        Assert.Equal(runExecutionStatus.Cancelled, interrupted.Status);
        Assert.Equal(new[] { 0, 1 }, progress);
        progress.Clear(); Completed(ExecuteWithGenerations(path, progress, Token));
        Assert.Equal(1, progress[0]);
        Assert.Equal(4, progress[^1]);
        var initialBytes = File.ReadAllBytes(RunOutputFiles.snapshotPath(folder, item, 0));
        SetTarget(folder, item.RunId, 2, 3);
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        Assert.Equal(initialBytes, File.ReadAllBytes(RunOutputFiles.snapshotPath(folder, item, 0)));
        var baselinePath = Path.Combine(baseline, "runParameters", Path.GetFileName(path));
        SetTarget(baseline, item.RunId, 2, 3);
        Completed(RunParameterExecution.executeFile(baselinePath, null!, Token));
        foreach (var key in RunOutputFiles.keys(RunParameterFiles.loadFile(path)))
            Assert.Equal(File.ReadAllBytes(new SortopiaFileDb(baseline, item.ProjectId).GetPath(key.Reference)),
                File.ReadAllBytes(new SortopiaFileDb(folder, item.ProjectId).GetPath(key.Reference)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pool_seeded_functions_reject_the_other_model_family_before_writing_results(bool msrs)
    {
        var branch = PoolBranch(msrs, "Random(rng=LCG, seed=17)", wrongFamily: true);
        var result = RunParameterExecution.executeFile(branch.Path, null!, Token);
        Assert.Equal(runExecutionStatus.Failed, result.Status);
        Assert.Contains(msrs ? "requires Simple MSUF4" : "requires Simple MSRS", result.Error);
        Assert.Contains(msrs ? "SorterPoolSet contains a Simple MSRS" : "SorterPoolSet contains a Simple MSUF4", result.Error);
        Assert.Empty(DataFiles(branch.Folder, "results"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pool_seeded_generation_zero_can_resume_underfilled_pools_and_parallel_mutation_sweeps(bool msrs)
    {
        var branch = PoolBranch(msrs, "Random(rng=LCG, seed=17)", capacity: 4, snapshotCount: 0);
        var item = RunParameterFiles.loadFile(branch.Path);
        var changed = item.Parameters.WithBinding(ParameterBinding.create(ParamKeys.modificationRateKey, 0.25));
        var second = new runParameters(Guid.NewGuid(), item.ProjectId, item.RunId, item.Results, changed, item.SetupInputs,
            item.SetNumber, item.SetupSetNumber, item.SetupSuffixStages, item.ResultsSuffixStages, item.Reporting, item.Sgd);
        var secondId = RunParameterFiles.saveWorkItem(branch.Folder, second, Token);
        var secondPath = Path.Combine(branch.Folder, "runParameters", secondId + ".msgpack");
        Completed(RunParameterExecution.executeFilesWithOptions([branch.Path, secondPath], new(2), null!, null!, Token));
        var firstInitial = RunOutputFiles.loadSnapshot(branch.Folder, item, 0, Token);
        var secondItem = RunParameterFiles.loadFile(secondPath);
        var secondInitial = RunOutputFiles.loadSnapshot(branch.Folder, secondItem, 0, Token);
        Assert.Equal(firstInitial.Pools[0].Id, secondInitial.Pools[0].Id);
        Assert.Equal(firstInitial.Pools[0].Members.Select(member => member.Model), secondInitial.Pools[0].Members.Select(member => member.Model));
        SetTarget(branch.Folder, item.RunId, 2, 2);
        Completed(RunParameterExecution.executeFilesWithOptions([branch.Path, secondPath], new(2), null!, null!, Token));
        Assert.Equal(4, RunOutputFiles.loadSnapshot(branch.Folder, RunParameterFiles.loadFile(branch.Path), 4, Token).Generation);
        Assert.Equal(4, RunOutputFiles.loadSnapshot(branch.Folder, RunParameterFiles.loadFile(secondPath), 4, Token).Generation);
    }
}
