using System.Windows;
using System.Windows.Media;

namespace Sortopia.WPF.Rendering;

public static class SpectralPalette
{
    private const int ShadesPerBand = 64;
    private static readonly Color[] Stops = [Colors.Blue, Colors.Cyan, Colors.Lime, Colors.Yellow, Colors.Red];
    private static readonly Color[] HistogramStops = [Color.FromRgb(66, 165, 245), Colors.Cyan, Colors.Lime, Colors.Yellow, Colors.Red];
    public static IReadOnlyList<SolidColorBrush> Shades { get; } = CreateShades(Stops);
    public static LinearGradientBrush Gradient { get; } = CreateGradient(Stops);
    public static IReadOnlyList<SolidColorBrush> HistogramShades { get; } = CreateShades(HistogramStops);
    public static LinearGradientBrush HistogramGradient { get; } = CreateGradient(HistogramStops);

    internal static int ShadeIndex(double position, double minimum, double maximum)
    {
        // A count exactly on a logarithmic cutoff may round to the adjacent double.
        var last = Shades.Count - 1;
        if (position <= minimum || (minimum > 0 && position <= Math.BitIncrement(minimum))) return 0;
        if (position >= maximum || (maximum < 1 && position >= Math.BitDecrement(maximum))) return last;
        // Reserve both endpoint shades for saturated values, even after rounding.
        var fraction = (position - minimum) / (maximum - minimum);
        return Math.Clamp((int)Math.Round(fraction * last), 1, last - 1);
    }

    internal static LinearGradientBrush GridGradientFor(double minimum, double maximum) =>
        minimum == 0 && maximum == 1 ? Gradient : CreateGradient(Stops, minimum, maximum);

    private static IReadOnlyList<SolidColorBrush> CreateShades(Color[] stops) => Array.AsReadOnly(
        Enumerable.Range(0, (stops.Length - 1) * ShadesPerBand + 1).Select(index => CreateShade(stops, index)).ToArray());

    private static SolidColorBrush CreateShade(Color[] stops, int index)
    {
        var band = Math.Min(index / ShadesPerBand, stops.Length - 2);
        var fraction = (double)index / ShadesPerBand - band;
        var from = stops[band];
        var to = stops[band + 1];
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * fraction);
        var brush = new SolidColorBrush(Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B)));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateGradient(Color[] stops, double minimum = 0, double maximum = 1)
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation };
        if (minimum > 0) gradient.GradientStops.Add(new GradientStop(stops[0], 0));
        for (var i = 0; i < stops.Length; i++)
            gradient.GradientStops.Add(new GradientStop(stops[i], minimum + (maximum - minimum) * i / (stops.Length - 1)));
        if (maximum < 1) gradient.GradientStops.Add(new GradientStop(stops[^1], 1));
        gradient.Freeze();
        return gradient;
    }
}
