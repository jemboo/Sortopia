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
internal sealed record SearchCandidate(simpleSorterModel Model, NetworkDefinition Network, NetworkCheckResult Usage)
{
    public NetworkDefinition Network { get; } = Network;
    internal simpleSorterModelS? ActivatedModel { get; init; }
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
        var model = prefix is null ? Model : SimpleSorterModel.withPrefix(prefix, Model);
        if (ActivatedModel is not { } activated) return NetworkSearch.Prepare(label, model, samples, token, inputs);
        if (prefix is not null)
            activated = activated.MinPathCount is { } min
                ? simpleSorterModelS.createWithMinPathCount(model, min.Value)
                : simpleSorterModelS.create(model, activated.Activators);
        return NetworkSearch.Prepare(label, activated, samples, token, inputs);
    }
}

internal static class NetworkSearch
{
    public static SearchCandidate Prepare(string label, simpleSorterModel model, int? samples, CancellationToken token,
        NetworkCheck? inputs = null) => PrepareCore(label, model, null, samples, token, inputs);

    public static SearchCandidate Prepare(string label, simpleSorterModelS activated, int? samples, CancellationToken token,
        NetworkCheck? inputs = null) => PrepareCore(label, activated.Model, activated, samples, token, inputs);

    private static SearchCandidate PrepareCore(string label, simpleSorterModel model, simpleSorterModelS? activated,
        int? samples, CancellationToken token, NetworkCheck? inputs)
    {
        token.ThrowIfCancellationRequested();
        var prefix = SimpleSorterModel.getPrefix(model);
        var tested = activated is null ? SimpleSorterModel.makeSorter(null, model) : activated.MakeSorter(null);
        inputs ??= new NetworkCheck(tested.ChannelCount, samples, useSimd: false, token);
        if (!inputs.Matches(tested.ChannelCount, samples))
            throw new ArgumentException("Prepared inputs must have the same width and requested sample coverage as the model.", nameof(inputs));
        var checkedSequence = inputs.Evaluate(tested, token, includeCounterexample: false);
        var raw = activated is null ? NetworkDefinition.FromSorter(label, tested, prefix.Length)
            : new NetworkDefinition(label, RandomNetwork.toStages(model));
        var check = activated is null
            ? NetworkTransforms.PreserveUsage(tested.Ces, raw, checkedSequence, removeUnused: false, prefix.Length)!
            : ExpandUsage(activated, raw, checkedSequence, prefix.Length);
        token.ThrowIfCancellationRequested();
        var used = NetworkTransforms.RemoveUnusedCes(raw, check);
        token.ThrowIfCancellationRequested();
        var compact = NetworkTransforms.Compact(used);
        token.ThrowIfCancellationRequested();
        var usage = NetworkTransforms.PreserveUsage(raw, compact, check, removeUnused: true)!;
        if (activated is not null)
            check = check with { ActivationRule = activated.MinPathCount is { } min ? $"MinPathCount {min.Value}" : "Probability" };
        return new(model, compact, usage) { ActivatedModel = activated, RawNetwork = raw, RawUsage = check };
    }

    private static NetworkCheckResult ExpandUsage(simpleSorterModelS activated, NetworkDefinition raw,
        NetworkCheckResult evaluated, int prefixLength)
    {
        // Insert inactive markers in source order before remapping canonical stage order.
        // In particular, a repeated MSCE pair can be active in just one occurrence.
        var flags = activated.Activators;
        var expanded = new int[raw.ComparatorCount];
        var read = 0;
        var write = 0;
        for (; write < prefixLength; write++) expanded[write] = evaluated.CeUses[read++];
        for (var i = 0; i < flags.Length; i++)
        {
            var count = activated.Model.IsMsce ? 1 : raw.StageLengths[raw.StageCount - flags.Length + i];
            for (var j = 0; j < count; j++)
                expanded[write++] = flags[i] ? evaluated.CeUses[read++] : NetworkCheckResult.Inactive;
        }
        var original = SimpleSorterModel.makeSorter(null, activated.Model);
        return NetworkTransforms.PreserveUsage(original.Ces, raw,
            evaluated with { CeUses = Array.AsReadOnly(expanded) }, removeUnused: false, prefixLength)!;
    }

    public static async Task<SearchCandidate> NextGenerationAsync(SearchCandidate parent, simpleSorterModelMutator mutator,
        int generation, int children, CancellationToken token, Func<SorterScore, int, Task>? childEvaluated = null,
        NetworkCheck? inputs = null, Func<SearchCandidate, int, Task>? candidateEvaluated = null,
        SgdDuplicateTracker? duplicates = null, double activatorMutationRate = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(children);
        var samples = parent.RequestedSamples;
        inputs ??= new NetworkCheck(parent.Network.Width, samples, useSimd: false, token);
        var activatedMutator = parent.ActivatedModel is { } model
            ? simpleSorterModelSMutator.create(mutator, model.MinPathCount is null ? activatorMutationRate : 0)
            : null;
        var best = parent;
        for (var child = 0; child < children; child++)
        {
            token.ThrowIfCancellationRequested();
            var childIndex = child;
            var candidate = await Task.Run(() =>
            {
                var prepared = activatedMutator is null
                    ? Prepare(parent.Network.Label, SimpleSorterModelMutator.makeMutantSorterModelFromIndexAndMod(
                        mutator, parent.Model, childIndex, generation), samples, token, inputs)
                    : Prepare(parent.Network.Label, activatedMutator.MakeSorterModelFromIndexAndMod(
                        parent.ActivatedModel!, childIndex, generation), samples, token, inputs);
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
