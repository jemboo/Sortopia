using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Theory]
    [InlineData("Random(rng=SplitMix64, seed=2147483647)")]
    [InlineData("Random(rng=LCG, seed=42)")]
    [InlineData("Random(rng=Net, seed=7)")]
    [InlineData("Best(distinct=true, measure=CeLen(fUnsorted=false, fRefl=true))")]
    public void Prepared_files_preserve_the_typed_initial_selection(string text)
    {
        var (world, consumer) = SgdWorkspace();
        Completed(Prepare(world, consumer).Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        var item = Assert.Single(RunParameterFiles.listWorkItems(Path.Combine(folder, "runParameters"), Token));
        var selection = InitialSorterSelection.fromString(text);
        var parameters = item.Parameters.WithBinding(ParameterBinding.create(ParamKeys.initialSorterSelectionKey, selection));
        var updated = new runParameters(Guid.NewGuid(), item.ProjectId, item.RunId, item.Results, parameters,
            item.SetupInputs, item.SetNumber, item.SetupSetNumber, item.SetupSuffixStages, item.ResultsSuffixStages, item.Reporting, item.Sgd);
        var id = RunParameterFiles.saveWorkItem(folder, updated, Token);
        var loaded = RunParameterFiles.loadWorkItem(folder, id);
        Assert.Equal(selection, loaded.Parameters.TryFind(ParamKeys.initialSorterSelectionKey).Value);
        Assert.Equal(text, loaded.Parameters.TryFindText("InitialSorterSelection").Value);
        Assert.Equal(id, loaded.Id);
        Assert.Equal(parameters, loaded.Parameters);
    }
}
