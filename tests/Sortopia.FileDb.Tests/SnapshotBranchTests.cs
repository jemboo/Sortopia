using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Functions;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Fact]
    public void Snapshot_branch_matches_the_saved_identity_even_when_the_producing_function_version_is_obsolete()
    {
        var branch = PoolBranch(false, "Random(rng=LCG, seed=17)");
        Completed(RunParameterExecution.executeFile(branch.Path, null!, Token));
        var item = RunParameterFiles.loadFile(branch.Path);
        var snapshot = RunOutputFiles.loadSnapshot(branch.Folder, item, 2, Token);
        var old = new runParameters(Guid.NewGuid(), item.ProjectId, item.RunId,
            new(item.Results.DatabaseName, item.Results.FunctionName, "0", item.Results.Outputs, item.Results.ParameterDefaults),
            item.Parameters, item.SetupInputs, item.SetNumber, item.SetupSetNumber, item.SetupSuffixStages, item.ResultsSuffixStages, item.Reporting, item.Sgd);
        var savedId = RunParameterFiles.saveWorkItem(branch.Folder, old, Token);
        var parameters = old.Parameters.WithBinding(ParameterBinding.create(ParamKeys.snapshotIntervalKey, old.Sgd.Value.SnapshotInterval))
            .WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, 2));
        var key = DataKey.create(item.ProjectId, old.Results.DatabaseName, false, old.Results.FunctionName, "0", sortopiaDataType.NewSorterPoolSet(""),
            ListModule.OfSeq(parameters.ParamMap.Keys), parameters, old.SetupInputs);
        var store = new SortopiaFileDb(branch.Folder, item.ProjectId);
        var saved = ((ISortopiaDb)store).GetOrCreate(key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(sortopiaStorageData.NewSorterPoolSet(snapshot))), Token);
        Assert.True(saved.IsOk);
        var source = SnapshotBranch.read(store.GetPath(key.Reference), null, Token);
        Assert.Equal("0", source.Invocation.Results.FunctionVersion);
        Assert.Equal(2, source.Generation);
        Assert.Equal(key.Reference, source.Snapshot);
        Assert.Equal(savedId, SnapshotBranch.readWorkItem(store.GetPath(key.Reference), savedId, Token).Invocation.Id);
        Assert.Throws<InvalidOperationException>(() => SnapshotBranch.readWorkItem(store.GetPath(key.Reference), item.Id, Token));
        Assert.Contains(SnapshotBranch.choices(branch.Folder, Token), choice => choice.Generation == 2
            && choice.Snapshot.Equals(key.Reference) && choice.Invocation.Results.FunctionVersion == "0");
        Assert.DoesNotContain(SnapshotBranch.choices(branch.Folder, Token), choice => choice.Generation == 1);
        Assert.Throws<InvalidOperationException>(() => SnapshotBranch.read(store.GetPath(key.Reference), FSharpOption<Guid>.Some(Guid.NewGuid()), Token));
        File.Delete(Path.Combine(branch.Folder, "runParameters", savedId + ".msgpack"));
        Assert.Equal(2, SnapshotBranch.generation(branch.Folder, key.Reference, Token));
        Assert.DoesNotContain(SnapshotBranch.choices(branch.Folder, Token), choice => choice.Snapshot.Equals(key.Reference));
        Assert.Throws<InvalidOperationException>(() => SnapshotBranch.read(store.GetPath(key.Reference), null, Token));
    }
}
