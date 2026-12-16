using System.Collections.Immutable;
using System.Windows;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;

namespace Sortopia.WPF.Models;

internal sealed record PoolHistogramFrame(EvolutionVisits Visits, int PoolCount, int MissingPools, long Members);
internal sealed class PoolMetricRange
{
    private readonly ImmutableSortedDictionary<double, long> counts;
    private PoolMetricRange(ImmutableSortedDictionary<double, long> counts)
    {
        this.counts = counts;
        HasValues = counts.Count > 0;
        if (!HasValues) return;
        Minimum = counts.First().Key; Maximum = counts.Last().Key;
        var rank = (counts.Values.Sum() + 1) / 2;
        long cumulative = 0;
        foreach (var (value, count) in counts)
        {
            WholeNumbers &= value == Math.Truncate(value);
            Integer &= value == Math.Truncate(value) && Math.Abs(value) <= 9007199254740979d;
            if (cumulative < rank) LowerHalfMaximum = value;
            cumulative += count;
        }
        // A tied lower half has no span. Use the smallest observed nonzero span instead.
        CycleMaximum = LowerHalfMaximum > Minimum ? LowerHalfMaximum : counts.Count > 1 ? counts.Skip(1).First().Key : Minimum;
    }
    internal double Minimum { get; }
    internal double Maximum { get; }
    internal IEnumerable<double> DistinctValues => counts.Keys;
    internal double LowerHalfMaximum { get; }
    internal double CycleMaximum { get; }
    internal bool HasValues { get; }
    internal bool Integer { get; } = true;
    internal bool WholeNumbers { get; } = true;

    internal static PoolMetricRange Read(IEnumerable<double?> values)
    {
        var counts = new Dictionary<double, long>();
        foreach (var sample in values)
            if (sample is { } value) counts[value] = counts.GetValueOrDefault(value) + 1;
        return new(counts.ToImmutableSortedDictionary());
    }
    internal static PoolMetricRange[] ForPools(IEnumerable<sgdPoolStatistics> rows) =>
        LatticeMetric.All.Select(metric => Read(rows.Select(metric.Read))).ToArray();
    internal static PoolMetricRange Combine(IEnumerable<PoolMetricRange> ranges)
    {
        var values = ranges.Where(range => range.HasValues).ToArray();
        if (values.Length == 1) return values[0];
        var counts = values.Length == 0 ? ImmutableSortedDictionary.CreateBuilder<double, long>() : values[0].counts.ToBuilder();
        foreach (var range in values.Skip(1))
            foreach (var (value, count) in range.counts) counts[value] = counts.GetValueOrDefault(value) + count;
        return new(counts.ToImmutable());
    }
}

/// <summary>Immutable frame indexes and aggregates prepared off the UI thread, once per loaded file.</summary>
internal sealed class PoolSummaryFrame
{
    internal PoolSummaryFrame(int generation, sgdPoolStatistics[] rows)
    {
        Generation = generation; Rows = rows;
        Successful = Histogram(rows, true); Unsuccessful = Histogram(rows, false);
        var bounds = Rect.Empty;
        foreach (var row in rows)
            foreach (var bins in new[] { row.SuccessfulLengthHistogram, row.UnsuccessfulLengthHistogram })
                if (bins is not null)
                    foreach (var bin in bins.Value) bounds.Union(new Point(bin.StageLength, bin.CeLength));
        Bounds = bounds;
        Ranges = PoolMetricRange.ForPools(rows);
    }
    internal int Generation { get; }
    internal sgdPoolStatistics[] Rows { get; }
    internal PoolHistogramFrame Successful { get; }
    internal PoolHistogramFrame Unsuccessful { get; }
    internal Rect Bounds { get; }
    internal PoolMetricRange[] Ranges { get; }
    internal PoolHistogramFrame Select(int? pool, bool successful) => pool is null ? successful ? Successful : Unsuccessful
        : Histogram(PoolRows(pool), successful);
    private sgdPoolStatistics[] PoolRows(int? pool) => pool is null ? Rows : Find(pool.Value) is { } row ? [row] : [];

    // Only scan the displayed frame on selection, without indexing every bin in the history.
    internal IReadOnlySet<Guid> PoolsInBin(int? pool, bool successful, Point position)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in PoolRows(pool))
        {
            var bins = successful ? row.SuccessfulLengthHistogram : row.UnsuccessfulLengthHistogram;
            if (bins is null) continue;
            foreach (var bin in bins.Value)
            {
                if (bin.StageLength != position.X || bin.CeLength != position.Y) continue;
                ids.Add(row.PoolId);
                break;
            }
        }
        return ids;
    }

    private sgdPoolStatistics? Find(int index)
    {
        // Rows are already ordered by pool index. Avoid another dictionary per saved generation.
        var lower = 0; var upper = Rows.Length - 1;
        while (lower <= upper)
        {
            var middle = lower + (upper - lower) / 2;
            var row = Rows[middle];
            if (row.PoolIndex == index) return row;
            if (row.PoolIndex < index) lower = middle + 1; else upper = middle - 1;
        }
        return null;
    }
    private static PoolHistogramFrame Histogram(sgdPoolStatistics[] rows, bool successful)
    {
        var histograms = rows.Select(row => successful ? row.SuccessfulLengthHistogram : row.UnsuccessfulLengthHistogram).ToArray();
        var missing = histograms.Count(histogram => histogram is null);
        var visits = missing > 0 ? EvolutionVisits.Empty : EvolutionVisits.FromCounts(histograms.SelectMany(histogram => histogram!.Value)
            .Select(bin => KeyValuePair.Create(new Point(bin.StageLength, bin.CeLength), (long)bin.Count)));
        return new(visits, rows.Length, missing, rows.Sum(row => (long)(successful ? row.SuccessfulCount : row.MemberCount - row.SuccessfulCount)));
    }
}

internal sealed class PoolSummaryFrames
{
    private PoolSummaryFrames(Guid testsId, FSharpOption<sorterPoolLattice>? lattice, PoolSummaryFrame[] frames, IReadOnlyDictionary<Guid, int> indices, PoolMetricRange[]? ranges = null)
    {
        TestsId = testsId; Lattice = lattice; Frames = frames; Indices = indices;
        Generations = frames.Select(frame => frame.Generation).ToArray();
        var bounds = Rect.Empty;
        foreach (var frame in frames) if (!frame.Bounds.IsEmpty) bounds.Union(frame.Bounds);
        Bounds = bounds;
        Ranges = ranges ?? Enumerable.Range(0, LatticeMetric.All.Count).Select(index => PoolMetricRange.Combine(frames.Select(frame => frame.Ranges[index]))).ToArray();
    }
    internal Guid TestsId { get; }
    internal FSharpOption<sorterPoolLattice>? Lattice { get; }
    internal PoolSummaryFrame[] Frames { get; }
    internal int[] Generations { get; }
    internal IReadOnlyDictionary<Guid, int> Indices { get; }
    internal Rect Bounds { get; }
    internal PoolMetricRange[] Ranges { get; }

    internal static PoolSummaryFrames Create(sorterPoolSummarySet summary, CancellationToken token = default)
    {
        SorterPoolSummarySet.validate(summary);
        return FromValidated(summary, token);
    }
    internal static PoolSummaryFrames FromValidated(sorterPoolSummarySet summary, CancellationToken token, sorterEvalMeasure? measure = null)
    {
        var frames = summary.Rows.GroupBy(row => row.Generation, row =>
            measure is null ? row : EvolutionReports.recoverSuccessfulScores(measure, row))
            .OrderBy(group => group.Key).Select(group =>
        {
            token.ThrowIfCancellationRequested();
            return new PoolSummaryFrame(group.Key, group.ToArray());
        }).ToArray();
        return new(summary.TestsId, summary.Lattice, frames, summary.Rows.DistinctBy(row => row.PoolId).ToDictionary(row => row.PoolId, row => row.PoolIndex));
    }

    internal static PoolSummaryFrames Merge(PoolSummaryFrames? previous, PoolSummaryFrames next, CancellationToken token)
    {
        if (previous is null) return next;
        if (previous.TestsId != next.TestsId) throw new InvalidOperationException("Summary batches have different test identities.");
        if (previous.Lattice is not null && next.Lattice is not null && !previous.Lattice.Equals(next.Lattice))
            throw new InvalidOperationException("Summary batches have different lattice layouts.");
        if ((previous.Lattice is null) != (next.Lattice is null))
        {
            var layout = (previous.Lattice ?? next.Lattice)!.Value;
            var unpositioned = previous.Lattice is null ? previous : next;
            if (unpositioned.Frames.SelectMany(frame => frame.Rows).Any(row => !layout.Positions.ContainsKey(row.PoolId)))
                throw new InvalidOperationException("Every sampled pool must have a lattice position.");
        }
        var frames = previous.Frames.ToDictionary(frame => frame.Generation);
        var additions = new List<PoolMetricRange[]>();
        foreach (var frame in next.Frames)
        {
            token.ThrowIfCancellationRequested();
            if (!frames.TryGetValue(frame.Generation, out var existing)) { frames.Add(frame.Generation, frame); additions.Add(frame.Ranges); }
            else
            {
                var rows = existing.Rows.ToDictionary(row => row.PoolIndex);
                var addedRows = new List<sgdPoolStatistics>();
                foreach (var row in frame.Rows)
                {
                    if (rows.TryGetValue(row.PoolIndex, out var saved) && !saved.Equals(row))
                        throw new InvalidOperationException("Overlapping summary batches contain conflicting samples.");
                    if (saved is null) addedRows.Add(row);
                    rows[row.PoolIndex] = row;
                }
                if (rows.Count != existing.Rows.Length)
                {
                    if (rows.Values.Select(row => row.PoolId).Distinct().Count() != rows.Count)
                        throw new InvalidOperationException("A pool can have only one sample per generation.");
                    frames[frame.Generation] = new(frame.Generation, rows.Values.OrderBy(row => row.PoolIndex).ToArray());
                    additions.Add(PoolMetricRange.ForPools(addedRows));
                }
            }
        }
        var indices = previous.Indices.ToDictionary();
        foreach (var (id, index) in next.Indices) indices[id] = index;
        // Merge only new samples' counts; do not rescan or sort the previously loaded history.
        var ranges = additions.Count == 0 ? previous.Ranges : Enumerable.Range(0, LatticeMetric.All.Count)
            .Select(index => PoolMetricRange.Combine(new[] { previous.Ranges[index] }.Concat(additions.Select(range => range[index])))).ToArray();
        return new(previous.TestsId, previous.Lattice ?? next.Lattice, frames.Values.OrderBy(frame => frame.Generation).ToArray(), indices, ranges);
    }
}
