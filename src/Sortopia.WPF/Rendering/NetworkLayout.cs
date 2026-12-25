using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering.AnimationSchemes;

namespace Sortopia.WPF.Rendering;

public sealed record StageBand(double Left, double Right)
{
    public bool IsInactive { get; init; }
    public bool IsMixed { get; init; }
}
public sealed record ComparatorPosition(int Index, int StageIndex, double X, int Low, int High);

/// <summary>Geometry only. Overlapping comparator spans receive separate columns, as in Archean.</summary>
public sealed class NetworkLayout
{
    public const double LeftMargin = 74; // Leave room for swapping tokens beside the channel labels.
    public const double TopMargin = 62;
    public const double ChannelSpacing = 28;
    public static double ChannelY(double channel) => TopMargin + channel * ChannelSpacing;

    public NetworkLayout(NetworkTrace trace, CeAnimationScheme? animationScheme = null)
        : this(trace.Network, trace.DisplayStageCount, animationScheme: animationScheme ?? CeSliderScheme.Instance,
            displayOrder: trace.DisplayOrder) { }
    public NetworkLayout(NetworkDefinition network) : this(network, NetworkTrace.PreviewStages(network)) { }

    public NetworkLayout(NetworkDefinition network, NetworkCheckResult? usage, int mode)
        : this(Filter(network, usage, mode), usage?.CeUses.Count == network.ComparatorCount ? usage : null) { }

    private NetworkLayout((NetworkDefinition Network, IReadOnlyList<int>? Indices) display, NetworkCheckResult? usage)
        : this(display.Network, NetworkTrace.PreviewStages(display.Network), display.Indices, usage: usage) { }

    private NetworkLayout(NetworkDefinition network, int stageCount, IReadOnlyList<int>? originalIndices = null,
        CeAnimationScheme? animationScheme = null, IReadOnlyList<DisplayCe>? displayOrder = null, NetworkCheckResult? usage = null)
    {
        TotalStages = network.StageCount;
        TotalComparators = network.ComparatorCount;
        var source = network.ToSorter();
        var bands = new List<StageBand>();
        var comparators = new List<ComparatorPosition>();
        displayOrder ??= network.DisplayOrder(stageCount);
        var frameX = new double[displayOrder.Count + 1];
        frameX[0] = LeftMargin - 18;
        double left = LeftMargin;
        var offset = 0;
        for (var stage = 0; stage < stageCount; stage++)
        {
            int column = 0, inactive = 0;
            var end = offset + network.StageLengths[stage];
            for (var index = offset; index < end; index++)
            {
                var slot = displayOrder[index];
                var ce = source.Ce(slot.Index);
                column = slot.Lane;
                var x = left + 16 + column * 12;
                var sourceIndex = originalIndices?[slot.Index] ?? slot.Index;
                if (usage?.IsInactiveCe(sourceIndex) == true) inactive++;
                comparators.Add(new ComparatorPosition(sourceIndex, stage, x, ce.LowChannel, ce.HighChannel));
                // Stay at a shared CE column until all its comparisons finish; never overshoot the next CE.
                frameX[index] = Math.Min(frameX[index], x);
                frameX[index + 1] = x + 6;
            }
            var right = left + 36 + column * 12;
            bands.Add(new StageBand(left, right)
            {
                IsInactive = inactive > 0 && inactive == end - offset,
                IsMixed = inactive > 0 && inactive < end - offset
            });
            offset = end;
            frameX[end] = right - 6;
            left = right;
        }
        var cutoff = left + 36;
        if (animationScheme is not null && comparators.Count > 0)
        {
            // Keep the selected swap paths clear of channel labels and inside the viewport extent.
            // Reserve space for every CE so changing the input does not move or resize the network.
            var minX = comparators.Min(ce => ce.X - animationScheme.HorizontalExcursion((ce.High - ce.Low) * ChannelSpacing));
            var maxX = comparators.Max(ce => ce.X + animationScheme.HorizontalExcursion((ce.High - ce.Low) * ChannelSpacing));
            var shift = Math.Max(0, 42 - minX);
            comparators = comparators.Select(ce => ce with { X = ce.X + shift }).ToList();
            bands = bands.Select(band => new StageBand(band.Left + shift, band.Right + shift)).ToList();
            for (var frame = 0; frame < frameX.Length; frame++) frameX[frame] += shift;
            cutoff = Math.Max(cutoff, maxX + 12) + shift;
        }
        Bands = bands.AsReadOnly();
        Comparators = comparators.AsReadOnly();
        FrameX = Array.AsReadOnly(frameX);
        CutoffX = cutoff;
        Width = CutoffX + (IsTruncated ? 310 : 0);
        Height = ChannelY(network.Width - 1) + 42;
    }

    private static (NetworkDefinition Network, IReadOnlyList<int>? Indices) Filter(NetworkDefinition network, NetworkCheckResult? usage, int mode)
    {
        if (usage is null || mode == 0 || usage.CeUses.Count != network.ComparatorCount)
            return (network, null);
        if (mode == 3)
        {
            var compact = new NetworkDefinition(network.Label, NetworkTransforms.CompactUsed(network, usage, includeBeyondPreview: false));
            // Repeated pairs retain their original occurrence order after compaction.
            var source = network.ToSorter();
            var queues = Enumerable.Range(0, network.ComparatorCount).Where(usage.IsUsedOrFixed).GroupBy(i =>
                {
                    var ce = source.Ce(i);
                    return (ce.LowChannel, ce.HighChannel);
                })
                .ToDictionary(g => g.Key, g => new Queue<int>(g));
            return (compact, compact.Comparators.Select(ce => queues[(ce.LowChannel, ce.HighChannel)].Dequeue()).ToArray());
        }
        var offset = 0;
        var indices = new List<int>();
        var stages = network.Sequence.Stages.Select(stage =>
        {
            var start = offset;
            var original = stage.Ces;
            offset += original.Length;
            var keepStage = mode == 1 && Enumerable.Range(start, original.Length).Any(usage.IsUsedOrFixed);
            var ces = original.Where((ce, i) =>
            {
                var keep = mode == 1 ? keepStage : usage.IsUsedOrFixed(start + i);
                if (keep) indices.Add(start + i);
                return keep;
            }).ToArray();
            return Sortopia.Sorting.Networks.stage.create(ces, network.Width);
        }).Where(stage => stage.Ces.Length > 0).ToArray();
        var filtered = new NetworkDefinition(network.Label, Sortopia.Sorting.Networks.stageSequence.create(stages, network.Width));
        return (filtered, indices);
    }

    public IReadOnlyList<StageBand> Bands { get; }
    public int TotalStages { get; }
    public int TotalComparators { get; }
    public bool IsTruncated => Bands.Count < TotalStages;
    public IReadOnlyList<ComparatorPosition> Comparators { get; }
    public IReadOnlyList<double> FrameX { get; }
    public double CutoffX { get; }
    public double Width { get; }
    public double Height { get; }
}
