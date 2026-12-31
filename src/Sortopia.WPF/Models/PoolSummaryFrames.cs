using System.Collections.Immutable;
using System.Windows;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.GridHistory;

namespace Sortopia.WPF.Models;

internal sealed record PoolHistogramFrame(EvolutionVisits Visits, int PoolCount, int MissingPools, long Members);

internal interface IPoolFrameNavigation
{
    bool IsSeeking { get; }
    bool CanAdvance { get; }
    bool RequestFrame(int index);
    void PlaybackFrameReady();
}

internal sealed class PoolMetricRange
{
    private readonly ImmutableSortedDictionary<double, long> counts;
    internal ImmutableSortedDictionary<double, long> Counts => counts;
    internal long SampleCount { get; }
    internal KeyValuePair<double, long>[] ToCounts() => counts.ToArray();
    internal static PoolMetricRange FromCounts(KeyValuePair<double, long>[] values) => new(values.ToImmutableSortedDictionary());
    private PoolMetricRange(ImmutableSortedDictionary<double, long> counts)
    {
        this.counts = counts;
        HasValues = counts.Count > 0;
        if (!HasValues) return;
        Minimum = counts.First().Key; Maximum = counts.Last().Key;
        SampleCount = counts.Values.Sum();
        var rank = (SampleCount + 1) / 2;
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

// One independently readable summary file. Only the window of resident pages owns pool rows.
internal sealed class PoolRowPage(long estimatedBytes, Func<CancellationToken, sgdPoolStatistics[][]> read)
{
    internal PoolRowPage(sgdPoolStatistics[][] rows, Func<CancellationToken, sgdPoolStatistics[][]> read)
        : this(rows.Sum(frame => frame.Sum(GridIndexBatch.RowBytes)), read)
        => Resident = rows;
    internal volatile sgdPoolStatistics[][]? Resident;
    internal sgdPoolStatistics[][] Read(CancellationToken token) => Resident ?? read(token);
    internal long EstimatedBytes { get; } = estimatedBytes;
}

/// <summary>Frame indexes and aggregates survive eviction of the underlying pool samples.</summary>
internal sealed class PoolSummaryFrame
{
    private readonly sgdPoolStatistics[]? inline;
    private readonly int offset;
    internal PoolRowPage? Page { get; }
    internal PoolSummaryFrame(GridIndexFrame frame, PoolRowPage? page, int offset, sgdPoolStatistics[]? rows)
    {
        Generation = frame.Generation; Page = page; this.offset = offset;
        if (page is null) inline = rows;
        Successful = Histogram(frame.Successful); Unsuccessful = Histogram(frame.Unsuccessful);
        Bounds = frame.Bounds.Length == 0 ? Rect.Empty : new Rect(frame.Bounds[0], frame.Bounds[1], frame.Bounds[2], frame.Bounds[3]);
        Ranges = frame.Ranges.Select(PoolMetricRange.FromCounts).ToArray();
    }
    internal int Generation { get; }
    internal sgdPoolStatistics[] Rows => inline ?? Page!.Resident?[offset]
        ?? throw new InvalidOperationException("The requested generation has not finished loading.");
    internal sgdPoolStatistics[] ReadRows(CancellationToken token) => inline ?? Page!.Read(token)[offset];
    internal PoolHistogramFrame Successful { get; }
    internal PoolHistogramFrame Unsuccessful { get; }
    internal Rect Bounds { get; }
    internal PoolMetricRange[] Ranges { get; }
    internal PoolHistogramFrame Select(int? pool, bool successful, IReadOnlySet<Guid>? region = null) =>
        pool is null && region is null ? successful ? Successful : Unsuccessful
            : Histogram(GridIndexHistogram.Build(PoolRows(pool), successful, region));
    private sgdPoolStatistics[] PoolRows(int? pool)
    {
        // A binding can change selection during unload or before the return read completes.
        if (Page is { Resident: null }) return [];
        return pool is null ? Rows : Find(pool.Value) is { } row ? [row] : [];
    }

    // Only scan the displayed frame on selection, without indexing every bin in the history.
    internal IReadOnlySet<Guid> PoolsInBin(int? pool, bool successful, Point position, IReadOnlySet<Guid>? region = null)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in PoolRows(pool))
        {
            if (region is not null && !region.Contains(row.PoolId)) continue;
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
        var rows = Rows;
        var lower = 0; var upper = rows.Length - 1;
        while (lower <= upper)
        {
            var middle = lower + (upper - lower) / 2;
            var row = rows[middle];
            if (row.PoolIndex == index) return row;
            if (row.PoolIndex < index) lower = middle + 1; else upper = middle - 1;
        }
        return null;
    }
    private static PoolHistogramFrame Histogram(GridIndexHistogram frame) =>
        new(EvolutionVisits.FromCounts(frame.Bins.Select(bin =>
            KeyValuePair.Create(new Point(bin.Stage, bin.Ce), bin.Count))), frame.Pools, frame.Missing, frame.Members);
}

internal sealed class PoolSummaryFrames
{
    // -1 distinguishes a missing histogram from a recorded, empty population.
    private readonly record struct Frequencies(int Pool, int Successful, int Unsuccessful)
    {
        internal Frequencies Add(Frequencies value) =>
            new(Pool, Math.Max(Successful, value.Successful), Math.Max(Unsuccessful, value.Unsuccessful));
    }
    private readonly Frequencies[] frequencies;
    private PoolSummaryFrames(Guid testsId, FSharpOption<sorterPoolLattice>? lattice, PoolSummaryFrame[] frames,
        IReadOnlyDictionary<Guid, int> indices, Frequencies[] frequencies, PoolMetricRange[]? ranges = null)
    {
        this.frequencies = frequencies;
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
    internal (int First, int Last) Endpoints => (Generations[0], Generations[^1]);

    // The index retains the metric distributions even when the pool rows have been evicted.
    internal PoolSummaryFrame LastMetricFrame(int index) =>
        Frames.LastOrDefault(frame => frame.Ranges[index].HasValues) ?? Frames[^1];

    // Look inward only if neither endpoint has data for the chosen histogram population.
    private (PoolSummaryFrame First, PoolSummaryFrame Last) ScaleFrames(Func<PoolSummaryFrame, bool> hasData)
    {
        var first = Frames[0];
        var last = Frames[^1];
        if (Frames.Length <= 2 || hasData(first) || hasData(last)) return (first, last);
        return (Frames.FirstOrDefault(hasData) ?? first, Frames.LastOrDefault(hasData) ?? last);
    }

    internal (Rect Bounds, PoolMetricRange Counts) EndpointHistogram(bool successful)
    {
        PoolHistogramFrame AllPools(PoolSummaryFrame frame) => frame.Select(null, successful);
        // Incomplete older summaries still index the coordinates of the recorded pools.
        Rect AxisBounds(PoolSummaryFrame frame) => AllPools(frame) is { MissingPools: 0 } histogram
            ? histogram.Visits.Bounds : frame.Bounds;

        var (first, last) = ScaleFrames(frame => !AllPools(frame).Visits.Counts.IsEmpty);
        var bounds = Rect.Union(AxisBounds(first), AxisBounds(last));
        // Count each occupied square once per snapshot, without adding matching bins together.
        var counts = AllPools(first).Visits.Counts.Values;
        if (first != last) counts = counts.Concat(AllPools(last).Visits.Counts.Values);
        return (bounds, PoolMetricRange.Read(counts.Select(count => (double?)count)));
    }

    internal long FrequencyLimit(int? pool, bool successful)
    {
        if (pool is null) return Frames.Select(frame => successful ? frame.Successful : frame.Unsuccessful)
            .Where(h => h.MissingPools == 0 && h.PoolCount > 0).Select(h => h.Visits.Maximum).DefaultIfEmpty(-1).Max();
        var index = Array.BinarySearch(frequencies, new Frequencies(pool.Value, 0, 0), ByPool);
        return index < 0 ? -1 : successful ? frequencies[index].Successful : frequencies[index].Unsuccessful;
    }
    private static readonly IComparer<Frequencies> ByPool = Comparer<Frequencies>.Create((a, b) => a.Pool.CompareTo(b.Pool));
    private static Frequencies[] CombineLimits(Frequencies[] first, Frequencies[] second)
    {
        if (ReferenceEquals(first, second)) return first;
        var merged = new List<Frequencies>(Math.Max(first.Length, second.Length));
        int i = 0, j = 0;
        while (i < first.Length || j < second.Length)
        {
            if (j == second.Length || i < first.Length && first[i].Pool < second[j].Pool) merged.Add(first[i++]);
            else if (i == first.Length || first[i].Pool > second[j].Pool) merged.Add(second[j++]);
            else merged.Add(first[i++].Add(second[j++]));
        }
        return merged.ToArray();
    }

    internal static PoolSummaryFrames Create(sorterPoolSummarySet summary, CancellationToken token = default)
    {
        SorterPoolSummarySet.validate(summary);
        return FromValidated(summary, token);
    }
    internal static PoolSummaryFrames FromValidated(sorterPoolSummarySet summary, CancellationToken token,
        sorterEvalMeasure? measure = null, Func<CancellationToken, sgdPoolStatistics[][]>? reload = null)
    {
        var rows = GridIndexBatch.GroupRows(summary, token, measure);
        return FromIndex(GridIndexEntry.Build(summary, rows, token, null, null), token, reload, rows);
    }

    internal static PoolSummaryFrames FromIndex(GridIndexEntry entry, CancellationToken token,
        Func<CancellationToken, sgdPoolStatistics[][]>? reload, sgdPoolStatistics[][]? rows, PoolSummaryFrames? previous = null)
    {
        var batch = entry.Batch;
        var page = reload is null ? null : new PoolRowPage(batch.EstimatedBytes, reload) { Resident = rows };
        var frames = batch.Frames.Select((frame, index) =>
        {
            token.ThrowIfCancellationRequested();
            return new PoolSummaryFrame(frame, page, index, rows?[index]);
        }).ToArray();
        var limits = batch.Limits.Select(limit => new Frequencies(limit.Pool, limit.Successful, limit.Unsuccessful)).ToArray();
        if (previous is not null && previous.frequencies.AsSpan().SequenceEqual(limits)) limits = previous.frequencies;
        return new(batch.TestsId, entry.Lattice, frames, entry.Indices, limits);
    }

    internal static PoolSummaryFrames Merge(PoolSummaryFrames? previous, PoolSummaryFrames next, CancellationToken token)
    {
        if (previous is null) return next;
        if (previous.TestsId != next.TestsId) throw new InvalidOperationException("Summary batches have different test identities.");
        if (previous.Lattice is not null && next.Lattice is not null && !ReferenceEquals(previous.Lattice, next.Lattice) && !previous.Lattice.Equals(next.Lattice))
            throw new InvalidOperationException("Summary batches have different lattice layouts.");
        if ((previous.Lattice is null) != (next.Lattice is null))
        {
            var layout = (previous.Lattice ?? next.Lattice)!.Value;
            var unpositioned = previous.Lattice is null ? previous : next;
            if (unpositioned.Indices.Keys.Any(id => !layout.Positions.ContainsKey(id)))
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
                var (merged, addedRows) = MergeRows(existing, frame, token);
                if (addedRows.Count != 0)
                {
                    var page = existing.Page is null && frame.Page is null ? null :
                        new PoolRowPage([merged], ct => [MergeRows(existing, frame, ct).Rows]);
                    frames[frame.Generation] = new(GridIndexFrame.Build(merged), page, 0, merged);
                    additions.Add(PoolMetricRange.ForPools(addedRows));
                }
            }
        }
        var indices = previous.Indices;
        if (!ReferenceEquals(indices, next.Indices))
        {
            var combined = previous.Indices.ToDictionary();
            foreach (var (id, index) in next.Indices) combined[id] = index;
            indices = combined;
        }
        // Merge only new samples' counts; do not rescan or sort the previously loaded history.
        var ranges = additions.Count == 0 ? previous.Ranges : Enumerable.Range(0, LatticeMetric.All.Count)
            .Select(index => PoolMetricRange.Combine(new[] { previous.Ranges[index] }.Concat(additions.Select(range => range[index])))).ToArray();
        return new(previous.TestsId, previous.Lattice ?? next.Lattice, frames.Values.OrderBy(frame => frame.Generation).ToArray(), indices,
            CombineLimits(previous.frequencies, next.frequencies), ranges);
    }

    private static (sgdPoolStatistics[] Rows, List<sgdPoolStatistics> Added) MergeRows(PoolSummaryFrame first, PoolSummaryFrame second, CancellationToken token)
    {
        var existing = first.ReadRows(token);
        var rows = existing.ToDictionary(row => row.PoolIndex);
        var added = new List<sgdPoolStatistics>();
        foreach (var row in second.ReadRows(token))
        {
            if (rows.TryGetValue(row.PoolIndex, out var saved) && !saved.Equals(row))
                throw new InvalidOperationException("Overlapping summary batches contain conflicting samples.");
            if (saved is null) added.Add(row);
            rows[row.PoolIndex] = row;
        }
        if (added.Count == 0) return (existing, added);
        if (rows.Values.Select(row => row.PoolId).Distinct().Count() != rows.Count)
            throw new InvalidOperationException("A pool can have only one sample per generation.");
        return (rows.Values.OrderBy(row => row.PoolIndex).ToArray(), added);
    }
}
