using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Sorting.Inputs;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

// Reference equality keeps WPF selection from traversing the model and its history.
public sealed class GridNetworkMember(int poolIndex, sorterPool pool, sorterPoolMember member)
{
    public int PoolIndex { get; } = poolIndex;
    public Guid PoolId => pool.Id;
    public sorterPoolMember Member { get; } = member;
    public int CeLength => SorterEval.getCeLength(Member.Evaluation);
    public int StageLength => SorterEval.getStageLength(Member.Evaluation);
    public bool Successful => SorterEval.getUnsortedCount(Member.Evaluation) == 0;
    public string Label => $"{Member.Id.ToString()[..8]} · Pool {PoolIndex} · {CeLength} CEs · {StageLength} stages";
    public override string ToString() => Label;
}

/// <summary>One selected snapshot; bin membership uses saved evaluations, never a population reevaluation.</summary>
internal sealed class GridSnapshotData
{
    private readonly Dictionary<Guid, GridNetworkMember[]> pools;
    private readonly Dictionary<(bool Successful, int Stage, int Ce), GridNetworkMember[]> bins;
    internal sorterPoolSet Snapshot { get; }
    internal sortableTests? Tests { get; }
    internal string TestsError { get; }

    private GridSnapshotData(sorterPoolSet snapshot, sortableTests? tests, string testsError, CancellationToken token)
    {
        Snapshot = snapshot; Tests = tests; TestsError = testsError;
        pools = [];
        for (var index = 0; index < snapshot.Pools.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var pool = snapshot.Pools[index];
            pools.Add(pool.Id, pool.Members.Select(member => new GridNetworkMember(index, pool, member)).ToArray());
        }
        bins = pools.Values.SelectMany(rows => rows).GroupBy(row => (row.Successful, row.StageLength, row.CeLength))
            .ToDictionary(group => group.Key, group => group.ToArray());
    }

    internal static GridSnapshotData Read(string path, int generation, Guid testsId, CancellationToken token)
    {
        var snapshot = FileInspection.loadPoolSnapshot(path, token);
        if (snapshot.Generation != generation || snapshot.TestsId != testsId)
            throw new InvalidOperationException("The snapshot generation or test identity does not match the selected summary.");
        sortableTests? tests = null;
        var testsError = "";
        try { tests = FileInspection.loadPoolTests(path, snapshot, token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { testsError = $"Tested layouts unavailable: {error.GetBaseException().Message}"; }
        return new(snapshot, tests, testsError, token);
    }

    internal IReadOnlyList<GridNetworkMember> Pool(Guid id) => pools.GetValueOrDefault(id) ?? [];
    internal IReadOnlyList<GridNetworkMember> Bin(Guid? poolId, bool successful, int stage, int ce, IReadOnlySet<Guid>? region = null)
    {
        var rows = bins.GetValueOrDefault((successful, stage, ce)) ?? [];
        if (region is not null) return rows.Where(row => region.Contains(row.PoolId)).ToArray();
        return poolId is null ? rows : rows.Where(row => row.PoolId == poolId).ToArray();
    }
}
