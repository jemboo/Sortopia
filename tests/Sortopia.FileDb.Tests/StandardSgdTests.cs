using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation.Serialization;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Models.Sorting.Serialization;
using Sortopia.Runs;
using Sortopia.Sorting.Catalog;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    private static string SelectionText(string mode, int seed = 0, string? measure = null, bool distinct = true) =>
        InitialSorterSelection.toString(InitialSorterSelection.fromLegacy(mode, seed,
            measure is null ? SorterEvalMeasure.stageBiasedFilterUnsorted : SorterEvalMeasure.fromCompactString(measure), distinct));
    private static parameterBinding[] SgdParameters => [
        Bind("SorterPoolCount", "1"), Bind("SorterCountPerPool", "2"), Bind("InitialSorterModelCount", "2"),
        Bind("InitialSorterSelection", SelectionText("Random"), parameterValueType.InitialSorterSelection),
        Bind("ParentSorterFraction", "1", parameterValueType.Floating), Bind("SorterChildCount", "1"), Bind("MutationMod", "0"),
        Bind("AdjustCeLengthFrequency", "2"), Bind("SortedFractionForSizeCutoff", "0.99", parameterValueType.Floating),
        Bind("PrioritizeNewMutants", "true", parameterValueType.Boolean), Bind("DistinctSorterHashes", "Local", parameterValueType.DistinctSorterHashes),
        Bind("TrackGenealogy", "true", parameterValueType.Boolean),
        Bind("SorterEvalMeasure", SorterEvalMeasure.toCompactString(SorterEvalMeasure.stageBiasedFilterUnsorted), parameterValueType.Text),
        Bind("RngType", "LCG", parameterValueType.Text), Bind("MutatorVariantKey", "V2", parameterValueType.Text),
        Bind("SeedModificationRate", "0.020", parameterValueType.Floating), Bind("ModificationRate", "0.035", parameterValueType.Floating),
        Bind("OrthoRate", "4.001", parameterValueType.Floating), Bind("ParaRate", "1.15", parameterValueType.Floating),
        Bind("SelfSymRate", "1.75", parameterValueType.Floating) ];

    private static parameterBinding[] MsufKSeedWeights => [
        ParameterBinding.create(ParamKeys.seedOrthoRateKey, 0.5),
        ParameterBinding.create(ParamKeys.seedParaRateKey, 0.0),
        ParameterBinding.create(ParamKeys.seedSelfSymRateKey, 2.0)];

    private (WorkspaceDocument World, ProjectDocument Consumer) SgdWorkspace(bool wrongFamily = false, parameterSpanDto[]? resultsSpans = null, sgdReportingConfig? reporting = null, sgdRunConfig? sgd = null, bool msrs = false, int sourceCount = 4, int width = 8, bool carryPrefix = false, bool msufK = false, int? minPathCount = null, string? sourceVariant = null)
    {
        if (resultsSpans is not null)
            foreach (var span in resultsSpans.Where(span => span.keyName == "InitialSorterSelection"))
                span.values = span.values.Select(value => value is "Random" or "Best" ? SelectionText(value) : value).ToArray();
        var prefix = PrefixLibId.toString(PrefixLib.ids().First(id => id.ChannelCount == width && id.StageLength == 1));
        var prefixBinding = Bind("PrefixLibId", prefix, parameterValueType.PrefixLibId);
        var modelsType = sortopiaDataType.NewSorterModelSet("");
        var testsType = sortopiaDataType.NewSortableTests("");
        var sourceName = wrongFamily ? ResultsFunctionNames.prefixMssiSimpleSorterModels
            : minPathCount.HasValue ? ResultsFunctionNames.prefixMsufKSimpleSMaxPathsSorterModels
            : msufK ? ResultsFunctionNames.prefixMsufKSimpleSorterModels
            : msrs ? ResultsFunctionNames.prefixMsrsSimpleSorterModels : ResultsFunctionNames.prefixMsuf4SimpleSorterModels;
        parameterBinding[] generatorParameters = [prefixBinding, Bind("SorterCount", sourceCount.ToString()), Bind("SorterSuccessFraction", "50%", parameterValueType.SorterSuccessFraction),
            Bind("Repl", "0"), Bind("RngType", "LCG", parameterValueType.Text)];
        if (minPathCount is int minimum) generatorParameters = [..generatorParameters, ParameterBinding.create(ParamKeys.minPathCountKey, minimum)];
        if (msrs && !wrongFamily) generatorParameters = [..generatorParameters,
            Bind("StageWeights", "1,1,1", parameterValueType.OpsWeights)];
        if (msufK && !wrongFamily) generatorParameters = [..generatorParameters,
            ParameterBinding.create(ParamKeys.seedOrthoGenRateKey, 2.0), ParameterBinding.create(ParamKeys.seedParaGenRateKey, 0.5),
            ParameterBinding.create(ParamKeys.seedSelfSymGenRateKey, 1.0)];
        if (!msrs && !wrongFamily) generatorParameters = [..generatorParameters,
            Bind("OrthoGenRate", "1", parameterValueType.Floating), Bind("ParaGenRate", "1", parameterValueType.Floating), Bind("SelfSymGenRate", "1", parameterValueType.Floating)];
        if (sourceVariant is not null)
        {
            sourceName = "sorter-model-set.prefix." + sourceVariant;
            var recipe = ResultsFunctionCatalog.require(sourceName);
            var supplied = generatorParameters.Where(b => recipe.RequiredParameters.Any(k => k.Name == b.KeyName)).ToList();
            var missing = recipe.RequiredParameters.Where(key => supplied.All(b => b.KeyName != key.Name));
            supplied.AddRange(recipe.ParameterSupport.Defaults.Invoke(new(ListModule.OfSeq(supplied), [], ListModule.OfSeq(missing))));
            generatorParameters = supplied.Select(b => b.KeyName switch {
                "AInitial" => ParameterBinding.create(ParamKeys.aInitialKey, 1),
                "MinPathCount" => ParameterBinding.create(ParamKeys.minPathCountKey, width * 4),
                _ => b }).ToArray();
        }
        var models = Project("SorterModelSets", new projectConfiguration("Source models", new resultsConfig("Models", sourceName, ResultsFunctionCatalog.require(sourceName).Version,
                ListModule.Singleton(new resultsDataTypeConfig(modelsType, ListModule.Singleton("PrefixLibId"))), ListModule.OfArray(generatorParameters)), null));
        var tests = Project("SortableTests", new projectConfiguration("Source tests", new resultsConfig("Tests", ResultsFunctionNames.prefixSortableTests, "1",
                ListModule.Singleton(new resultsDataTypeConfig(testsType, ListModule.Singleton("PrefixLibId"))),
                ListModule.OfArray(new[] {prefixBinding, Bind("SortableDataFormat", "Bools", parameterValueType.Text)})), null));
        var setup = new setupConfig("Setup", SetupFunctionNames.evaluationSource, SetupFunctionCatalog.require(SetupFunctionNames.evaluationSource).Version,
            ListModule.OfArray(new[] {
                new setupDataTypeConfig(modelsType, models.Definition.id, ListModule.Singleton("PrefixLibId"), null),
                new setupDataTypeConfig(testsType, tests.Definition.id, ListModule.Singleton("PrefixLibId"), null) }), ListModule.Singleton(prefixBinding));
        var functionName = msufK ? ResultsFunctionNames.standardMsufKSimpleSgd
            : msrs ? ResultsFunctionNames.standardMsrsSimpleSgd : ResultsFunctionNames.standardMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(functionName);
        var queryKeys = (resultsSpans?.Select(span => span.keyName) ?? []).Distinct();
        if (carryPrefix) queryKeys = queryKeys.Append("PrefixLibId");
        var outputs = definition.SortopiaDataTypes.Select(type => new resultsDataTypeConfig(type, ListModule.OfSeq(queryKeys)));
        var parameters = SgdParameters.Where(value => !msrs || value.KeyName != "SeedModificationRate");
        if (msufK) parameters = parameters.Concat(MsufKSeedWeights);
        var consumer = Project("SorterSgd", new projectConfiguration("Standard SGD", new resultsConfig("Results", functionName, definition.Version, ListModule.OfSeq(outputs), ListModule.OfSeq(parameters)), FSharpOption<setupConfig>.Some(setup)), resultsSpans);
        var inputs = RunDto.fromDomain(consumer.ResolvedRuns()[0]);
        inputs.reporting = reporting is null ? null : FSharpOption<sgdReportingConfig>.Some(reporting);
        inputs.sgd = FSharpOption<sgdRunConfig>.Some(sgd ?? new(3, 1, null));
        consumer = WorkspaceFixtures.WithRuns(consumer, [RunDto.toDomain(consumer.Snapshot(), inputs)]);
        ModuleDocument Module(ProjectDocument p) => WorkspaceFixtures.InheritedModule(Guid.NewGuid(), p.Definition.projectName,
            ModuleDefaults.configuration(p.Configuration().HasSetup), ModuleOverridesDto.toDomain(p.Configuration().HasSetup ? hierarchyKind.Branch : hierarchyKind.Root,
                new moduleOverridesDto { resultsFunctionName = p.Configuration().ResultsFunctionName, setupFunctionName = p.Configuration().HasSetup ? SetupFunctionNames.evaluationSource : null }), [], [p]);
        var world = WorkspaceFixtures.Workspace(Guid.NewGuid(), "Workspace", "Workspace", [Module(models), Module(tests), Module(consumer)]);
        Directory.CreateDirectory(Root);
        WorkspaceFileStore.CreateDocument(Root, world, Token);
        world = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument();
        foreach (var source in new[] {models, tests})
            Completed(FileRunExecution.executeInScope(WorkspaceRunDocument.resolveByRunId(world, source.Runs[0].id), Root, null!, Token));
        return (world, new WorkspaceDocumentIndex(world).TryFindRun(consumer.Runs[0].id).Value.Parent.Document);
    }

    [Fact]
    public void Carried_setup_key_is_queryable_on_saved_snapshots_and_survives_resume()
    {
        var (world, consumer) = SgdWorkspace(carryPrefix: true);
        var run = Assert.Single(consumer.ResolvedRuns());
        Assert.Empty(run.ResultsParameterSpans);
        var expected = Assert.Single(Assert.Single(run.SetupParameterSpans.Value).Values);
        var prepared = Prepare(world, consumer);
        Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        var item = RunParameterFiles.loadWorkItem(folder, Assert.Single(prepared.WorkItemIds));
        var path = Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack"));
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        var contract = ResultsSourceContracts.resolve(item.Results.FunctionName, sortopiaDataType.NewSorterPoolSet(""), item.Results.QueryParameterKeys);
        Assert.Contains("PrefixLibId", contract.QueryKeys);
        foreach (var file in DataFiles(folder, "results"))
            Assert.Equal(expected, FileInspection.readDataQuery(file, Token).Parameters.Single(b => b.KeyName == "PrefixLibId").FormattedValue);
        var retry = RunParameterExecution.executeFile(path, null!, Token);
        Completed(retry);
        Assert.All(Assert.Single(retry.Results).StoredOutputs, output => Assert.True(output.Reused));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Standard_SGD_copies_two_sources_and_saves_checkpoints_with_models_and_evaluations(bool msrs)
    {
        var (world, consumer) = SgdWorkspace(msrs: msrs, resultsSpans: [new() { keyName = "ParentSorterFraction", values = ["0.5"] }]);
        var sourceFiles = Directory.GetFiles(Root, "*.msgpack", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var prepared = Prepare(world, consumer); Completed(prepared.Execution);
        Assert.Single(prepared.WorkItemIds);
        Assert.Equal(2, Assert.Single(prepared.Execution.Setup).StoredOutputs.Length);
        foreach (var file in sourceFiles) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var parameters = Path.Combine(folder, "runParameters");
        var report = RunParameterExecution.executeFolder(parameters, null!, null!, Token); Completed(report);
        var outputs = Assert.Single(report.Results).StoredOutputs;
        var item = Assert.Single(RunParameterFiles.listWorkItems(parameters, Token));
        Assert.Equal(0.5, item.Parameters.TryFind(ParamKeys.parentSorterFractionKey).Value);
        Assert.Equal(parameterValueType.Floating, item.Parameters.TryFind("ParentSorterFraction").Value.ValueType);
        var finalId = RunOutputFiles.samples(item).Snapshots.Last().Item2.Id;
        var poolsOutput = Assert.Single(outputs, output => output.Reference.Id == finalId);
        Assert.True(poolsOutput.Reference.DataType.IsSorterPoolSet);
        Assert.Equal(RunOutputFiles.keys(item).Length, DataFiles(folder, "results").Length);
        Assert.False(Directory.Exists(Path.Combine(folder, "data", "results", "SorterModelSet")));
        Assert.False(Directory.Exists(Path.Combine(folder, "data", "results", "SorterSetEval")));
        var store = new SortopiaFileDb(folder, consumer.Definition.id);
        var pools = Assert.IsType<sortopiaStorageData.SorterPoolSet>(((ISortopiaDb)store).Load(poolsOutput.Reference, Token).ResultValue.Value).Item;
        Assert.Equal(3, pools.Generation);
        Assert.Single(pools.Pools);
        Assert.InRange(pools.Pools[0].Members.Length, 1, 2);
        Assert.Equal(0, pools.Pools[0].Genealogy.Value.BaseGeneration);
        var initial = RunOutputFiles.loadSnapshot(folder, item, 0, Token);
        var mutation = sorterModelMutator.allActive(msrs
            ? SorterEncodingMutator.getMsrsModelMutator(rngFactory.LcgFactory, true, 0.035, 4.001, 1.15, 1.75, mutatorVariant.V2)
            : SorterEncodingMutator.getMsuf4ModelMutator(8, rngFactory.LcgFactory, true, 0.020, 0.035, 4.001, 1.15, 1.75, mutatorVariant.V2));
        Assert.All(pools.Pools[0].Members, member => {
            var simple = SorterModel.requireAllActive(member.Model);
            Assert.True(msrs ? simple.IsMsrs : simple.IsMsuf4);
            Assert.NotNull(member.Evaluation);
            var lineage = SorterPoolGenealogy.reconstructLineage(mutation, initial, pools, 0, member.Id);
            Assert.Equal(member.Id, lineage[^1].Id);
            Assert.Equal(MessagePackSetup.serialize(SorterModelDto.fromDomain(member.Model)),
                MessagePackSetup.serialize(SorterModelDto.fromDomain(lineage[^1].Model)));
        });
        var poolsBytes = File.ReadAllBytes(store.GetPath(poolsOutput.Reference));
        var retry = RunParameterExecution.executeFolder(parameters, null!, null!, Token); Completed(retry);
        var retried = Assert.Single(retry.Results).StoredOutputs;
        Assert.All(retried, output => Assert.True(output.Reused));
        Assert.Equal(poolsBytes, File.ReadAllBytes(store.GetPath(poolsOutput.Reference)));
        var status = Assert.Single(RunParameterExecution.inspectFolder(parameters, null!, Token)).Outputs;
        Assert.Equal(outputState.Complete, status.State); Assert.Equal(RunOutputFiles.keys(item).Length, status.ExpectedCount);
        File.Delete(store.GetPath(poolsOutput.Reference));
        Assert.Equal(outputState.Partial, Assert.Single(RunParameterExecution.inspectFolder(parameters, null!, Token)).Outputs.State);
        var regenerated = RunParameterExecution.executeFolder(parameters, null!, null!, Token); Completed(regenerated);
        Assert.False(Assert.Single(Assert.Single(regenerated.Results).StoredOutputs, output => output.Reference.Id == finalId).Reused);
        Assert.Equal(RunOutputFiles.keys(item).Length, DataFiles(folder, "results").Length);
        Assert.Equal(poolsBytes, File.ReadAllBytes(store.GetPath(poolsOutput.Reference)));
    }

    [Fact]
    public void Lifespan_sweep_partitions_checkpoints_and_retires_members_at_the_limit()
    {
        var (world, consumer) = SgdWorkspace(resultsSpans: [new() { keyName = "Lifespan", values = ["0", "1", "2"] }]);
        Completed(Prepare(world, consumer).Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var parameters = Path.Combine(folder, "runParameters");
        var items = RunParameterFiles.listWorkItems(parameters, Token);
        Assert.Equal(3, items.Length);
        Assert.Equal(3, items.Select(item => RunOutputFiles.temporarySnapshotPath(folder, item)).Distinct().Count());
        Completed(RunParameterExecution.executeFolder(parameters, null!, null!, Token));
        foreach (var item in items)
        {
            var limit = item.Parameters.TryFind(ParamKeys.lifespanKey).Value;
            foreach (var generation in new[] { 0, 3 })
            {
                var frame = RunOutputFiles.loadSnapshot(folder, item, generation, Token);
                var members = Assert.Single(frame.Pools).Members;
                Assert.NotEmpty(members);
                foreach (var member in members)
                {
                    Assert.Equal(limit, member.Lifespan);
                    if (limit > 0 && generation == 3)
                    {
                        Assert.NotNull(member.ParentId);
                        Assert.InRange(member.Birthday, generation - limit, generation - 1);
                    }
                }
            }
        }
    }

    [Fact]
    public void Tracking_sweep_keeps_outputs_separate_and_preserves_population_contents()
    {
        var (world, consumer) = SgdWorkspace(resultsSpans: [new() { keyName = "TrackGenealogy", values = ["true", "false"] }]);
        Completed(Prepare(world, consumer).Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var parameters = Path.Combine(folder, "runParameters");
        var items = RunParameterFiles.listWorkItems(parameters, Token);
        Assert.Equal(2, items.Length);
        var keys = items.SelectMany(RunOutputFiles.keys).Select(key => key.Id).ToArray();
        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.Equal(2, items.Select(item => RunOutputFiles.temporarySnapshotPath(folder, item)).Distinct().Count());
        Completed(RunParameterExecution.executeFolder(parameters, null!, null!, Token));
        var tracked = items.Single(item => bool.Parse(item.Parameters.TryFindText("TrackGenealogy").Value));
        var disabled = items.Single(item => !bool.Parse(item.Parameters.TryFindText("TrackGenealogy").Value));
        foreach (var generation in new[] { 0, 3 })
        {
            var on = SorterPoolSetDto.fromDomain(RunOutputFiles.loadSnapshot(folder, tracked, generation, Token));
            var off = SorterPoolSetDto.fromDomain(RunOutputFiles.loadSnapshot(folder, disabled, generation, Token));
            Assert.Equal(8, off.Version);
            foreach (var pool in off.Pools) Assert.Null(pool.Genealogy);
            foreach (var pool in on.Pools) Assert.NotNull(pool.Genealogy);
            var normalized = new sorterPoolSetDto(on.Version, on.Generation, on.TestsId,
                on.Pools.Select(pool => new sorterPoolDto(pool.Id, pool.RawCeLength, pool.Members, null)).ToArray(), on.Lattice);
            Assert.Equal(MessagePackSetup.serialize(normalized), MessagePackSetup.serialize(off));
        }
        // The same generation at a different interval has a different ancestry anchor.
        var alternate = new runParameters(tracked.Id, tracked.ProjectId, tracked.RunId, tracked.Results, tracked.Parameters,
            tracked.SetupInputs, tracked.SetNumber, tracked.SetupSetNumber, tracked.SetupSuffixStages, tracked.ResultsSuffixStages,
            tracked.Reporting, FSharpOption<sgdRunConfig>.Some(new(1, 3, null)));
        Assert.Empty(RunOutputFiles.keys(tracked).Select(key => key.Id).Intersect(RunOutputFiles.keys(alternate).Select(key => key.Id)));
        Assert.NotEqual(RunOutputFiles.temporarySnapshotPath(folder, tracked), RunOutputFiles.temporarySnapshotPath(folder, alternate));
    }

    [Fact]
    public void Initial_pool_seed_sweeps_keep_shared_samples_and_distinct_results_and_report_columns()
    {
        var (world, consumer) = SgdWorkspace(resultsSpans: [
            new() { keyName = "InitialSorterSelection", values = [SelectionText("Random", 0), SelectionText("Random", 1)] },
            new() { keyName = "MutationMod", values = ["0", "15"] }], reporting: new("Constant(100)", "Constant(1)"), sgd: new(100, 0, null));
        Completed(Prepare(world, consumer).Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var parameters = Path.Combine(folder, "runParameters");
        var items = RunParameterFiles.listWorkItems(parameters, Token);
        Assert.Equal(4, items.Length);
        Assert.All(items, item => Assert.Equal(SgdFunctions.standardMsuf4Simple.Version, item.Results.FunctionVersion));
        var executed = RunParameterExecution.executeFolder(parameters, null!, null!, Token); Completed(executed);
        var references = executed.Results.SelectMany(result => result.StoredOutputs).Select(output => output.Reference).ToArray();
        Assert.Equal(references.Length, references.Distinct().Count());
        var samples = items.Select(item => new {
            Seed = item.Parameters.TryFindText("InitialSorterSelection").Value,
            Ids = RunOutputFiles.loadSnapshot(folder, item, 0, Token).Pools[0].Members.Select(member => SorterModel.getId(member.Model)).ToArray()
        }).ToArray();
        foreach (var group in samples.GroupBy(sample => sample.Seed))
        {
            Assert.Equal(group.First().Ids, group.Last().Ids);
            Assert.Equal(2, group.First().Ids.Distinct().Count());
        }
        Assert.False(samples.First(sample => sample.Seed == SelectionText("Random", 0)).Ids.SequenceEqual(samples.First(sample => sample.Seed == SelectionText("Random", 1)).Ids));
        var report = SorterEvalReportExport.exportFolder(parameters, null!, Path.Combine(temporary.FullName, "Pool seed report"), Token);
        var rows = TypedReportTests.ReadCsv(report.EvolutionSummaryPath.Value);
        Assert.Equal(4, rows.Length);
        Assert.Equal(4, rows.Select(row => (row["Results.InitialSorterSelection"], row["Results.MutationMod"])).Distinct().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Best_initial_pools_are_shared_across_mutation_settings_and_reported(bool msrs)
    {
        var (world, consumer) = SgdWorkspace(resultsSpans: [
            new() { keyName = "InitialSorterSelection", values = ["Best"] },
            new() { keyName = "MutationMod", values = ["0", "3"] }], reporting: new("Constant(100)", "Constant(1)"), sgd: new(100, 0, null), msrs: msrs);
        Completed(Prepare(world, consumer).Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var parameters = Path.Combine(folder, "runParameters");
        var items = RunParameterFiles.listWorkItems(parameters, Token);
        Completed(RunParameterExecution.executeFolderWithOptions(parameters, null!, new(2), null!, Token));
        var pools = items.Select(item => RunOutputFiles.loadSnapshot(folder, item, 0, Token).Pools[0]).ToArray();
        var ids = pools[0].Members.Select(member => SorterModel.getId(member.Model)).ToArray();
        Assert.Equal(2, ids.Distinct().Count());
        Assert.All(pools, pool => {
            Assert.Equal(pools[0].Id, pool.Id);
            Assert.Equal(ids, pool.Members.Select(member => SorterModel.getId(member.Model)));
            Assert.All(pool.Members, member => Assert.True(SorterEval.getIsSorted(member.Evaluation)));
        });
        var report = SorterEvalReportExport.exportFolder(parameters, null!, Path.Combine(temporary.FullName, "Best pool report"), Token);
        Assert.All(TypedReportTests.ReadCsv(report.EvolutionSummaryPath.Value), row => Assert.Equal(SelectionText("Best"), row["Results.InitialSorterSelection"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Standard_SGD_rejects_other_algorithms_before_saving_any_results(bool msrs)
    {
        var (world, consumer) = SgdWorkspace(wrongFamily: true, msrs: msrs);
        Completed(Prepare(world, consumer).Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        var report = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token);
        Assert.Equal(runExecutionStatus.Failed, report.Status);
        Assert.Contains(msrs ? "Simple MSRS" : "Simple MSUF4", report.Error);
        Assert.Empty(DataFiles(folder, "results"));
    }

    [Theory]
    [InlineData("InitialSorterSelection", "Random(rng=SplitMix64, seed=-1)")]
    [InlineData("InitialSorterSelection", "Invalid")]
    [InlineData("InitialSorterSelection", "Best(distinct=false, measure=Invalid)")]
    [InlineData("SorterCountPerPool", "0")]
    [InlineData("InitialSorterModelCount", "0")]
    [InlineData("InitialSorterModelCount", "3")]
    [InlineData("ParentSorterFraction", "3")]
    [InlineData("ParentSorterFraction", "-0.01")]
    [InlineData("ParentSorterFraction", "NaN")]
    [InlineData("ParentSorterFraction", "Infinity")]
    [InlineData("AdjustCeLengthFrequency", "0")]
    [InlineData("SortedFractionForSizeCutoff", "0")]
    [InlineData("SeedModificationRate", "1.01")]
    [InlineData("MutatorVariantKey", "V3")]
    public void Standard_SGD_validates_parameter_values_before_planning_outputs(string key, string text)
    {
        if (ParameterValue.validationError(ParamKeys.valueType(key), text).Length > 0)
        {
            Assert.Throws<ArgumentException>(() => Bind(key, text, ParamKeys.valueType(key)));
            return;
        }
        var defaults = SgdParameters.Select(value => value.KeyName == key ? Bind(key, text, value.ValueType) : value);
        var error = SgdFunctions.standardMsuf4Simple.InputError.Invoke(ListModule.OfSeq(defaults)).Invoke(ListModule.Empty<parameterSpan>());
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
