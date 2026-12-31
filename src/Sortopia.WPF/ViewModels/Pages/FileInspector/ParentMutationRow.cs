using System.Windows;
using Sortopia.Evaluation.Sgd;
using Sortopia.Sorting.Catalog;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed class ParentMutationRow(parentMutationProfile parent, bool successfulOnly)
{
    public int PoolIndex => parent.Origin.PoolIndex;
    public string Cell => parent.Origin.Position?.Value.Coords is { Length: 2 } point
        ? $"({point[0]}, {point[1]})" : "—";
    public Guid MemberId => parent.Origin.MemberId;
    public string ShortId => MemberId.ToString()[..8];
    public string ParentStatus => parent.ParentSuccessful ? "Pass" : "Fail";
    public double? ParentScore => parent.ParentScore?.Value;
    public double? BestSuccessfulScore => parent.BestSuccessfulScore?.Value;
    // Format on demand so virtualized rows do not all allocate network text up front.
    private string? bestMutant;
    public string? BestMutant => parent.BestMutant is { } stages ? bestMutant ??= NetworkText.format(stages.Value) : null;
    public string? BestMutantPreview => BestMutant?.ReplaceLineEndings(" ");
    public int Successful => parent.SuccessfulOnly.Mutants;
    public int DistinctSuccessful => parent.SuccessfulOnly.DistinctHashes;
    public int NewSuccessful => parent.SuccessfulOnly.NovelHashes;
    public int? ImprovedSuccessful => parent.ImprovedSuccessful?.Value;
    public parentMutationCounts Included => successfulOnly ? parent.SuccessfulOnly : parent.All;

    // Materialize plot coordinates only for the selected row.
    internal EvolutionVisits MutantDistribution() => EvolutionVisits.FromCounts(
        parent.LengthHistogram.Where(bin => !successfulOnly || bin.Successful > 0)
            .Select(bin => KeyValuePair.Create(new Point(bin.StageLength, bin.CeLength),
                (long)(successfulOnly ? bin.Successful : bin.Mutants))));

    // Sort once on the analysis worker. The ranking is independent of the display filter.
    internal static int Compare(parentMutationProfile left, parentMutationProfile right)
    {
        var order = right.SuccessfulOnly.DistinctHashes.CompareTo(left.SuccessfulOnly.DistinctHashes);
        if (order != 0) return order;
        order = right.SuccessfulOnly.NovelHashes.CompareTo(left.SuccessfulOnly.NovelHashes);
        if (order != 0) return order;
        order = left.Origin.PoolIndex.CompareTo(right.Origin.PoolIndex);
        return order != 0 ? order : left.Origin.MemberId.CompareTo(right.Origin.MemberId);
    }
}
