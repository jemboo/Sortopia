using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sortopia.WPF.Rendering;

/// <summary>Keep the lossless frames on disk. The movie can span different pane sizes and playback speeds.</summary>
internal sealed class GridMovie
{
    private readonly List<(string Path, TimeSpan Duration)> frames = [];
    private int width, height;
    internal string Folder { get; }
    internal string MoviePath => Path.Combine(Folder, "Grid.mp4");
    internal int Count => frames.Count;
    private Task pendingWrite = Task.CompletedTask;

    internal GridMovie(string parent, string name)
    {
        var path = Path.Combine(parent, name);
        for (int copy = 2; Path.Exists(path); copy++)
            path = Path.Combine(parent, $"{name} ({copy})");
        Folder = Directory.CreateDirectory(path).FullName;
    }

    internal Task CaptureAsync(FrameworkElement pane, string name, int generation, string summary, TimeSpan duration)
    {
        if (!pendingWrite.IsCompletedSuccessfully) throw new InvalidOperationException("The previous snapshot has not been saved.");
        var image = Render(pane, generation, summary);
        width = Math.Max(width, image.PixelWidth);
        height = Math.Max(height, image.PixelHeight);
        var path = Path.Combine(Folder, $"{Count + 1:D6}_{name}_g{generation}.png");
        frames.Add((path, duration));
        pendingWrite = Task.Run(() =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            encoder.Save(output);
        });
        return pendingWrite;
    }

    private static BitmapSource Render(FrameworkElement pane, int generation, string summary)
    {
        const double padding = 12, gap = 20, firstLine = 32;
        var dpi = VisualTreeHelper.GetDpi(pane);
        var title = new FormattedText($"Generation {generation}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 16, Brushes.White, dpi.PixelsPerDip);
        var size = pane.RenderSize;
        var drawing = new DrawingVisual();
        var width = Math.Max(size.Width, title.Width + 2 * padding);
        double header = firstLine;
        FormattedText? attributes = null;
        if (!string.IsNullOrWhiteSpace(summary))
        {
            attributes = new FormattedText(summary, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 13, Brushes.LightSteelBlue, dpi.PixelsPerDip)
            {
                MaxTextWidth = Math.Max(200, width - title.Width - gap - 2 * padding),
                Trimming = TextTrimming.None
            };
            width = Math.Max(width, title.Width + 2 * padding + gap + attributes.Width);
            header = Math.Max(header, Math.Ceiling(attributes.Height + title.Baseline - attributes.Baseline + 12));
        }
        var height = size.Height + header;
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 19, 24)), null, new Rect(0, 0, width, height));
            var left = width - padding - title.Width - (attributes is null ? 0 : attributes.Width + gap);
            var top = (firstLine - title.Height) / 2;
            context.DrawText(title, new Point(left, top));
            if (attributes is not null)
                context.DrawText(attributes, new Point(left + title.Width + gap, top + title.Baseline - attributes.Baseline));
            // Capture the pane itself, including its children, without the rest of the window.
            var brush = new VisualBrush(pane) { Stretch = Stretch.Fill };
            context.DrawRectangle(brush, null, new Rect(new Point((width - size.Width) / 2, header), size));
        }
        var image = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(drawing);
        image.Freeze();
        return image;
    }

    internal Task EncodeAsync()
    {
        // Finish the file even if the user closes the viewer or exits while the MP4 is being written.
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                pendingWrite.GetAwaiter().GetResult();
                Encode();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        }) { Name = "Grid movie encoder", IsBackground = false };
        worker.Start();
        return result.Task;
    }

    private void Encode()
    {
        if (frames.Count == 0) throw new InvalidOperationException("No frames were recorded.");
        // H.264 needs even dimensions. Fit the largest pane into HD without cropping any of the others.
        var w = Math.Clamp((width + 1) & ~1, 128, 1920);
        var h = Math.Clamp((height + 1) & ~1, 128, 1080);
        var temporary = Path.Combine(Folder, "Encoding.mp4");
        Mp4Encoder.Write(temporary, w, h, frames.Min(frame => frame.Duration), ReadFrames(w, h));
        File.Move(temporary, MoviePath);
    }

    private IEnumerable<(byte[], TimeSpan)> ReadFrames(int w, int h)
    {
        var pixels = new byte[w * h * 4];
        foreach (var (path, duration) in frames)
        {
            using var input = File.OpenRead(path);
            BitmapSource image = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var scale = Math.Min((double)w / image.PixelWidth, (double)h / image.PixelHeight);
            if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            image = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            Array.Clear(pixels);
            int left = (w - image.PixelWidth) / 2, top = (h - image.PixelHeight) / 2;
            image.CopyPixels(Int32Rect.Empty, pixels, w * 4, (top * w + left) * 4);
            yield return (pixels, duration);
        }
    }
}
