using Microsoft.FSharp.Collections;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    public static IEnumerable<object[]> SourceKinds =>
        from encoding in new[] { "msce", "mssi", "msrs", "msuf4", "msuf6", "msuf_k" }
        from activation in new[] { "simple", "simple-r", "simple-s", "simple-s-max-paths" }
        from order in new[] { "simple", "ranked" }
        select new object[] { encoding + "." + activation.Replace("simple", order) };

    private static sorterModelKind KindFor(string source)
    {
        var parts = source.Split('.');
        var encoding = SorterEncoding.fromString(parts[0]);
        var activation = parts[1].Replace("ranked", "simple") switch
        {
            "simple-r" => activationKind.BoundedInteger,
            "simple-s" => activationKind.IndependentBoolean,
            "simple-s-max-paths" => activationKind.PathThreshold,
            _ => activationKind.AllActive
        };
        return parts[1].StartsWith("ranked", StringComparison.Ordinal)
            ? SorterModelKind.ranked(encoding, activation) : SorterModelKind.create(encoding, activation);
    }

    [Theory]
    [InlineData("msrs.ranked-s-max-paths", "RankerMutationRate", "0", "1")]
    [InlineData("msce.simple-s", "ActivatorMutationRate", "0", "1")]
    [InlineData("msrs.simple-s-max-paths", "MinPathCount", "0", "32")]
    [InlineData("msuf_k.simple-r", "SeedSelfSymRate", "0", "2")]
    public void Source_specific_values_can_be_swept(string source, string key, string first, string second)
    {
        var (folder, _) = ToroidalBranch(false, false, sourceVariant: source,
            sweep: [new() { keyName = key, values = [first, second] }]);
        var paths = Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack");
        var items = paths.Select(RunParameterFiles.loadFile).OrderBy(item => item.Parameters.TryFindText(key).Value).ToArray();
        Assert.Equal(new[] { first, second }, items.Select(item => item.Parameters.TryFindText(key).Value));
        Assert.NotEqual(items[0].Id, items[1].Id);
        foreach (var path in paths)
            Completed(RunParameterExecution.executeFile(path, null!, Token));
        var snapshots = items.Select(item => RunOutputFiles.loadSnapshot(folder, item, 0, Token)).ToArray();
        // The ancestry anchor records the new mutator even at generation zero.
        // Only that metadata may differ between the starting populations.
        Assert.NotEqual(snapshots[0].Pools[0].Genealogy.Value.MutatorId, snapshots[1].Pools[0].Genealogy.Value.MutatorId);
        static byte[] StartingPopulation(sorterPoolSet snapshot) =>
            MessagePackSetup.serialize(SorterPoolSetDto.fromDomain(new(snapshot.Generation, snapshot.TestsId,
                snapshot.Pools.Select(SorterPoolGenealogy.clear).ToArray(), snapshot.Lattice)));
        Assert.Equal(StartingPopulation(snapshots[0]), StartingPopulation(snapshots[1]));
    }

    [Fact]
    public void Detection_skips_empty_pools_and_rejects_missing_or_conflicting_activations()
    {
        var (folder, path) = ToroidalBranch(true, false, sourceVariant: "msrs.simple");
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        var snapshot = RunOutputFiles.loadSnapshot(folder, RunParameterFiles.loadFile(path), 0, Token);
        var pool = snapshot.Pools.First(p => p.Members.Length > 0);
        var empty = new sorterPool(Guid.NewGuid(), 0, [], null);
        sorterPoolSet Set(params sorterPool[] pools) => new(snapshot.Generation, snapshot.TestsId, pools, null);
        Assert.Equal(KindFor("msrs.simple"), SorterPoolSet.getModelKind(Set(empty, pool)));
        Assert.Throws<ArgumentException>(() => SorterPoolSet.getModelKind(Set(empty)));
        var m = pool.Members[0];
        var paths = new sorterPoolMember(m.Id, sorterModel.createWithMaxPaths(m.Model.Encoding), m.MutationIndex,
            m.MutationMod, m.Birthday, m.Lifespan, m.ParentId, m.Evaluation, m.History);
        Assert.Throws<ArgumentException>(() => SorterPoolSet.getModelKind(Set(pool, new(Guid.NewGuid(), 0, [paths], null))));
    }

    private const string CeMeasure = "CeLen(fUnsorted=false, fRefl=false)";
    private const string StageMeasure = "StgLen(fUnsorted=false, fRefl=false)";

    [Fact]
    public void Frozen_single_measure_toroidal_files_resume_like_equal_left_and_right_defaults()
    {
        var (folder, path) = ToroidalBranch(true, false, sourceVariant: "msrs.simple");
        var current = RunParameterFiles.loadFile(path);
        var measure = current.Parameters.TryFind(ParamKeys.sorterEvalLKey).Value;
        Assert.Equal(measure, current.Parameters.TryFind(ParamKeys.sorterEvalRKey).Value);
        var old = SgdFunctions.toroidalForSavedKind("1", KindFor("msrs.simple"));
        var parameters = current.Parameters.WithValue("SorterEval_L", null).WithValue("SorterEval_R", null)
            .WithBinding(ParameterBinding.create(ParamKeys.sorterEvalMeasureKey, measure));
        var config = new resultsConfig(current.Results.DatabaseName, current.Results.FunctionName, old.Version,
            [new(current.Results.Outputs.Head.DataType, ListModule.OfSeq(old.RequiredParameters.Select(k => k.Name)))],
            ListModule.OfSeq(parameters.ParamMap.Values));
        var legacy = new runParameters(Guid.Empty, current.ProjectId, current.RunId, config, parameters,
            current.SetupInputs, current.SetNumber, current.SetupSetNumber, current.SetupSuffixStages,
            current.ResultsSuffixStages, current.Reporting, current.Sgd);
        var id = RunParameterFiles.saveWorkItem(folder, legacy, Token);
        var oldPath = Path.Combine(folder, "runParameters", id + ".msgpack");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var interrupted = ExecuteWithGenerations(oldPath, [], cancel.Token, generation => { if (generation == 1) cancel.Cancel(); });
        Assert.True(interrupted.Status == runExecutionStatus.Cancelled, interrupted.Error);
        List<int> progress = [];
        Completed(ExecuteWithGenerations(oldPath, progress, Token));
        Assert.Equal(1, progress[0]);
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        var saved = RunParameterFiles.loadFile(oldPath);
        Assert.Equal("1", saved.Results.FunctionVersion);
        Assert.Equal(RunOutputFiles.loadSummaryHistory(folder, saved, Token).Value.Summary,
            RunOutputFiles.loadSummaryHistory(folder, current, Token).Value.Summary);
        Assert.Equal(RunOutputFiles.loadSnapshot(folder, saved, 4, Token), RunOutputFiles.loadSnapshot(folder, current, 4, Token));
    }

    [Fact]
    public void Toroidal_measures_sweep_independently_and_identify_distinct_results()
    {
        var (folder, _) = ToroidalBranch(true, false, sourceVariant: "msrs.simple", sweep: [
            new() { keyName = "SorterEval_L", values = [CeMeasure, StageMeasure] },
            new() { keyName = "SorterEval_R", values = [CeMeasure, StageMeasure] }]);
        var items = RunParameterFiles.listWorkItems(Path.Combine(folder, "runParameters"), Token);
        Assert.Equal(4, items.Length);
        Assert.Equal(4, items.Select(item => item.Id).Distinct().Count());
        Assert.Equal(4, items.Select(item => RunOutputFiles.snapshotPath(folder, item, 0)).Distinct().Count());
        Assert.Equal(4, items.Select(item => RunOutputFiles.temporarySnapshotPath(folder, item)).Distinct().Count());
        Assert.Equal(4, items.Select(item => (item.Parameters.TryFindText("SorterEval_L").Value,
            item.Parameters.TryFindText("SorterEval_R").Value)).Distinct().Count());
    }

    [Theory, MemberData(nameof(SourceKinds))]
    public void Unified_toroidal_specializes_to_the_source_and_resumes(string source)
    {
        var expected = KindFor(source);
        var (folder, path) = ToroidalBranch(expected.Encoding.IsMsrs, scan: expected.Activation.IsIndependentBoolean,
            diffuse: expected.Activation.IsPathThreshold, msufK: expected.Encoding.IsMsufK, sourceVariant: source,
            sweep: [new() { keyName = "SorterEval_L", values = [CeMeasure] },
                    new() { keyName = "SorterEval_R", values = [StageMeasure] }]);
        var item = RunParameterFiles.loadFile(path);
        Assert.Equal("sorter-sgd.toroidal", item.Results.FunctionName);
        Assert.Equal("2", item.Results.FunctionVersion);
        bool Has(string key) => item.Parameters.TryFindText(key) is not null;
        Assert.False(Has("SorterEvalMeasure"));
        Assert.Equal(expected.IsRanked, Has("RankerMutationRate"));
        Assert.Equal(expected.Activation.IsPathThreshold, Has("MinPathCount"));
        Assert.Equal(expected.Activation.IsIndependentBoolean || expected.Activation.IsBoundedInteger, Has("ActivatorMutationRate"));
        Assert.Equal(expected.Encoding.IsMsce, Has("InsertionRate"));
        Assert.Equal(expected.Encoding.IsMsufK, Has("SeedParaRate"));
        Assert.Equal(expected.Encoding.IsMsuf4 || expected.Encoding.IsMsuf6 || expected.Encoding.IsMsufK, Has("SeedModificationRate"));
        Assert.Equal(!expected.Encoding.IsMsce && !expected.Encoding.IsMssi, Has("SelfSymRate"));

        var baseline = Path.Combine(temporary.FullName, "Uninterrupted");
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(baseline, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var interrupted = ExecuteWithGenerations(path, [], cancel.Token, generation => { if (generation == 1) cancel.Cancel(); });
        Assert.Equal(runExecutionStatus.Cancelled, interrupted.Status);
        List<int> progress = [];
        Completed(ExecuteWithGenerations(path, progress, Token));
        Assert.Equal(1, progress[0]);
        Completed(RunParameterExecution.executeFile(Path.Combine(baseline, Path.GetRelativePath(folder, path)), null!, Token));
        foreach (var key in RunOutputFiles.keys(item))
            Assert.Equal(File.ReadAllBytes(new SortopiaFileDb(baseline, item.ProjectId).GetPath(key.Reference)),
                File.ReadAllBytes(new SortopiaFileDb(folder, item.ProjectId).GetPath(key.Reference)));
        var summary = RunOutputFiles.loadSummaryHistory(folder, item, Token).Value.Summary;
        Assert.Equal(Enumerable.Range(0, 5), summary.Rows.Select(row => row.Generation).Distinct());
        foreach (var row in summary.Rows)
        {
            var left = summary.Lattice.Value.Positions[row.PoolId].Coords[0] == 0;
            Assert.Equal(left ? row.MeanCeLength : row.MeanStageLength, row.MeanScore);
            Assert.Equal(left ? row.MinimumCeLength : row.MinimumStageLength, row.MinimumScore);
        }
        foreach (var generation in new[] { 0, 4 })
        {
            var snapshot = RunOutputFiles.loadSnapshot(folder, item, generation, Token);
            Assert.Equal(expected, SorterPoolSet.getModelKind(snapshot));
            var snapshotPath = RunOutputFiles.snapshotPath(folder, item, generation);
            Assert.True(File.Exists(snapshotPath + ".kind"));
            var info = PoolModelMetadata.preview(snapshotPath, Token);
            Assert.Equal(expected, info.Kind);
            Assert.Equal(snapshot.Pools.Length, info.PoolCount);
            var uncached = Path.Combine(temporary.FullName, $"legacy-{generation}.msgpack");
            File.Copy(snapshotPath, uncached);
            Assert.Equal(info, PoolModelMetadata.preview(uncached, Token));
            Assert.Equal(expected, SgdFunctions.snapshotMutator(item.Parameters, snapshot).Kind);
        }
    }
}
