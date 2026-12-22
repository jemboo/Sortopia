using Sortopia.Sorting.Networks;
namespace Sortopia.WPF.Models;

internal readonly record struct DisplayCe(int Index, int Lane);

/// <summary>Shared immutable network geometry for catalog and generated networks.</summary>
public class NetworkDefinition
{
    private readonly sorter network;

    internal static NetworkDefinition FromSorter(string label, sorter sorter, int prefixLength = 0)
    {
        var ces = sorter.Ces;
        if (prefixLength < 0 || prefixLength > ces.Length) throw new ArgumentOutOfRangeException(nameof(prefixLength));
        var stages = new List<stage>();
        var current = new List<ce>();
        var occupied = new bool[sorter.ChannelCount];
        void Flush()
        {
            if (current.Count > 0) stages.Add(stage.create(current.ToArray(), sorter.ChannelCount));
            current.Clear();
            Array.Clear(occupied);
        }
        for (var i = 0; i < ces.Length; i++)
        {
            var comparator = ces[i];
            if (i == prefixLength || occupied[comparator.LowChannel] || occupied[comparator.HighChannel]) Flush();
            current.Add(comparator);
            occupied[comparator.LowChannel] = occupied[comparator.HighChannel] = true;
        }
        Flush();
        return new(label, stageSequence.create(stages.ToArray(), sorter.ChannelCount));
    }

    public NetworkDefinition(string label, stageSequence sequence)
    {
        Label = label;
        Sequence = sequence;
        var stages = sequence.Stages;
        network = sorter.create(Guid.NewGuid(), sequence.ChannelCount, stages.SelectMany(s => s.Ces).ToArray());
        StageLengths = Array.AsReadOnly(stages.Select(s => s.Ces.Length).ToArray());
    }
    public string Label { get; }
    public int Width => network.ChannelCount;
    public int StageCount => StageLengths.Count;
    public int ComparatorCount => network.ceLength;
    public IReadOnlyList<int> StageLengths { get; }
    public sorter ToSorter() => network;
    internal stageSequence Sequence { get; }
    internal ce[] Comparators => network.Ces;

    // Comparisons within a stage are independent. Keep original CE indices for
    // usage and hit testing while packing the displayed lanes from left to right.
    internal DisplayCe[] DisplayOrder(int stageCount)
    {
        var order = new DisplayCe[StageLengths.Take(stageCount).Sum()];
        var pending = new Dictionary<ce, int>();
        var occupied = new List<ce>();
        var crossingPairs = new List<(int First, int Second)>();
        bool Fits(ce candidate)
        {
            foreach (var other in occupied)
                if (candidate.LowChannel <= other.HighChannel && other.LowChannel <= candidate.HighChannel)
                    return false;
            return true;
        }

        var next = 0;
        void Place(int index, int lane)
        {
            var current = network.Ce(index);
            pending.Remove(current);
            occupied.Add(current);
            order[next++] = new(index, lane);
        }

        for (int stage = 0; stage < stageCount; stage++)
        {
            var start = next;
            var end = start + StageLengths[stage];
            pending.Clear();
            for (int i = start; i < end; i++) pending.Add(network.Ce(i), i);

            // Reserve each distinct crossing pair independently of the other CEs.
            crossingPairs.Clear();
            for (var i = start; i < end; i++)
            {
                var current = network.Ce(i);
                var mirror = Ce.reflect(Width, current);
                if (current.HighChannel < mirror.LowChannel ||
                    !pending.TryGetValue(mirror, out var partner) || i >= partner) continue;
                crossingPairs.Add((i, partner));
                pending.Remove(current);
                pending.Remove(mirror);
            }

            var lane = 0;
            for (; pending.Count > 0; lane++)
            {
                occupied.Clear();
                // Try each disjoint pair once, from its lower-numbered half.
                for (int i = start; i < end; i++)
                {
                    var current = network.Ce(i);
                    if (current.HighChannel >= Width / 2 || !pending.ContainsKey(current)) continue;
                    var mirror = Ce.reflect(Width, current);
                    if (!pending.TryGetValue(mirror, out var partner) || !Fits(current) || !Fits(mirror)) continue;
                    Place(i, lane);
                    Place(partner, lane);
                }

                // A blocked CE need not close the lane. Later spans can still fit.
                for (int i = start; i < end; i++)
                {
                    var current = network.Ce(i);
                    if (pending.ContainsKey(current) && Fits(current)) Place(i, lane);
                }
            }

            // These lanes are exclusive even when another span would fit.
            foreach (var (first, second) in crossingPairs)
            {
                order[next++] = new(first, lane++);
                order[next++] = new(second, lane++);
            }
        }
        return order;
    }
}
