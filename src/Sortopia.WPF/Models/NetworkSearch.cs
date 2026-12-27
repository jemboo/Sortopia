using System.Windows;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;

namespace Sortopia.WPF.Models;

internal readonly record struct SorterScore(int Failures, int StageCount, int ComparatorCount)
{
    private int SizeCost => 10 * ComparatorCount + 11 * StageCount;
    internal Point Position => new(ComparatorCount, StageCount);
    internal bool Improves(SorterScore other) => Failures < other.Failures
        || (Failures == other.Failures && SizeCost < other.SizeCost);
}

// Mutate the family model, and score and display its tested, compacted network.
internal sealed record SearchCandidate(sorterModel Source, NetworkDefinition Network, NetworkCheckResult Usage)
{
    public NetworkDefinition Network { get; } = Network;
    internal sorterEncodingModel Model => Source.Encoding;
    internal NetworkDefinition RawNetwork { get; init; } = Network;
    internal NetworkCheckResult RawUsage { get; init; } = Usage;
    internal int? RequestedSamples => Usage.Exhaustive ? null : Usage.Tested;
    internal SorterFingerprint Fingerprint { get; } = SorterFingerprint.FromPacked(Network.Sequence);
    internal bool IsDuplicate { get; init; }
    internal SorterScore Score => new(Usage.Failed, Network.StageCount, Network.ComparatorCount);
    internal Point Position => Score.Position;
    internal bool Improves(SearchCandidate other) => Score.Improves(other.Score);

    internal SearchCandidate Retest(string label, int? samples, CancellationToken token, NetworkCheck inputs,
        Sortopia.Sorting.Networks.ce[]? prefix = null)
    {
        var model = prefix is null ? Source : SorterModel.withPrefix(prefix, Source);
        return NetworkSearch.Prepare(label, model, samples, token, inputs);
    }
}

internal static class NetworkSearch
{
    public static SearchCandidate Prepare(string label, sorterEncodingModel model, int? samples, CancellationToken token,
        NetworkCheck? inputs = null) => Prepare(label, sorterModel.allActive(model), samples, token, inputs);

    public static SearchCandidate Prepare(string label, sorterModel source, int? samples, CancellationToken token,
        NetworkCheck? inputs = null)
    {
        token.ThrowIfCancellationRequested();
        var allActive = source.Kind.Activation.IsAllActive;
        var prefix = source.Prefix;
        var tested = source.MakeSorter(null);
        inputs ??= new NetworkCheck(tested.ChannelCount, samples, useSimd: false, token);
        if (!inputs.Matches(tested.ChannelCount, samples))
            throw new ArgumentException("Prepared inputs must have the same width and requested sample coverage as the model.", nameof(inputs));
        var checkedSequence = inputs.Evaluate(tested, token, includeCounterexample: false);
        var raw = allActive ? NetworkDefinition.FromSorter(label, tested, prefix.Length)
            : new NetworkDefinition(label, RandomNetwork.modelStages(source));
        var check = allActive
            ? NetworkTransforms.PreserveUsage(tested.Ces, raw, checkedSequence, removeUnused: false, prefix.Length)!
            : ExpandUsage(source, raw, checkedSequence, prefix.Length);
        token.ThrowIfCancellationRequested();
        var used = NetworkTransforms.RemoveUnusedCes(raw, check);
        token.ThrowIfCancellationRequested();
        var compact = NetworkTransforms.Compact(used);
        token.ThrowIfCancellationRequested();
        var usage = NetworkTransforms.PreserveUsage(raw, compact, check, removeUnused: true)!;
        if (!allActive)
            check = check with { ActivationRule = source.MinPathCount is { } min ? $"MinPathCount {min.Value}"
                : source.Kind.Activation.IsBoundedInteger ? "Bounded integer" : "Probability" };
        return new(source, compact, usage) { RawNetwork = raw, RawUsage = check };
    }

    private static NetworkCheckResult ExpandUsage(sorterModel activated, NetworkDefinition raw,
        NetworkCheckResult evaluated, int prefixLength)
    {
        // Insert inactive markers in source order before remapping canonical stage order.
        // In particular, a repeated MSCE pair can be active in just one occurrence.
        var mask = activated.ActiveMask;
        var flags = activated.Ranking is { } ranked ? ranked.Value.Order.Select(i => mask[i]).ToArray() : mask;
        var expanded = new int[raw.ComparatorCount];
        var read = 0;
        var write = 0;
        for (; write < prefixLength; write++) expanded[write] = evaluated.CeUses[read++];
        for (var i = 0; i < flags.Length; i++)
        {
            var count = activated.Encoding.IsMsce ? 1 : raw.StageLengths[raw.StageCount - flags.Length + i];
            for (var j = 0; j < count; j++)
                expanded[write++] = flags[i] ? evaluated.CeUses[read++] : NetworkCheckResult.Inactive;
        }
        var original = activated.Ranking?.Value.MakeSorter(null) ?? SorterEncodingModel.makeSorter(null, activated.Encoding);
        return NetworkTransforms.PreserveUsage(original.Ces, raw,
            evaluated with { CeUses = Array.AsReadOnly(expanded) }, removeUnused: false, prefixLength)!;
    }

    public static async Task<SearchCandidate> NextGenerationAsync(SearchCandidate parent, sorterEncodingMutator mutator,
        int generation, int children, CancellationToken token, Func<SorterScore, int, Task>? childEvaluated = null,
        NetworkCheck? inputs = null, Func<SearchCandidate, int, Task>? candidateEvaluated = null,
        SgdDuplicateTracker? duplicates = null, double activatorMutationRate = 0, double rankerMutationRate = 0.01)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(children);
        var samples = parent.RequestedSamples;
        inputs ??= new NetworkCheck(parent.Network.Width, samples, useSimd: false, token);
        var activation = parent.Source.Kind.Activation;
        var modelMutator = activation.IsPathThreshold ? sorterModelMutator.inheritPaths(mutator)
            : activation.IsIndependentBoolean ? sorterModelMutator.independent(mutator, activatorMutationRate)
            : activation.IsBoundedInteger ? sorterModelMutator.bounded(mutator, activatorMutationRate)
            : sorterModelMutator.allActive(mutator);
        if (parent.Source.Kind.IsRanked)
            modelMutator = sorterModelMutator.withRanker(modelMutator, rankerMutationRate);
        var best = parent;
        for (var child = 0; child < children; child++)
        {
            token.ThrowIfCancellationRequested();
            var childIndex = child;
            var candidate = await Task.Run(() =>
            {
                var offspring = modelMutator.MakeSorterModelFromIndexAndMod(parent.Source, childIndex, generation);
                var prepared = Prepare(parent.Network.Label, offspring, samples, token, inputs);
                return duplicates is null ? prepared : prepared with { IsDuplicate = duplicates.Observe(prepared.Fingerprint) };
            }, token);
            token.ThrowIfCancellationRequested();
            if (candidate.Improves(best)) best = candidate;
            if (childEvaluated is not null) await childEvaluated(candidate.Score, child + 1);
            if (candidateEvaluated is not null) await candidateEvaluated(candidate, child + 1);
        }
        token.ThrowIfCancellationRequested();
        return best;
    }
}
