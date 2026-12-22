using System.Windows.Media;

namespace Sortopia.WPF.Rendering;

public sealed record LatticeColor(SolidColorBrush Fill, Brush Foreground);

public static class LatticePalette
{
    public const int Count = 12;
    // Spectral order from red through orange, yellow, green, cyan, blue and
    // violet; magenta closes the cycle back to red.
    public static IReadOnlyList<LatticeColor> Colors { get; } = Array.AsReadOnly(new[] {
        (215, 48, 39), (244, 109, 67), (253, 174, 97), (255, 229, 79),
        (166, 217, 106), (26, 152, 80), (0, 182, 163), (85, 212, 239),
        (50, 136, 189), (75, 83, 183), (142, 68, 173), (216, 90, 165)
    }.Select(rgb => WithContrast(new SolidColorBrush(Color.FromRgb((byte)rgb.Item1, (byte)rgb.Item2, (byte)rgb.Item3)))).ToArray());

    private static readonly LatticeColor[] Gradient = SpectralPalette.Shades.Select(WithContrast).ToArray();

    public static LatticeColor GradientColor(double fraction, double minimum = 0, double maximum = 1) =>
        Gradient[SpectralPalette.ShadeIndex(fraction, minimum, maximum)];

    private static LatticeColor WithContrast(SolidColorBrush fill)
    {
        if (!fill.IsFrozen) fill.Freeze();
        var color = fill.Color;
        static double Linear(byte channel) => channel / 255d <= .04045 ? channel / 255d / 12.92 : Math.Pow((channel / 255d + .055) / 1.055, 2.4);
        var luminance = .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        return new LatticeColor(fill, luminance > .179 ? Brushes.Black : Brushes.White);
    }

    public static int IntegerIndex(double value)
    {
        var remainder = value % Count;
        if (remainder < 0) remainder += Count;
        return Math.Clamp((int)remainder, 0, Count - 1);
    }
}
