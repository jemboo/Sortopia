using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Sorting;
using Sortopia.Sorting.Catalog;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-preparation-");
    private string Root => Path.Combine(temporary.FullName, "Workspace");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static parameterBinding Bind(string key, string value, parameterValueType type = parameterValueType.Integer) => ParameterBinding.fromText(key, type, value);
    private static parameterBinding[] Models => [Bind("ChannelCount", "4"), ParameterBinding.create(ParamKeys.sorterSuccessFractionKey, sorterSuccessFraction.pct50), Bind("SorterCount", "3"), Bind("Repl", "0"),
        Bind("RngType", "SplitMix64", parameterValueType.Text)];
    private static parameterBinding[] InitialSelection => [
        Bind("InitialSorterSelection", SelectionText("Random"), parameterValueType.InitialSorterSelection),
        Bind("InitialSorterModelCount", "3")];
    private static resultsConfig Results(string name, parameterBinding[] defaults) => new("Results", name, ResultsFunctionCatalog.require(name).Version, ResultsFunctionCatalog.outputs(name), ListModule.OfArray(defaults));

    private static ProjectDocument Project(string name, projectConfiguration configuration, parameterSpanDto[]? results = null, parameterSpanDto[]? setup = null)
    {

        parameterSpanDto[] Spans(IEnumerable<string> keys, IEnumerable<parameterBinding> defaults, parameterSpanDto[]? supplied)
        {
            var spans = (supplied ?? []).ToList();
            foreach (var key in keys.Distinct().Where(key => !spans.Any(span => span.keyName == key)))
                spans.Add(new() { keyName = key, values = [defaults.Single(binding => binding.KeyName == key).FormattedValue] });
            return spans.ToArray();
        }
        var settings = SettingsDto.fromDomain(configuration);
        results = Spans(FunctionConfiguration.resultsSpanKeys(configuration.Results), settings.resultsParameterDefaults.Select(ParameterBindingDto.toDomain), results);
        setup = Spans(settings.setupDataTypes.SelectMany(output => output.queryParameterKeys), settings.setupParameterDefaults.Select(ParameterBindingDto.toDomain), setup);
        settings.resultsParameterDefaults = settings.resultsParameterDefaults.Where(binding => !results.Any(span => span.keyName == binding.keyName)).ToArray();
        settings.setupParameterDefaults = settings.setupParameterDefaults.Where(binding => !setup.Any(span => span.keyName == binding.keyName)).ToArray();
        var config = SettingsDto.toDomain(configuration.HasSetup ? hierarchyKind.Branch : hierarchyKind.Root, settings);
        var parent = WorkspaceFixtures.Project(Guid.NewGuid(), name, config, []);
        var run = RunDto.toDomain(parent.Snapshot(), new runDto
        {
            schemaVersion = RunDtoSchema.version, id = Guid.NewGuid(), parentProjectId = parent.Definition.id, runName = "Trial", runKind = parent.Configuration().HasSetup ? "branch" : "root",
            resultsParameterSpans = Spans(FunctionConfiguration.resultsSpanKeys(parent.Configuration().Results), parent.Configuration().ResultsParameterDefaults, results),
            setupParameterSpans = parent.Configuration().HasSetup ? Spans(parent.Configuration().Setup.Value.Outputs.SelectMany(output => output.QueryParameterKeys), parent.Configuration().Setup.Value.ParameterDefaults, setup) : []
        });
        return WorkspaceFixtures.WithRuns(parent, [run]);
    }

    private (WorkspaceDocument World, ProjectDocument Project) Create(bool branch, bool invalidSecondSetup = false, bool multipleOutputs = false, string model = "mssi", string family = "Simple", int initialCount = 3, string selection = "Random")
    {
        var width = model == "msuf6" ? 12 : 4;
        var models = Models.Select(binding => binding.KeyName == "ChannelCount" ? ParameterBinding.create(ParamKeys.channelCountKey, width) : binding).ToArray();
        if (model == "msuf6") models = [.. models, Bind("Seed6Weights", "0,0,0,0,0,1,0", parameterValueType.Seed6Weights), Bind("UnfoldingWeights", "0,1,0", parameterValueType.UnfoldingWeights)];
        var suffix = family switch { "SimpleR" => "simple-r", "SimpleS" => "simple-s", "MaxPaths" => "simple-s-max-paths", _ => "simple" };
        var setupName = SetupFunctionNames.evaluationSource;
        var merge = Bind("MergeLibId", MergeLibId.toString(MergeLibId.availableForChannelCount(width).First(value => value.MergeDimension == 2)), parameterValueType.MergeLibId);
        var format = Bind("SortableDataFormat", "Bools", parameterValueType.Text);
        var initial = InitialSelection.Select(binding => binding.KeyName switch {
            "InitialSorterModelCount" => ParameterBinding.create(ParamKeys.initialSorterModelCountKey, initialCount),
            "InitialSorterSelection" => Bind("InitialSorterSelection", SelectionText(selection, measure: "CeLen(fUnsorted=false, fRefl=false)", distinct: false), parameterValueType.InitialSorterSelection),
            _ => binding }).ToArray();
        parameterBinding[] activators = family switch {
            "SimpleR" => [Bind("AMax", "2"), Bind("AInitial", "-1")],
            "SimpleS" => [Bind("ActivationProbability", "0.5", parameterValueType.Floating)],
            "MaxPaths" => [Bind("MinPathCount", "44")],
            _ => [] };
        var source = Project("Source", new projectConfiguration("Source", branch || multipleOutputs
            ? Results($"sorter-sgd-gen_inputs.standard.{model}.{suffix}", [.. models, .. activators, .. initial, format])
            : Results(ResultsFunctionNames.mergeSortableTests, [merge, format]), null),
            branch ? [new() { keyName = "Repl", values = ["0", "1"] }] : null);
        var target = source;
        if (branch)
        {
            var definition = SetupFunctionCatalog.functions[setupName];
            var outputs = ListModule.OfSeq(source.ResultsSnapshot().Results.DataTypes.Select(entry => new setupDataTypeConfig(entry.Key, source.Definition.id, entry.Value, null)));
            var setup = new setupConfig("Setup", setupName, definition.Version, outputs, ListModule.OfArray<parameterBinding>([.. models, .. activators, .. initial, format]));
            var results = Results(ResultsFunctionNames.sorterEval, [Bind("SorterEvalType", "V1", parameterValueType.Text), Bind("CollectSortableTests", "false", parameterValueType.Boolean)]);
            target = Project("Consumer", new projectConfiguration("Consumer", results, FSharpOption<setupConfig>.Some(setup)),
                [new() { keyName = "CollectSortableTests", values = ["false", "true"] }],
                invalidSecondSetup ? [new() { keyName = "SortableDataFormat", values = ["Bools", "Ints"] }]
                    : [new() { keyName = "Repl", values = ["0", "1"] }]);
        }
        ModuleDocument Module(ProjectDocument p) => WorkspaceFixtures.InheritedModule(Guid.NewGuid(), p.Definition.projectName,
            ModuleDefaults.configuration(p.Configuration().HasSetup), ModuleOverridesDto.toDomain(p.Configuration().HasSetup ? hierarchyKind.Branch : hierarchyKind.Root,
                new moduleOverridesDto { resultsFunctionName = p.Configuration().ResultsFunctionName, setupFunctionName = p.Configuration().HasSetup ? setupName : null }), [], [p]);
        var world = WorkspaceFixtures.Workspace(Guid.NewGuid(), "Workspace", "Workspace", branch ? [Module(source), Module(target)] : [Module(source)]);
        Directory.CreateDirectory(Root);
        WorkspaceFileStore.CreateDocument(Root, world, Token);
        world = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument();
        if (branch) Completed(FileRunExecution.executeInScope(WorkspaceRunDocument.resolveByRunId(world, source.Runs[0].id), Root, null!, Token));
        return (world, new WorkspaceDocumentIndex(world).TryFindRun(target.Runs[0].id).Value.Parent.Document);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Configurable_projections_reuse_outputs_with_disjoint_defaults_and_spans(bool carryRepl)
    {
        var testsType = sortopiaDataType.NewSortableTests("");
        var modelsType = sortopiaDataType.NewSorterModelSet("");
        var evalType = sortopiaDataType.NewSorterSetEval("");
        var setup = new setupConfig("Setup", SetupFunctionNames.evaluationStandardMssiSimple, SetupFunctionCatalog.require(SetupFunctionNames.evaluationStandardMssiSimple).Version,
            ListModule.OfArray(new[] {
                new setupDataTypeConfig(testsType, Guid.Empty, ListModule.Empty<string>(), null),
                new setupDataTypeConfig(modelsType, Guid.Empty, ListModule.OfArray(new[] { "Repl" }), null) }),
            ListModule.OfArray<parameterBinding>([.. Models, .. InitialSelection, Bind("SortableDataFormat", "Bools", parameterValueType.Text)]));
        var results = new resultsConfig("Results", ResultsFunctionNames.sorterEval, ResultsFunctionCatalog.require(ResultsFunctionNames.sorterEval).Version,
            [new(evalType, carryRepl ? ["CollectSortableTests", "Repl"] : ["CollectSortableTests"])],
            ListModule.OfArray(new[] { Bind("SorterEvalType", "V1", parameterValueType.Text), Bind("CollectSortableTests", "false", parameterValueType.Boolean) }));
        var target = Project("Subsets", new projectConfiguration("Subsets", results, FSharpOption<setupConfig>.Some(setup)),
            [new() { keyName = "CollectSortableTests", values = ["false", "true"] }], [new() { keyName = "Repl", values = ["0", "1"] }]);
        var module = WorkspaceFixtures.InheritedModule(Guid.NewGuid(), "Module", ModuleDefaults.configuration(true),
            ModuleOverridesDto.toDomain(hierarchyKind.Branch, new moduleOverridesDto { setupFunctionName = SetupFunctionNames.evaluationStandardMssiSimple, resultsFunctionName = ResultsFunctionNames.sorterEval }), [], [target]);
        var world = WorkspaceFixtures.Workspace(Guid.NewGuid(), "Workspace", "Workspace", [module]);
        Directory.CreateDirectory(Root); WorkspaceFileStore.CreateDocument(Root, world, Token);
        world = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument();
        var value = new WorkspaceDocumentIndex(world).TryFindRun(target.Runs[0].id).Value.Parent.Document.ResolvedRuns()[0];
        Assert.DoesNotContain(value.ResultsParameterDefaults, binding => binding.KeyName == "CollectSortableTests");
        Assert.DoesNotContain(value.SetupParameterDefaults.Value, binding => binding.KeyName == "Repl");
        var report = FileRunExecution.executeInScope(WorkspaceRunDocument.resolveByRunId(world, (value).Id), Root, null!, Token);
        Completed(report);
        var folder = Path.Combine(Root, "Module", "Subsets");
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "data", "setup", "SortableTests"), "*.msgpack"));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "data", "setup", "SorterModelSet"), "*.msgpack").Length);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(folder, "data", "results", "SorterSetEval"), "*.msgpack").Length);
        Assert.Equal("CollectSortableTests", Assert.Single(value.ResultsParameterSpans).KeyName);
        foreach (var file in DataFiles(folder, "results"))
        {
            var query = FileInspection.readDataQuery(file, Token);
            Assert.Equal(carryRepl, query.Parameters.Any(binding => binding.KeyName == "Repl"));
        }
        var generation = RunParameterExecution.generateInScope(WorkspaceRunDocument.resolveByRunId(world, (value).Id), Root, null!, Token);
        Completed(generation.Execution);
        Assert.Equal(4, generation.WorkItemIds.Length);
        if (carryRepl)
            foreach (var id in generation.WorkItemIds)
            {
                var work = RunParameterFiles.loadWorkItem(folder, id);
                var input = work.SetupInputs.Single(reference => reference.DataType.IsSorterModelSet);
                var query = FileInspection.readDataQuery(Path.Combine(folder, "data", "setup", "SorterModelSet", $"{input.Id}.msgpack"), Token);
                Assert.Equal(query.Parameters.Single(binding => binding.KeyName == "Repl").FormattedValue, work.Parameters.TryFindText("Repl").Value);
            }
        var copied = Isolate(folder);
        var rerun = RunParameterExecution.executeFolder(Path.Combine(copied, "runParameters"), null!, null!, Token);
        Completed(rerun);
        Assert.All(rerun.Results, call => Assert.All(call.StoredOutputs, output => Assert.True(output.Reused)));
    }

    private static void Completed(runExecutionReport report) => Assert.True(report.Status == runExecutionStatus.Completed, report.Error);
    private static string[] DataFiles(string folder, string phase) => Directory.Exists(Path.Combine(folder, "data", phase))
        ? Directory.GetFiles(Path.Combine(folder, "data", phase), "*.msgpack", SearchOption.AllDirectories) : [];
    private runParameterGenerationReport Prepare(WorkspaceDocument world, ProjectDocument project, IProgress<runExecutionProgress>? progress = null, CancellationToken? token = null) =>
        RunParameterExecution.generateInScope(WorkspaceRunDocument.resolveByRunId(world, (project.ResolvedRuns()[0]).Id), Root, progress!, token ?? Token);
    private string Isolate(string folder)
    {
        var copy = Directory.CreateDirectory(Path.Combine(temporary.FullName, "Cloud project")).FullName;
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        // These are this test's own temporary folders. No workspace or source
        // remains available when the copied project's results execute.
        Directory.Delete(Root, true);
        return copy;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copied_project_executes_without_workspace_or_sources_and_retries_reuse_data(bool branch)
    {
        var (world, project) = Create(branch);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var ready = prepared;
        Assert.Equal(branch ? 4 : 1, ready.WorkItemIds.Length);
        Assert.Empty(DataFiles(folder, "results"));
        if (branch)
        {
            Assert.Equal(3, DataFiles(folder, "setup").Length); // two model sets, one shared tests file
            Assert.Contains(prepared.Execution.Setup.SelectMany(call => call.StoredOutputs), output => output.Reused);
        }
        var before = ready.WorkItemIds.Select(id => RunParameterFiles.loadWorkItem(folder, id)).ToArray();
        var repeated = Prepare(world, project); Completed(repeated.Execution);
        Assert.Equal(ready.WorkItemIds, repeated.WorkItemIds);
        Assert.False(Directory.Exists(Path.Combine(folder, "preparations")));
        Assert.Equal(ready.WorkItemIds.Length, Directory.GetFiles(Path.Combine(folder, "runParameters")).Length);
        var isolated = Isolate(folder);
        var report = RunParameterExecution.executeFolder(Path.Combine(isolated, "runParameters"), null!, null!, Token); Completed(report);
        Assert.Empty(report.Setup);
        Assert.Equal(ready.WorkItemIds.Length, report.Results.Length);
        Assert.Equal(branch ? 4 : 1, DataFiles(isolated, "results").Length);
        for (var i = 0; i < before.Length; i++) Assert.Equal(before[i].Parameters, report.Results[i].Parameters);
        if (branch) Assert.IsType<parameterValue.BooleanValue>(before[0].Parameters.TryFind("CollectSortableTests").Value.Value);
        else Assert.IsType<parameterValue.MergeLibIdValue>(before[0].Parameters.TryFind("MergeLibId").Value.Value);
        var files = Directory.GetFiles(isolated, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var retry = RunParameterExecution.executeFolder(Path.Combine(isolated, "runParameters"), null!, null!, Token); Completed(retry);
        Assert.All(retry.Results.SelectMany(call => call.StoredOutputs), output => Assert.True(output.Reused));
        Assert.False(Directory.Exists(Path.Combine(isolated, "executions")));
        Assert.Equal(files.Keys.Order(), Directory.GetFiles(isolated, "*", SearchOption.AllDirectories).Order());
        foreach (var file in files) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        Assert.All(RunParameterExecution.inspectFolder(Path.Combine(isolated, "runParameters"), null!, Token), status => Assert.Equal(outputState.Complete, status.Outputs.State));
        Assert.All(ready.WorkItemIds, id => Assert.Equal(before.Single(item => item.Id == id), RunParameterFiles.loadWorkItem(isolated, id)));
    }

    [Fact]
    public void Failed_setup_keeps_data_but_never_publishes_a_preparation_or_results()
    {
        var (world, project) = Create(true, invalidSecondSetup: true);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var prepared = Prepare(world, project);
        Assert.Empty(prepared.WorkItemIds);
        Assert.Equal(runExecutionStatus.Failed, prepared.Execution.Status);
        Assert.Contains("Setup set 2", prepared.Execution.Error);
        Assert.Single(prepared.Execution.Setup);
        Assert.False(Directory.Exists(Path.Combine(folder, "preparations")));
        Assert.NotEmpty(DataFiles(folder, "setup"));
        Assert.Empty(DataFiles(folder, "results"));
    }

    [Theory]
    [InlineData(false, "Simple")]
    [InlineData(true, "Simple")]
    [InlineData(true, "SimpleR")]
    [InlineData(true, "SimpleS")]
    [InlineData(true, "MaxPaths")]
    public void Model_specific_evaluation_inputs_keep_weights_and_reuse_tests_in_portable_execution(bool branch, string family)
    {
        var (world, project) = Create(branch, multipleOutputs: !branch, model: "msuf6", family: family);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var copied = Isolate(folder);
        var report = RunParameterExecution.executeFolder(Path.Combine(copied, "runParameters"), null!, null!, Token); Completed(report);
        var phase = branch ? "setup" : "results";
        Assert.Single(Directory.GetFiles(Path.Combine(copied, "data", phase, "SortableTests"), "*.msgpack"));
        Assert.Equal(branch ? 2 : 1, Directory.GetFiles(Path.Combine(copied, "data", phase, "SorterModelSet"), "*.msgpack").Length);
        if (branch) Assert.Equal(4, Directory.GetFiles(Path.Combine(copied, "data", "results", "SorterSetEval"), "*.msgpack").Length);
        var calls = branch ? prepared.Execution.Setup : report.Results;
        ISortopiaDb database = new SortopiaFileDb(copied, project.Definition.id);
        foreach (var call in calls)
        {
            Assert.IsType<parameterValue.Seed6WeightsValue>(call.Parameters.TryFind("Seed6Weights").Value.Value);
            Assert.IsType<parameterValue.UnfoldingWeightsValue>(call.Parameters.TryFind("UnfoldingWeights").Value.Value);
            var output = call.StoredOutputs.Single(output => output.Reference.DataType.IsSorterModelSet);
            var stored = database.Load(output.Reference, Token); Assert.True(stored.IsOk);
            var models = Assert.IsType<sortopiaStorageData.SorterModelSet>(stored.ResultValue.Value).Item;
            foreach (var model in models.SorterModels)
            {
                Assert.Empty(Sortopia.Models.Sorting.SorterModel.getPrefix(model));
                var simple = family switch {
                    "SimpleR" => Assert.IsType<Sortopia.Models.Sorting.sorterModel.SimpleR>(model).Item.Model,
                    "SimpleS" or "MaxPaths" => Assert.IsType<Sortopia.Models.Sorting.sorterModel.SimpleS>(model).Item.Model,
                    _ => Assert.IsType<Sortopia.Models.Sorting.sorterModel.Simple>(model).Item };
                if (family == "MaxPaths")
                {
                    var selected = Assert.IsType<Sortopia.Models.Sorting.sorterModel.SimpleS>(model).Item;
                    Assert.Equal(44, selected.MinPathCount.Value);
                    Assert.Equal(Sortopia.Models.Sorting.Simple.simpleSorterModelS.createWithMinPathCount(simple, 44).Activators, selected.Activators);
                }
                if (model is Sortopia.Models.Sorting.sorterModel.SimpleR activated)
                {
                    Assert.Equal(2, activated.Item.AMax);
                    Assert.All(activated.Item.Activators, value => Assert.Equal(-1, value));
                }
                var uf6 = Assert.IsType<Sortopia.Models.Sorting.Simple.simpleSorterModel.Msuf6>(simple).Item;
                Assert.All(uf6.TwoOrbitUnfolder6s, stage => {
                    Assert.True(stage.Seed6TwoOrbitType.IsPara4);
                    Assert.All(stage.TwoOrbitUnfolderSteps.Single().TwoOrbitPairTypes, pair => Assert.True(pair.IsPara));
                });
            }
        }
        var retry = RunParameterExecution.executeFolder(Path.Combine(copied, "runParameters"), null!, null!, Token); Completed(retry);
        Assert.All(retry.Results.SelectMany(call => call.StoredOutputs), output => Assert.True(output.Reused));
    }

    [Fact]
    public void Explicit_file_selection_preflights_every_selected_file_and_ignores_unselected_files()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var paths = prepared.WorkItemIds.Select(id => Path.Combine(folder, "runParameters", id + ".msgpack")).ToArray();
        File.WriteAllBytes(paths[1], [1, 2, 3]);
        var events = new List<workItemExecutionProgress>();
        var invalid = RunParameterExecution.executeFilesWithStatus([paths[0], paths[1]], null!, new ItemProgress(events.Add), Token);
        Assert.Equal(runExecutionStatus.Failed, invalid.Status); Assert.Empty(invalid.Results); Assert.Empty(DataFiles(folder, "results"));
        Assert.Equal(prepared.WorkItemIds[1], Assert.Single(events).Id);
        Assert.Equal(workItemExecutionState.Failed, events[0].State); Assert.Equal(invalid.Error, events[0].Error);
        var selected = RunParameterExecution.executeFiles([paths[0]], null!, Token); Completed(selected);
        Assert.Single(selected.Results); Assert.Empty(selected.Setup);
        Assert.Equal(outputState.Complete, RunParameterExecution.inspectFile(paths[0], Token).Outputs.State);
        var retry = RunParameterExecution.executeFiles([paths[0]], null!, Token); Completed(retry);
        Assert.All(retry.Results.Single().StoredOutputs, output => Assert.True(output.Reused));
    }

    [Fact]
    public void Explicit_selection_rejects_empty_duplicate_and_cross_folder_requests()
    {
        var (world, project) = Create(false);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var path = Path.Combine(folder, "runParameters", prepared.WorkItemIds[0] + ".msgpack");
        Assert.Contains("at least one", RunParameterExecution.executeFiles([], null!, Token).Error);
        Assert.Contains("only once", RunParameterExecution.executeFiles([path, path], null!, Token).Error);
        Assert.Contains("same runParameters folder", RunParameterExecution.executeFiles([path, Path.Combine(temporary.FullName, "elsewhere", Path.GetFileName(path))], null!, Token).Error);
        Assert.Empty(DataFiles(folder, "results"));
    }

    private sealed class Progress(Action<runExecutionProgress> callback) : IProgress<runExecutionProgress>
    { public void Report(runExecutionProgress value) => callback(value); }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generation_progress_counts_only_published_parameter_files(bool branch)
    {
        var (world, project) = Create(branch);
        var updates = new List<runExecutionProgress>();
        var prepared = Prepare(world, project, new Progress(updates.Add));
        Completed(prepared.Execution);

        var fileCount = prepared.WorkItemIds.Length;
        Assert.Equal(branch ? 4 : 1, fileCount);
        Assert.All(updates, update => Assert.Equal(fileCount, update.Total));
        var setupCount = prepared.Execution.Setup.Length;
        Assert.All(updates.Take(setupCount), update => Assert.Equal(0, update.Completed));
        Assert.Equal(Enumerable.Range(0, fileCount + 1).Select(i => (long)i),
            updates.Skip(setupCount).Select(update => update.Completed));
    }

    private sealed class ItemProgress(Action<workItemExecutionProgress> callback) : IProgress<workItemExecutionProgress>
    { public void Report(workItemExecutionProgress value) => callback(value); }

    [Fact]
    public void Item_events_identify_each_running_and_complete_file_including_reused_outputs()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var paths = prepared.WorkItemIds.Select(id => Path.Combine(folder, "runParameters", id + ".msgpack")).ToArray();
        foreach (var retry in new[] { false, true })
        {
            var events = new List<workItemExecutionProgress>();
            var report = RunParameterExecution.executeFilesWithStatus(paths, null!, new ItemProgress(events.Add), Token); Completed(report);
            Assert.Equal(prepared.WorkItemIds.SelectMany(id => new[] { (id, workItemExecutionState.Running), (id, workItemExecutionState.Complete) }),
                events.Select(update => (update.Id, update.State)));
            Assert.All(events, update => Assert.Empty(update.Error));
            if (retry) Assert.All(report.Results.SelectMany(result => result.StoredOutputs), output => Assert.True(output.Reused));
        }
    }

    [Fact]
    public void Missing_setup_input_reports_its_work_item_as_failed_before_any_execution()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var paths = prepared.WorkItemIds.Select(id => Path.Combine(folder, "runParameters", id + ".msgpack")).ToArray();
        var first = RunParameterFiles.loadFile(paths[0]);
        File.Delete(new SortopiaFileDb(folder, project.Definition.id).GetPath(first.SetupInputs[0]));
        var events = new List<workItemExecutionProgress>();
        var report = RunParameterExecution.executeFilesWithStatus(paths, null!, new ItemProgress(events.Add), Token);
        Assert.Equal(runExecutionStatus.Failed, report.Status); Assert.Empty(report.Results); Assert.Empty(DataFiles(folder, "results"));
        var failed = Assert.Single(events); Assert.Equal(first.Id, failed.Id); Assert.Equal(workItemExecutionState.Failed, failed.State);
        Assert.Equal(report.Error, failed.Error); Assert.Contains(first.SetupInputs[0].Id.ToString(), failed.Error);
    }

    [Fact]
    public void Cancellation_after_running_reports_cancelled_without_failing_the_file()
    {
        var (world, project) = Create(false);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var path = Path.Combine(folder, "runParameters", prepared.WorkItemIds[0] + ".msgpack");
        using var cancellation = new CancellationTokenSource();
        var events = new List<workItemExecutionProgress>();
        var report = RunParameterExecution.executeFilesWithStatus([path], null!, new ItemProgress(update => {
            events.Add(update); if (update.State == workItemExecutionState.Running) cancellation.Cancel();
        }), cancellation.Token);
        Assert.Equal(runExecutionStatus.Cancelled, report.Status); Assert.Empty(report.Results);
        Assert.Equal(new[] { workItemExecutionState.Running, workItemExecutionState.Cancelled }, events.Select(update => update.State));
        Assert.All(events, update => { Assert.Equal(prepared.WorkItemIds[0], update.Id); Assert.Empty(update.Error); });
        Assert.Empty(DataFiles(folder, "results"));
    }

    [Fact]
    public void Cancelled_generation_leaves_published_work_items_executable_and_can_be_retried()
    {
        var (world, project) = Create(true);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        using var cancellation = new CancellationTokenSource();
        var progress = new Progress(update => { if (update.Message == "Saving results work item 2") cancellation.Cancel(); });
        var prepared = Prepare(world, project, progress, cancellation.Token);
        Assert.Equal(runExecutionStatus.Cancelled, prepared.Execution.Status);
        Assert.Single(prepared.WorkItemIds);
        Assert.False(Directory.Exists(Path.Combine(folder, "preparations")));
        var orphan = Guid.Parse(Path.GetFileNameWithoutExtension(Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters")))));
        Completed(RunParameterExecution.executeFile(Path.Combine(folder, "runParameters", orphan + ".msgpack"), null!, Token));
        var retried = Prepare(world, project); Completed(retried.Execution);
        Assert.All(retried.Execution.Setup.SelectMany(call => call.StoredOutputs), output => Assert.True(output.Reused));
    }

    [Theory]
    [InlineData("input")]
    [InlineData("parameters")]
    [InlineData("project")]
    public void Incomplete_or_corrupt_copies_fail_before_results_are_written(string damaged)
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var ready = prepared;
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder));
        var path = damaged switch
        {
            "input" => DataFiles(folder, "setup").Last(),
            "parameters" => Path.Combine(folder, "runParameters", ready.WorkItemIds.Last() + ".msgpack"),
            _ => Path.Combine(folder, project.Definition.id + ".msgpack")
        };
        if (damaged == "project") File.Delete(path); else File.WriteAllBytes(path, [1, 2, 3]);
        var report = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token);
        Assert.Equal(runExecutionStatus.Failed, report.Status);
        Assert.NotEmpty(report.Error);
        Assert.Empty(DataFiles(folder, "results"));
    }

    [Fact]
    public void CLI_executes_one_saved_parameter_file_then_the_full_preparation()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var ready = prepared;
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder));
        Assert.Equal(0, Sortopia.Cli.Program.main(["execute-results", "--parameters", Path.Combine(folder, "runParameters", ready.WorkItemIds[0] + ".msgpack")]));
        Assert.Single(DataFiles(folder, "results"));
        Assert.Equal(0, Sortopia.Cli.Program.main(["execute-results", "--parameters-folder", Path.Combine(folder, "runParameters")]));
        Assert.Equal(4, DataFiles(folder, "results").Length);
        Assert.Equal(2, Sortopia.Cli.Program.main(["execute-results", "--project", folder]));
        Assert.Equal(1, Sortopia.Cli.Program.main(["execute-results", "--parameters", Path.Combine(folder, "runParameters", Guid.NewGuid() + ".msgpack")]));
    }

    [Fact]
    public void Cancellation_between_results_preserves_outputs_and_retry_reuses_finished_work()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var ready = prepared;
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder));
        using var cancellation = new CancellationTokenSource();
        var progress = new Progress(update => { if (update.Completed == 1) cancellation.Cancel(); });
        var stopped = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, progress, cancellation.Token);
        Assert.Equal(runExecutionStatus.Cancelled, stopped.Status);
        Assert.Single(stopped.Results);
        Assert.Single(DataFiles(folder, "results"));
        Assert.False(Directory.Exists(Path.Combine(folder, "executions")));
        var resumed = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token); Completed(resumed);
        Assert.True(Assert.Single(resumed.Results[0].StoredOutputs).Reused);
        Assert.Equal(4, resumed.Results.Length);
    }

    [Fact]
    public void Standalone_host_rejects_incompatible_function_versions_without_writing_results()
    {
        var (world, project) = Create(false);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var item = RunParameterFiles.loadWorkItem(folder, prepared.WorkItemIds[0]);
        var old = new resultsConfig(item.Results.DatabaseName, item.Results.FunctionName, "old", item.Results.Outputs, item.Results.ParameterDefaults);
        var error = Assert.Throws<InvalidOperationException>(() => FileResultsHost.create(folder, item.ProjectId, old, item.Parameters, ListModule.Empty<storedOutput>(), Token));
        Assert.Contains("requires version old", error.Message);
        Assert.Empty(DataFiles(folder, "results"));
    }

    [Fact]
    public void Output_checks_are_read_only_and_partial_work_reuses_valid_outputs()
    {
        var (world, project) = Create(false, multipleOutputs: true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var ready = prepared;
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        var pending = Assert.Single(RunParameterExecution.inspectFolder(Path.Combine(folder, "runParameters"), null!, Token)).Outputs;
        Assert.Equal(outputState.Pending, pending.State);
        Assert.Equal(2, pending.ExpectedCount);
        Assert.Equal(files.Order(), Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order());
        Completed(RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token));
        var data = DataFiles(folder, "results");
        var retained = File.ReadAllBytes(data[0]);
        File.Delete(data[1]); // Simulate a stopped copy containing just one output.
        var partial = Assert.Single(RunParameterExecution.inspectFolder(Path.Combine(folder, "runParameters"), null!, Token)).Outputs;
        Assert.Equal(outputState.Partial, partial.State);
        Assert.Single(partial.Available);
        var retry = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token); Completed(retry);
        Assert.Single(retry.Results[0].StoredOutputs, output => output.Reused);
        Assert.Single(retry.Results[0].StoredOutputs, output => !output.Reused);
        Assert.Equal(retained, File.ReadAllBytes(data[0]));
        Assert.Equal(outputState.Complete, Assert.Single(RunParameterExecution.inspectFolder(Path.Combine(folder, "runParameters"), null!, Token)).Outputs.State);
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("schema")]
    [InlineData("identity")]
    [InlineData("negative-length")]
    [InlineData("over-32GiB")]
    public void Damaged_outputs_are_invalid_and_never_overwritten(string damage)
    {
        var (world, project) = Create(false, multipleOutputs: true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var ready = prepared;
        Completed(RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token));
        var file = DataFiles(folder, "results")[0];
        var dto = Sortopia.Core.Serialization.MessagePackSetup.deserialize<dataEnvelopeDto>(File.ReadAllBytes(file));
        if (damage == "checksum") dto.Checksum[0] ^= 1;
        var rawLength = damage switch { "negative-length" => -1L, "over-32GiB" => 32L * 1024 * 1024 * 1024 + 1, _ => dto.RawLength };
        var damaged = new dataEnvelopeDto(damage == "schema" ? 999 : dto.Version,
            damage == "identity" ? Guid.NewGuid() : dto.ProjectId, dto.Id, dto.QueryId, dto.IsSetup, dto.Kind, dto.Label,
            dto.QueryBytes, dto.IdentityBytes, dto.Compression, rawLength, dto.Checksum, dto.Payload);
        var bytes = Sortopia.Core.Serialization.MessagePackSetup.serialize(damaged);
        File.WriteAllBytes(file, bytes);
        var status = Assert.Single(RunParameterExecution.inspectFolder(Path.Combine(folder, "runParameters"), null!, Token)).Outputs;
        Assert.Equal(outputState.Invalid, status.State);
        var parameterFile = Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack").Single();
        Assert.Equal(outputState.Invalid, RunParameterExecution.inspectFileIntegrity(parameterFile, Token).Outputs.State);
        Assert.NotEmpty(status.Error);
        Assert.Single(status.Available);
        Assert.Equal(runExecutionStatus.Failed, RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token).Status);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal(1, Sortopia.Cli.Program.main(["check-results", "--parameters-folder", Path.Combine(folder, "runParameters")]));
    }

    [Fact]
    public void Complete_work_skips_executors_even_without_setup_payloads()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder));
        var ready = prepared;
        Completed(RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token));
        foreach (var file in DataFiles(folder, "setup")) File.Delete(file);
        var messages = new List<string>();
        var retry = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, new Progress(update => messages.Add(update.Message)), Token);
        Completed(retry);
        Assert.All(retry.Results.SelectMany(call => call.StoredOutputs), output => Assert.True(output.Reused));
        Assert.Equal(ready.WorkItemIds.Length, messages.Count(message => message.StartsWith("Skipping complete work item")));
        Assert.Equal(0, Sortopia.Cli.Program.main(["check-results", "--parameters-folder", Path.Combine(folder, "runParameters")]));
    }

    [Fact]
    public void Different_setup_inputs_with_the_same_query_do_not_mark_each_other_complete()
    {
        var (world, project) = Create(true);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var ready = prepared;
        var first = RunParameterFiles.loadWorkItem(folder, ready.WorkItemIds[0]);
        var other = RunParameterFiles.loadWorkItem(folder, ready.WorkItemIds[2]);
        var firstPlan = FileResultsHost.plan(first.ProjectId, first.Results, first.Parameters, first.SetupInputs);
        var otherPlan = FileResultsHost.plan(other.ProjectId, other.Results, other.Parameters, other.SetupInputs);
        Assert.Equal(firstPlan.Values.Single().Key.QueryId, otherPlan.Values.Single().Key.QueryId);
        Assert.NotEqual(firstPlan.Values.Single().Key.Id, otherPlan.Values.Single().Key.Id);
        Completed(RunParameterExecution.executeFile(Path.Combine(folder, "runParameters", first.Id + ".msgpack"), null!, Token));
        var statuses = RunParameterExecution.inspectFolder(Path.Combine(folder, "runParameters"), null!, Token);
        Assert.Equal(outputState.Complete, statuses[0].Outputs.State);
        Assert.Equal(outputState.Pending, statuses[2].Outputs.State);
    }

    [Fact]
    public async Task Concurrent_identical_generations_publish_identical_parameter_files()
    {
        var (world, project) = Create(false);
        var reports = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Prepare(world, project), Token)));
        Assert.All(reports, report => Completed(report.Execution));
        Assert.Single(reports.Select(report => string.Join(",", report.WorkItemIds)).Distinct());
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        Assert.Single(RunParameterFiles.listWorkItems(Path.Combine(folder, "runParameters"), Token));
        Assert.False(Directory.Exists(Path.Combine(folder, "executions")));
    }

    [Fact]
    public void Each_output_uses_only_its_declared_dependencies_and_saving_cannot_change_them()
    {
        var (world, project) = Create(true);
        var value = project.ResolvedRuns()[0];
        var config = value.ProjectConfiguration.Setup.Value;
        var definition = SetupFunctionCatalog.require(config.FunctionName);
        var parameters = RunParameterSets.create(value).Setup.Value[0];
        var host = new FileRunHost(WorkspaceRunDocument.resolveByRunId(world, (value).Id), Root, Token).ForSetup(parameters);
        var source = config.Outputs.Single(output => output.DataType.IsSortableTests);
        var reference = host.Database.Find(source.SourceProjectId, source.DataType, parameters);
        var models = sortopiaDataType.NewSorterModelSet("");
        var modelSource = config.Outputs.Single(output => output.DataType.IsSorterModelSet);
        var modelReference = host.Database.Find(modelSource.SourceProjectId, modelSource.DataType, parameters);
        var changed = new storedDataReference(reference.ProjectId, Guid.NewGuid(), reference.QueryId, reference.Phase, reference.DataType);
        var first = OutputPlan.create(project.Definition.id, config.DatabaseName, true, config.FunctionName, config.FunctionVersion,
            definition.Outputs, config.DataTypes, parameters, ListModule.OfArray(new[] { reference, modelReference }));
        var second = OutputPlan.create(project.Definition.id, config.DatabaseName, true, config.FunctionName, config.FunctionVersion,
            definition.Outputs, config.DataTypes, parameters, ListModule.OfArray(new[] { changed, modelReference }));
        Assert.Equal(first.Single(pair => Equals(pair.Key.DataType, models)).Value.Key.Id, second.Single(pair => Equals(pair.Key.DataType, models)).Value.Key.Id);
        Assert.Equal(first.Single(pair => Equals(pair.Key.DataType, source.DataType)).Value.Key.QueryId, second.Single(pair => Equals(pair.Key.DataType, source.DataType)).Value.Key.QueryId);
        Assert.NotEqual(first.Single(pair => Equals(pair.Key.DataType, source.DataType)).Value.Key.Id, second.Single(pair => Equals(pair.Key.DataType, source.DataType)).Value.Key.Id);
        var never = FuncConvert.FromFunc<Unit, sortopiaStorageData>(_ => throw new Exception("Factory must not run"));
        Assert.Throws<ArgumentException>(() => host.Database.Save(host.Outputs.Output(models, ListModule.Singleton(reference)), never));
        Assert.Throws<ArgumentException>(() => host.Database.Save(host.Outputs.Output(source.DataType, ListModule.Empty<storedDataReference>()), never));
        Assert.Empty(host.Outputs.Stored);
    }

    [Fact]
    public void Changed_spans_preserve_existing_files_and_add_new_work()
    {
        var (world, project) = Create(false);
        var first = Prepare(world, project); Completed(first.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var original = first;
        var dto = RunDto.fromDomain(project.ResolvedRuns()[0]);
        dto.resultsParameterSpans.Single(span => span.keyName == "SortableDataFormat").values = ["Bools", "Ints"];
        var changed = RunDto.toDomain(project.Snapshot(), dto);
        var parent = WorkspaceFixtures.WithRuns(project, [changed]);
        // A saved definition can be reconstructed without changing the project's sealed configuration.
        var selected = new WorkspaceDocumentIndex(world).FindProject(parent.Definition.id).Document;
        var updated = WorkspaceNavigation.replaceProject(WorkspaceDocumentModule.withRuns(selected, [dto]), world);
        var second = Prepare(updated, parent); Completed(second.Execution);
        Assert.All(original.WorkItemIds, id => Assert.Contains(id, second.WorkItemIds));
        Assert.Equal(2, RunParameterFiles.listWorkItems(Path.Combine(folder, "runParameters"), Token).Length);
        Assert.False(Directory.Exists(Path.Combine(folder, "preparations")));
    }
    [Fact]
    public void Folder_execution_filters_by_run_and_ignores_nonparameter_and_temporary_files()
    {
        var (world, project) = Create(false);
        var saved = WorkspaceFileStore.LoadWorkspace(Root);
        var first = Prepare(world, project); Completed(first.Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var dto = RunDto.fromDomain(project.ResolvedRuns()[0]); dto.id = Guid.NewGuid(); dto.runName = "Second";
        dto.resultsParameterSpans.Single(span => span.keyName == "SortableDataFormat").values = ["Ints"];
        var secondRun = RunDto.toDomain(project.Snapshot(), dto);
        var snapshot = WorkspaceDocumentModule.clone(world);
        snapshot.Modules[0].Projects[0] = WorkspaceDocumentModule.withRuns(snapshot.Modules[0].Projects[0], [.. snapshot.Modules[0].Projects[0].Runs, dto]);
        var updated = WorkspaceFileStore.SaveDocument(snapshot, saved, Token).Workspace;
        var generated = RunParameterExecution.generateInScope(updated.ResolveRun(secondRun.Id), Root, null!, Token); Completed(generated.Execution);
        var parameters = Path.Combine(folder, "runParameters");
        File.WriteAllText(Path.Combine(parameters, "notes.txt"), "Ignore me");
        File.WriteAllBytes(Path.Combine(parameters, Guid.NewGuid() + ".msgpack.interrupted.tmp"), [1, 2]);
        Assert.Equal(2, RunParameterFiles.listWorkItems(parameters, Token).Length);
        Assert.Equal(0, Sortopia.Cli.Program.main(["execute-results", "--parameters-folder", parameters, "--run", secondRun.Id.ToString()]));
        var states = RunParameterExecution.inspectFolder(parameters, null!, Token);
        Assert.Equal(outputState.Pending, states.Single(item => item.RunId == project.Runs[0].id).Outputs.State);
        Assert.Equal(outputState.Complete, states.Single(item => item.RunId == secondRun.Id).Outputs.State);
        Assert.Equal(0, Sortopia.Cli.Program.main(["list-parameters", "--parameters-folder", parameters]));
        Completed(RunParameterExecution.executeFolder(parameters, null!, null!, Token));
        Assert.Equal(2, DataFiles(folder, "results").Length);
        Assert.False(Directory.Exists(Path.Combine(folder, "preparations")));
    }

    [Fact]
    public void Empty_invalid_and_mixed_project_folders_are_rejected_without_results()
    {
        var (world, project) = Create(false);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder);
        var parameters = Directory.CreateDirectory(Path.Combine(folder, "runParameters")).FullName;
        Assert.Contains("No parameter files", RunParameterExecution.executeFolder(parameters, null!, null!, Token).Error);
        Completed(Prepare(world, project).Execution);
        var file = Directory.GetFiles(parameters, "*.msgpack").Single();
        var alias = Path.Combine(parameters, Guid.Parse(Path.GetFileNameWithoutExtension(file)).ToString("N") + ".msgpack");
        File.Copy(file, alias);
        Assert.Contains("canonical", RunParameterExecution.executeFolder(parameters, null!, null!, Token).Error);
        File.Delete(alias);
        // Work files use compressed envelopes, so use their normal loader to obtain a complete invocation.
        var item = RunParameterFiles.loadFile(file);
        var foreign = new runParametersDto(RunParameterSchema.version, Guid.NewGuid(), item.RunId, item.Results.FunctionName, item.Results.FunctionVersion, item.Results.DatabaseName,
            [new preparedOutputDto("SortableTests", "", [])], [], [], 1, null!, null!, null!);
        var raw = Sortopia.Core.Serialization.MessagePackSetup.serialize(foreign);
        var id = new Guid(System.Security.Cryptography.SHA256.HashData(raw)[..16]);
        var envelope = new runParametersEnvelopeDto(1, "runParameters", System.Security.Cryptography.SHA256.HashData(raw), raw);
        File.WriteAllBytes(Path.Combine(parameters, id + ".msgpack"), MessagePack.MessagePackSerializer.Serialize(envelope,
            Sortopia.Core.Serialization.MessagePackSetup.options.WithCompression(MessagePack.MessagePackCompression.Lz4BlockArray), Token));
        Assert.Contains("project definition", RunParameterExecution.executeFolder(parameters, null!, null!, Token).Error);
        Assert.Empty(DataFiles(folder, "results"));
    }
    public void Dispose() => temporary.Delete(true);
}
