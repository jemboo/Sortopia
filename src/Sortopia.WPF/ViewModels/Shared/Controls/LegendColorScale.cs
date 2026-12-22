using System.Windows.Media;
using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering;

namespace Sortopia.WPF.ViewModels.Shared.Controls;

public sealed record LegendTick(double Position, string Label);

/// <summary>Two normalized cutoffs on the displayed legend. The full range keeps its labels.</summary>
public sealed class LegendColorScale(bool isAdjustable) : ViewModelBase
{
    public const double SliderStep = .0025;
    private double minimumSaturation;
    private double maximumSaturation = 1;
    private int? fittedGeneration;
    public bool IsAdjustable { get; } = isAdjustable;
    public LinearGradientBrush Gradient { get; private set; } =
        isAdjustable ? SpectralPalette.Gradient : SpectralPalette.HistogramGradient;
    public LegendRange Range { get; private set; }

    public double MinimumSaturation
    {
        get => minimumSaturation;
        set
        {
            if (!IsAdjustable || !double.IsFinite(value)) return;
            Apply(Math.Clamp(value, 0, Math.Max(0, maximumSaturation - SliderStep)), maximumSaturation);
        }
    }

    public double MaximumSaturation
    {
        get => maximumSaturation;
        set
        {
            if (!IsAdjustable || !double.IsFinite(value)) return;
            Apply(minimumSaturation, Math.Clamp(value, Math.Min(1, minimumSaturation + SliderStep), 1));
        }
    }

    public string MinimumSaturationLabel => CutoffLabel("Blue", MinimumSaturation);
    public string MaximumSaturationLabel => CutoffLabel("Red", MaximumSaturation);

    private string CutoffLabel(string color, double position) =>
        Range.Maximum <= Range.Minimum ? $"{color} cutoff {Range.Minimum:G6}" :
            $"{color} cutoff {Range.ValueAt(position):G6} · {position:0.##%}";

    internal void SetRange(double min, double max, bool integers, bool log = false)
    {
        var range = new LegendRange(min, max, integers, log);
        if (Range == range) return;
        Range = range;
        OnPropertyChanged(nameof(Range));
        OnPropertyChanged(nameof(MinimumSaturationLabel));
        OnPropertyChanged(nameof(MaximumSaturationLabel));
    }

    // Refreshes and history backfills can publish the same generation repeatedly.
    // Preserve any manual changes until the displayed generation actually changes.
    internal void AdjustForGeneration(int generation, PoolMetricRange distribution)
    {
        if (!IsAdjustable || fittedGeneration == generation) return;
        fittedGeneration = generation;
        var fit = LegendColorFit.Fit(Range, distribution);
        Apply(fit.Minimum, fit.Maximum);
    }

    internal void AdjustForGeneration(int generation, EvolutionVisits visits)
    {
        if (!IsAdjustable || fittedGeneration == generation) return;
        // Each visible square is one observation, regardless of how many sorters are in it.
        AdjustForGeneration(generation, PoolMetricRange.Read(visits.Counts.Values.Select(count => (double?)count)));
    }

    private void Apply(double minimum, double maximum)
    {
        var lowChanged = minimum != minimumSaturation;
        var highChanged = maximum != maximumSaturation;
        if (!lowChanged && !highChanged) return;
        minimumSaturation = minimum;
        maximumSaturation = maximum;
        Gradient = SpectralPalette.GridGradientFor(minimum, maximum);
        OnPropertyChanged(nameof(Gradient));
        if (lowChanged)
        {
            OnPropertyChanged(nameof(MinimumSaturation));
            OnPropertyChanged(nameof(MinimumSaturationLabel));
        }
        if (highChanged)
        {
            OnPropertyChanged(nameof(MaximumSaturation));
            OnPropertyChanged(nameof(MaximumSaturationLabel));
        }
    }
}

public readonly record struct LegendRange(double Minimum, double Maximum, bool WholeNumbers, bool Logarithmic)
{
    internal double PositionOf(double value) => Logarithmic
        ? (Math.Log(value) - Math.Log(Minimum)) / (Math.Log(Maximum) - Math.Log(Minimum))
        : double.IsFinite(Maximum - Minimum) ? (value - Minimum) / (Maximum - Minimum)
        : (value * .5 - Minimum * .5) / (Maximum * .5 - Minimum * .5);

    internal double ValueAt(double position) => position == 0 ? Minimum : position == 1 ? Maximum
        : Logarithmic ? Minimum * Math.Pow(Maximum / Minimum, position)
        : Minimum * (1 - position) + Maximum * position;

    internal IReadOnlyList<LegendTick> CreateTicks(int intervals)
    {
        if (Maximum <= Minimum || (Logarithmic && Minimum <= 0)) return [];
        var span = Maximum - Minimum;
        var digits = WholeNumbers ? 0 : span / intervals < .01 ? 6 : 2;
        var format = Logarithmic ? "N0" : WholeNumbers ? "0" : digits == 2 ? "F2" : "0.00####";
        var previous = Math.Round(Minimum, digits, MidpointRounding.AwayFromZero);
        var end = Math.Round(Maximum, digits, MidpointRounding.AwayFromZero);
        if (previous == end) return [];

        // Use regular multiples on the grid. For a short count range, try every integer
        // on the log scale too. The panel checks the final pixel gaps after rounding.
        var regular = double.IsFinite(span) && (!Logarithmic || span <= intervals);
        var step = regular ? TickStep(span / intervals) : 0;
        var first = regular ? Math.Floor(Minimum / step) + 1 : 0;
        var ticks = new List<LegendTick>(intervals);
        for (var i = 0; i < intervals; i++)
        {
            var sample = regular ? (first + i) * step : ValueAt((i + 1d) / intervals);
            var value = Math.Round(sample, digits, MidpointRounding.AwayFromZero);
            if (value <= previous || value >= end) continue;
            var position = PositionOf(value);
            ticks.Add(new(position, value.ToString(format)));
            previous = value;
        }
        return ticks;
    }

    private double TickStep(double minimumStep)
    {
        if (WholeNumbers && minimumStep <= 1) return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(minimumStep)));
        // Allow steps such as 0.15 or 25 without introducing fractional count labels.
        if (minimumStep < 3 * magnitude && (!WholeNumbers || magnitude >= 10)) magnitude /= 2;
        return Math.Ceiling(minimumStep / magnitude) * magnitude;
    }
}
