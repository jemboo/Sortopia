using System.Windows;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;

namespace Sortopia.WPF.Models;

internal sealed record PoolHistogramFrame(EvolutionVisits Visits, int PoolCount, int MissingPools, long Members);
internal readonly record struct PoolMetricRange(double Minimum, double Maximum, bool Integer, bool HasValues, bool WholeNumbers = true)
{
    internal static PoolMetricRange Read(IEnumerable<double> values)
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        var integer = true;
        var wholeNumbers = true;
        foreach (var value in values)
        {
            minimum = Math.Min(minimum, value); maximum = Math.Max(maximum, value);
            integer &= value == Math.Truncate(value) && Math.Abs(value) <= 9007199254740979d;
            wholeNumbers &= value == Math.Truncate(value);
        }
        return double.IsPositiveInfinity(minimum) ? new(0, 0, true, false) : new(minimum, maximum, integer, true, wholeNumbers);
    }
    internal static PoolMetricRange Combine(IEnumerable<PoolMetricRange> ranges)
    {
        var values = ranges.Where(range => range.HasValues).ToArray();
        return values.Length == 0 ? new(0, 0, true, false)
            : new(values.Min(range => range.Minimum), values.Max(range => range.Maximum), values.All(range => range.Integer), true, values.All(range => range.WholeNumbers));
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
        Ranges = PoolSummaryFrames.MetricValues.Select(read => PoolMetricRange.Read(rows.Where(row => row.MemberCount > 0).Select(read))).ToArray();
    }
    internal int Generation { get; }
    internal sgdPoolStatistics[] Rows { get; }
    internal PoolHistogramFrame Successful { get; }
    internal PoolHistogramFrame Unsuccessful { get; }
    internal Rect Bounds { get; }
    internal PoolMetricRange[] Ranges { get; }
    internal PoolHistogramFrame Select(int? pool, bool successful) => pool is null ? successful ? Successful : Unsuccessful
        : Histogram(Find(pool.Value) is { } row ? [row] : [], successful);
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
    internal static readonly Func<sgdPoolStatistics, double>[] MetricValues = [
        row => row.MinimumCeLength, row => row.MeanCeLength, row => row.MinimumStageLength,
        row => row.MeanStageLength, row => row.MinimumScore, row => row.MeanScore];
    private PoolSummaryFrames(Guid testsId, FSharpOption<sorterPoolLattice>? lattice, PoolSummaryFrame[] frames, IReadOnlyDictionary<Guid, int> indices)
    {
        TestsId = testsId; Lattice = lattice; Frames = frames; Indices = indices;
        Generations = frames.Select(frame => frame.Generation).ToArray();
        var bounds = Rect.Empty;
        foreach (var frame in frames) if (!frame.Bounds.IsEmpty) bounds.Union(frame.Bounds);
        Bounds = bounds;
        Ranges = Enumerable.Range(0, MetricValues.Length).Select(index => PoolMetricRange.Combine(frames.Select(frame => frame.Ranges[index]))).ToArray();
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
    internal static PoolSummaryFrames FromValidated(sorterPoolSummarySet summary, CancellationToken token)
    {
        var frames = summary.Rows.GroupBy(row => row.Generation).OrderBy(group => group.Key).Select(group =>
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
        foreach (var frame in next.Frames)
        {
            token.ThrowIfCancellationRequested();
            if (!frames.TryGetValue(frame.Generation, out var existing)) frames.Add(frame.Generation, frame);
            else
            {
                var rows = existing.Rows.ToDictionary(row => row.PoolIndex);
                foreach (var row in frame.Rows)
                {
                    if (rows.TryGetValue(row.PoolIndex, out var saved) && !saved.Equals(row))
                        throw new InvalidOperationException("Overlapping summary batches contain conflicting samples.");
                    rows[row.PoolIndex] = row;
                }
                if (rows.Count != existing.Rows.Length)
                {
                    if (rows.Values.Select(row => row.PoolId).Distinct().Count() != rows.Count)
                        throw new InvalidOperationException("A pool can have only one sample per generation.");
                    frames[frame.Generation] = new(frame.Generation, rows.Values.OrderBy(row => row.PoolIndex).ToArray());
                }
            }
        }
        var indices = previous.Indices.ToDictionary();
        foreach (var (id, index) in next.Indices) indices[id] = index;
        return new(previous.TestsId, previous.Lattice ?? next.Lattice, frames.Values.OrderBy(frame => frame.Generation).ToArray(), indices);
    }
}
