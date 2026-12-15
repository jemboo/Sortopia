using Microsoft.FSharp.Collections;
using Sortopia.Core.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Fact]
    public void Carried_source_generation_does_not_replace_the_selected_snapshot_generation()
    {
        var contract = ResultsSourceContracts.forSetup(SetupFunctionNames.poolSource, true, false,
            ResultsFunctionNames.fromPoolsMsuf4SimpleSgd, sortopiaDataType.NewSorterPoolSet(""), new[] { "SourceGeneration" });
        Assert.Single(contract.QueryKeys, key => key == "SourceGeneration");
        Assert.Single(contract.QueryKeys, key => key == "GenerationCurrent");
    }

    [Fact]
    public void Source_generation_keeps_old_input_identity_and_resolves_only_the_selected_run()
    {
        var branch = PoolBranch(false, "Random(rng=LCG, seed=17)", exact: true);
        var item = RunParameterFiles.loadFile(branch.Path);
        var scope = WorkspaceFileStore.LoadWorkspace(Root).ResolveRun(item.RunId);
        var host = new FileRunHost(scope, Root, Token);
        var original = Directory.GetFiles(branch.Folder, "*.msgpack", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        parameterSet At(int generation) => parameterSet.fromBindings([ParameterBinding.create(ParamKeys.sourceGenerationKey, generation)]);
        var same = host.PreparePoolSource(At(2));
        Assert.Equal(item.SetupInputs.OrderBy(value => value.Id), same.Select(value => value.Reference).OrderBy(value => value.Id));
        foreach (var file in original) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        var next = host.PreparePoolSource(At(4));
        var pool = next.Single(value => value.Reference.DataType.IsSorterPoolSet).Reference;
        var test = next.Single(value => value.Reference.DataType.IsSortableTests).Reference;
        Assert.NotEqual(item.SetupInputs.Single(value => value.DataType.IsSorterPoolSet), pool);
        Assert.Equal(item.SetupInputs.Single(value => value.DataType.IsSortableTests), test);
        var path = new SortopiaFileDb(branch.Folder, item.ProjectId).GetPath(pool);
        var dependency = Assert.Single(DataEnvelope.dependencies(DataEnvelope.readHeader(path, Token).Envelope));
        var producer = scope.FindProject(dependency.ProjectId).Value;
        var sourcePath = new SortopiaFileDb(Path.Combine(Root, producer.RelativeFolder), dependency.ProjectId).GetPath(dependency);
        Assert.Equal("4", FileInspection.readDataQuery(sourcePath, Token).Parameters.Single(value => value.KeyName == "GenerationCurrent").FormattedValue);
        var files = Directory.GetFiles(branch.Folder, "*.msgpack", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        Assert.Contains("no saved permanent snapshot", Assert.Throws<ArgumentException>(() => host.PreparePoolSource(At(3))).Message);
        Assert.Throws<ArgumentException>(() => host.PreparePoolSource(At(-1)));
        foreach (var file in files) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        Assert.Equal(files.Keys.Order(), Directory.GetFiles(branch.Folder, "*.msgpack", SearchOption.AllDirectories).Order());
    }
}
