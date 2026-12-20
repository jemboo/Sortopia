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

    internal static double ColorFraction(double fraction, double exponent, double saturation)
    {
        // A logarithmic bin exactly at the cutoff can round just below it.
        if (fraction >= saturation || (saturation < 1 && saturation - fraction < 1e-12)) return 1;
        var scaled = fraction / saturation;
        return exponent == 1 || scaled == 0 ? scaled : Math.Pow(scaled, exponent);
    }

    internal static LinearGradientBrush HistogramGradientFor(double exponent, double saturation)
    {
        if (exponent == 1 && saturation == 1) return HistogramGradient;
        if (saturation == 0) return CreateGradient([Colors.Red, Colors.Red]);
        // Place palette samples at the inverse of the mapping used by the data.
        // This keeps the legend accurate even near a steep endpoint.
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation };
        for (var i = 0; i < HistogramShades.Count; i += 4)
        {
            var offset = Math.Pow((double)i / (HistogramShades.Count - 1), 1 / exponent);
            gradient.GradientStops.Add(new GradientStop(HistogramShades[i].Color, offset * saturation));
        }
        if (saturation < 1) gradient.GradientStops.Add(new GradientStop(HistogramShades[^1].Color, 1));
        gradient.Freeze();
        return gradient;
    }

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

    private static LinearGradientBrush CreateGradient(Color[] stops)
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation };
        for (var i = 0; i < stops.Length; i++)
            gradient.GradientStops.Add(new GradientStop(stops[i], (double)i / (stops.Length - 1)));
        gradient.Freeze();
        return gradient;
    }
}
