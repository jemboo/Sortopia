using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Shared.Controls;

/// <summary>Choose the closest whole groups of equal values to 5% at each end.</summary>
internal static class LegendColorFit
{
    internal static (double Minimum, double Maximum) Fit(LegendRange range, PoolMetricRange distribution)
    {
        var counts = distribution.Counts;
        if (counts.Count <= 2 || range.Maximum <= range.Minimum) return (0, 1);

        var target = distribution.SampleCount * .05;
        var low = range.PositionOf(Cutoff(counts, target));
        var high = range.PositionOf(Cutoff(counts.Reverse(), target));
        return low < high ? (low, high) : (0, 1);
    }

    private static double Cutoff(IEnumerable<KeyValuePair<double, long>> ordered, double target)
    {
        long included = 0;
        double cutoff = 0;
        foreach (var (value, count) in ordered)
        {
            // Always include the extreme value. Prefer fewer saturated cells in a tie.
            if (included > 0 && included + count * .5 >= target) break;
            cutoff = value;
            included += count;
            if (included >= target) break;
        }
        return cutoff;
    }
}
