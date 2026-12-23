using MessagePack;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Serialization;
using Sortopia.Evaluation.Sgd;

namespace Sortopia.GridHistory;

[GeneratedMessagePackResolver]
internal partial class GridHistoryResolver { }

// Machine-local MessagePack records. Bump the index version when these fields or
// the meaning of a derived statistic changes. No models or per-generation pool rows.
[MessagePackObject]
public sealed record GridIndexLayout(
    [property: Key(0)] sorterPoolLatticeDto? Lattice,
    [property: Key(1)] KeyValuePair<Guid, int>[] Indices);

[MessagePackObject]
public sealed record GridIndexHistogram(
    [property: Key(0)] int Pools,
    [property: Key(1)] int Missing,
    [property: Key(2)] long Members,
    [property: Key(3)] (int Stage, int Ce, long Count)[] Bins)
{
    internal static GridIndexHistogram Build(sgdPoolStatistics[] rows, bool successful, IReadOnlySet<Guid>? region = null)
    {
        var counts = new Dictionary<(int Stage, int Ce), long>();
        long members = 0;
        var pools = 0;
        var missing = 0;
        foreach (var row in rows)
        {
            if (region is not null && !region.Contains(row.PoolId)) continue;
            pools++;
            members += successful ? row.SuccessfulCount : row.MemberCount - row.SuccessfulCount;
            var bins = successful ? row.SuccessfulLengthHistogram : row.UnsuccessfulLengthHistogram;
            if (bins is null) { missing++; continue; }
            foreach (var bin in bins.Value)
            {
                var key = (bin.StageLength, bin.CeLength);
                counts[key] = checked(counts.GetValueOrDefault(key) + bin.Count);
            }
        }
        return new(pools, missing, members, missing != 0 ? [] :
            counts.Select(pair => (pair.Key.Stage, pair.Key.Ce, pair.Value)).ToArray());
    }
}

[MessagePackObject]
public sealed record GridIndexFrame(
    [property: Key(0)] int Generation,
    [property: Key(1)] GridIndexHistogram Successful,
    [property: Key(2)] GridIndexHistogram Unsuccessful,
    [property: Key(3)] double[] Bounds,
    [property: Key(4)] KeyValuePair<double, long>[][] Ranges)
{
    internal static GridIndexFrame Build(sgdPoolStatistics[] rows)
    {
        // Include recorded bins even if another pool has a missing histogram.
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        void Include(FSharpOption<sorterLengthHistogramBin[]>? bins)
        {
            if (bins is null) return;
            foreach (var bin in bins.Value)
            {
                minX = Math.Min(minX, bin.StageLength); maxX = Math.Max(maxX, bin.StageLength);
                minY = Math.Min(minY, bin.CeLength); maxY = Math.Max(maxY, bin.CeLength);
            }
        }
        foreach (var row in rows)
        {
            Include(row.SuccessfulLengthHistogram);
            Include(row.UnsuccessfulLengthHistogram);
        }
        var ranges = LatticeMetric.All.Select(metric =>
        {
            var counts = new Dictionary<double, long>();
            foreach (var row in rows)
                if (metric.Read(row) is { } value) counts[value] = counts.GetValueOrDefault(value) + 1;
            return counts.OrderBy(pair => pair.Key).ToArray();
        }).ToArray();
        return new(rows[0].Generation, GridIndexHistogram.Build(rows, true), GridIndexHistogram.Build(rows, false),
            maxX < 0 ? [] : [minX, minY, maxX - minX, maxY - minY], ranges);
    }
}

[MessagePackObject]
public sealed record GridIndexBatch(
    [property: Key(0)] Guid TestsId,
    [property: Key(1)] byte[] LayoutId,
    [property: Key(2)] long EstimatedBytes,
    [property: Key(3)] GridIndexFrame[] Frames,
    [property: Key(4)] (int Pool, int Successful, int Unsuccessful)[] Limits)
{
    internal static sgdPoolStatistics[][] GroupRows(sorterPoolSummarySet summary, CancellationToken token, sorterEvalMeasure? measure)
    {
        return summary.Rows.GroupBy(row => row.Generation).OrderBy(group => group.Key).Select(group =>
        {
            token.ThrowIfCancellationRequested();
            return measure is null ? group.ToArray() : group.Select(row => EvolutionReports.recoverSuccessfulScores(measure, row)).ToArray();
        }).ToArray();
    }

    internal static long RowBytes(sgdPoolStatistics row) =>
        320L + 48L * ((row.SuccessfulLengthHistogram?.Value.Length ?? 0) + (row.UnsuccessfulLengthHistogram?.Value.Length ?? 0));

    internal static GridIndexBatch Build(Guid testsId, sgdPoolStatistics[][] groups, CancellationToken token)
    {
        // -1 distinguishes an unrecorded histogram from an empty one.
        static int Maximum(FSharpOption<sorterLengthHistogramBin[]>? bins)
        {
            if (bins is null) return -1;
            var max = 0;
            foreach (var bin in bins.Value) max = Math.Max(max, bin.Count);
            return max;
        }
        var limits = new Dictionary<int, (int Successful, int Unsuccessful)>();
        long bytes = 0;
        var frames = new GridIndexFrame[groups.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            frames[i] = GridIndexFrame.Build(groups[i]);
            foreach (var row in groups[i])
            {
                bytes += RowBytes(row);
                var prior = limits.GetValueOrDefault(row.PoolIndex, (-1, -1));
                limits[row.PoolIndex] = (Math.Max(prior.Item1, Maximum(row.SuccessfulLengthHistogram)),
                    Math.Max(prior.Item2, Maximum(row.UnsuccessfulLengthHistogram)));
            }
        }
        return new(testsId, [], bytes, frames, limits.OrderBy(pair => pair.Key)
            .Select(pair => (pair.Key, pair.Value.Successful, pair.Value.Unsuccessful)).ToArray());
    }
}
