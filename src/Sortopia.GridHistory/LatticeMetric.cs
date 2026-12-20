using Sortopia.Evaluation.Sgd;

namespace Sortopia.GridHistory;

/// <summary>Cells and all legend scales read the same successful subset of each pool.</summary>
public sealed record LatticeMetric(string Label, Func<sgdPoolStatistics, double?> Read, string? LegendFormat = null)
{
    internal static IReadOnlyList<LatticeMetric> All { get; } = [
        Successful("Min CE length", row => row.MinimumCeLength, row => row.SuccessfulLengthHistogram?.Value[0].CeLength, "0"),
        Successful("Average CE length", row => row.MeanCeLength, row => MeanLength(row, bin => bin.CeLength), "F2"),
        Successful("Min stage length", row => row.MinimumStageLength, row => row.SuccessfulLengthHistogram?.Value.Min(bin => bin.StageLength), "0"),
        Successful("Average stage length", row => row.MeanStageLength, row => MeanLength(row, bin => bin.StageLength), "F2"),
        Successful("Min score", row => row.MinimumScore, row => row.SuccessfulScores?.Value.Minimum),
        Successful("Average score", row => row.MeanScore, row => row.SuccessfulScores?.Value.Mean)
    ];

    // Whole-pool statistics are exact for homogeneous successful pools, even in
    // older summaries without histograms. Never substitute them for missing mixed data.
    private static LatticeMetric Successful(string label, Func<sgdPoolStatistics, double> all,
        Func<sgdPoolStatistics, double?> mixed, string? format = null) =>
        new(label, row => row.SuccessfulCount == 0 ? null :
            row.SuccessfulCount == row.MemberCount ? all(row) : mixed(row), format);

    private static double? MeanLength(sgdPoolStatistics row, Func<sorterLengthHistogramBin, int> length)
    {
        if (row.SuccessfulLengthHistogram is not { } histogram) return null;
        long total = 0;
        foreach (var bin in histogram.Value) total += (long)length(bin) * bin.Count;
        return (double)total / row.SuccessfulCount;
    }
}
