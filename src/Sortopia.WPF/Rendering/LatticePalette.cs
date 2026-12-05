using System.Windows.Media;

namespace Sortopia.WPF.Rendering;

public sealed record LatticeColor(SolidColorBrush Fill, Brush Foreground);

public static class LatticePalette
{
    public const int Count = 12;
    // A closed OKLCH hue wheel sampled every 30 degrees. Alternating lightness
    // separates adjacent steps, including the last-to-first transition.
    public static IReadOnlyList<LatticeColor> Colors { get; } = Array.AsReadOnly(new[] {
        (224, 87, 106), (255, 164, 122), (187, 126, 0), (207, 194, 5),
        (91, 162, 36), (2, 223, 162), (2, 160, 161), (64, 207, 255),
        (56, 140, 240), (182, 180, 254), (178, 103, 210), (255, 150, 211)
    }.Select(rgb =>
    {
        var color = Color.FromRgb((byte)rgb.Item1, (byte)rgb.Item2, (byte)rgb.Item3);
        var fill = new SolidColorBrush(color); fill.Freeze();
        static double Linear(byte channel) => channel / 255d <= .04045 ? channel / 255d / 12.92 : Math.Pow((channel / 255d + .055) / 1.055, 2.4);
        var luminance = .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        return new LatticeColor(fill, luminance > .179 ? Brushes.Black : Brushes.White);
    }).ToArray());

    public static int IntegerIndex(double value)
    {
        var remainder = value % Count;
        if (remainder < 0) remainder += Count;
        return Math.Clamp((int)remainder, 0, Count - 1);
    }
}
