using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Theory]
    [InlineData(false, "Random")]
    [InlineData(false, "Best")]
    [InlineData(true, "Random")]
    [InlineData(true, "Best")]
    public void Selected_generated_inputs_persist_and_execute_without_the_source_workspace(bool branch, string selection)
    {
        var (world, project) = Create(branch, multipleOutputs: true, initialCount: 2, selection: selection);
        var prepared = Prepare(world, project); Completed(prepared.Execution);
        var folder = Isolate(Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(project.Definition.id).RelativeFolder));
        var report = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token);
        Completed(report);
        ISortopiaDb database = new SortopiaFileDb(folder, project.Definition.id);
        var calls = branch ? prepared.Execution.Setup : report.Results;
        Assert.NotEmpty(calls);
        foreach (var call in calls)
        {
            Assert.Equal(2, call.Parameters.TryFind(ParamKeys.initialSorterModelCountKey).Value);
            Assert.Equal(selection == "Random", call.Parameters.TryFind(ParamKeys.initialSorterSelectionKey).Value.IsRandom);
            var output = call.StoredOutputs.Single(output => output.Reference.DataType.IsSorterModelSet);
            var stored = database.Load(output.Reference, Token);
            Assert.True(stored.IsOk);
            Assert.Equal(2, Assert.IsType<sortopiaStorageData.SorterModelSet>(stored.ResultValue.Value).Item.Count);
        }
        var retry = RunParameterExecution.executeFolder(Path.Combine(folder, "runParameters"), null!, null!, Token);
        Completed(retry);
        Assert.All(retry.Results.SelectMany(call => call.StoredOutputs), output => Assert.True(output.Reused));
    }
}
