using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    private sealed class SeedReadDatabase(IRunDatabase inner) : IRunDatabase
    {
        public int ModelReads { get; private set; }
        public sortopiaStorageData Load(storedDataReference reference)
        {
            if (reference.DataType.IsSorterModelSet) ModelReads++;
            return inner.Load(reference);
        }
        public storedDataReference Find(sortopiaDataType type) => inner.Find(type);
        public storedDataReference Find(runDataOutput output) => inner.Find(output);
        public storedDataReference Find(Guid project, sortopiaDataType type, parameterSet parameters) => inner.Find(project, type, parameters);
        public void Save(runDataOutput output, sortopiaStorageData value) => inner.Save(output, value);
        public void Save(runDataOutput output, FSharpFunc<Unit, sortopiaStorageData> factory) => inner.Save(output, factory);
    }

    [Theory]
    [InlineData("Random", false)]
    [InlineData("Best", false)]
    [InlineData("Random", true)]
    [InlineData("Best", true)]
    public void Seed_cache_uses_the_initial_count_and_measure_and_ignores_the_evolution_measure(string selection, bool msrs)
    {
        var (world, consumer) = SgdWorkspace(msrs: msrs, sourceCount: 16, width: 16,
            resultsSpans: [new() { keyName = "InitialSorterSelection", values = [selection] }]);
        Completed(Prepare(world, consumer).Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        var item = RunParameterFiles.loadFile(Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack")));
        var original = FileResultsHost.createWithPreparedInputs(1, folder, item.ProjectId, item.Results, item.Parameters,
            ListModule.OfSeq(item.SetupInputs.Select(reference => new storedOutput(reference, false))),
            MapModule.Empty<storedDataReference, sortopiaStorageData>(), item.Reporting, item.Sgd, Token);
        var database = new SeedReadDatabase(original.Database);
        var cache = FSharpOption<RunPreparationCache>.Some(new());
        runHost Host(parameterSet parameters) => new(original.Phase, parameters, database, original.Outputs, Token,
            original.EvaluationParallelism, original.Reporting, original.Sgd, original.ResumeSnapshot, cache,
            original.GenerationProgress, original.EvaluationBudget);
        var definition = ResultsFunctionCatalog.require(item.Results.FunctionName);
        definition.Prepare.Invoke(Host(item.Parameters));
        Assert.Equal(1, database.ModelReads);
        const string otherMeasure = "CeLen(fUnsorted=false, fRefl=false)";
        var evolutionChanged = item.Parameters.WithBinding(ParameterBinding.create(ParamKeys.sorterEvalMeasureKey, otherMeasure));
        definition.Prepare.Invoke(Host(evolutionChanged));
        Assert.Equal(1, database.ModelReads);
        var initialChanged = selection == "Best"
            ? evolutionChanged.WithBinding(ParameterBinding.create(ParamKeys.initialSorterSelectionKey, InitialSorterSelection.fromString(SelectionText(selection, measure: otherMeasure))))
            : evolutionChanged.WithBinding(ParameterBinding.create(ParamKeys.distinctSorterHashesKey, distinctSorterHashes.None));
        definition.Prepare.Invoke(Host(initialChanged));
        Assert.Equal(selection == "Best" ? 2 : 1, database.ModelReads);
        definition.Prepare.Invoke(Host(item.Parameters));
        Assert.Equal(selection == "Best" ? 2 : 1, database.ModelReads);
        var smaller = item.Parameters.WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 1));
        definition.Prepare.Invoke(Host(smaller));
        Assert.Equal(selection == "Best" ? 3 : 2, database.ModelReads);
        definition.Prepare.Invoke(Host(item.Parameters));
        Assert.Equal(selection == "Best" ? 3 : 2, database.ModelReads);
    }

    [Theory]
    [InlineData("Random", false)]
    [InlineData("Random", true)]
    [InlineData("Best", false)]
    [InlineData("Best", true)]
    public void Prepared_seeds_and_tests_execute_without_reloading_sources(string selection, bool msrs)
    {
        var (world, consumer) = SgdWorkspace(msrs: msrs, sourceCount: 16, width: 16, sgd: new(2, 2, null),
            resultsSpans: [new() { keyName = "InitialSorterSelection", values = [selection] }]);
        Completed(Prepare(world, consumer).Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder));
        var path = Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack"));
        var sources = Directory.GetFiles(Path.Combine(folder, "data", "setup"), "*.msgpack", SearchOption.AllDirectories)
            .ToDictionary(file => file, File.ReadAllBytes);
        Assert.Contains(sources.Keys, path => path.Contains("SortableTests"));
        Assert.Contains(sources.Keys, path => path.Contains("SorterModelSet"));
        var dispatched = false;
        var progress = new ItemProgress(update => {
            if (update.State != workItemExecutionState.Running) return;
            dispatched = true;
            // This test's isolated source is unavailable after preparation. Both
            // selection modes must execute using only their cached seed population.
            foreach (var file in sources.Keys) File.Delete(file);
        });
        try
        {
            Completed(RunParameterExecution.executeFilesWithOptions([path], new(1, 2, 0), null!, progress, Token));
            Assert.True(dispatched);
        }
        finally
        {
            foreach (var file in sources) File.WriteAllBytes(file.Key, file.Value);
        }
        Assert.Equal(outputState.Complete, RunParameterExecution.inspectFile(path, Token).Outputs.State);
    }
}
