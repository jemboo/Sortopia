using System.Windows.Media;
using Sortopia.WPF.Rendering;

namespace Sortopia.WPF.ViewModels.Shared.Controls;

public sealed record LegendTick(double Position, string Label);

/// <summary>Each quarter of the slider spans one decade, with exponent 1 at the center.</summary>
public sealed class LegendColorScale(bool isAdjustable) : ViewModelBase
{
    private double sliderPosition = .5;
    private double saturation = 1;
    public bool IsAdjustable { get; } = isAdjustable;
    public double Exponent { get; private set; } = 1;
    public LinearGradientBrush Gradient { get; private set; } = SpectralPalette.HistogramGradient;
    public LegendRange Range { get; private set; }

    public double SliderPosition
    {
        get => sliderPosition;
        set
        {
            if (!IsAdjustable || !double.IsFinite(value)) return;
            var next = Math.Clamp(value, 0, 1);
            if (Math.Abs(next - .5) < 1e-10) next = .5;
            if (next == sliderPosition) return;
            sliderPosition = next;
            Exponent = Math.Pow(10, 4 * sliderPosition - 2);
            UpdateGradient();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Exponent));
            OnPropertyChanged(nameof(ExponentLabel));
        }
    }

    public double Saturation
    {
        get => saturation;
        set
        {
            if (!IsAdjustable || !double.IsFinite(value)) return;
            var next = Math.Clamp(value, 0, 1);
            if (next == saturation) return;
            saturation = next;
            UpdateGradient();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SaturationLabel));
        }
    }

    public string ExponentLabel => $"Color exponent {Exponent:G4}";
    public string SaturationLabel
    {
        get
        {
            if (Range.Maximum <= Range.Minimum) return $"Saturation {Saturation:0.##%}";
            return $"Saturation {Range.ValueAt(Saturation):G6} · {Saturation:0.##%}";
        }
    }

    internal void SetRange(double min, double max, bool integers, bool log = false)
    {
        var range = new LegendRange(min, max, integers, log);
        if (Range == range) return;
        Range = range;
        OnPropertyChanged(nameof(Range));
        OnPropertyChanged(nameof(SaturationLabel));
    }

    private void UpdateGradient()
    {
        Gradient = SpectralPalette.HistogramGradientFor(Exponent, Saturation);
        OnPropertyChanged(nameof(Gradient));
    }
}

public readonly record struct LegendRange(double Minimum, double Maximum, bool WholeNumbers, bool Logarithmic)
{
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
            var position = Logarithmic ? Math.Log(value / Minimum) / Math.Log(Maximum / Minimum)
                : double.IsFinite(span) ? (value - Minimum) / span
                : (value * .5 - Minimum * .5) / (Maximum * .5 - Minimum * .5);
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
