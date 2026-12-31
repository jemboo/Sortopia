using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private static void ClickSnapshot(SorterPoolSetGridPage page)
    {
        var button = (Button)page.FindName("TakeSnapshotButton");
        Assert.True(button.IsEnabled);
        Assert.True(button.Focus());
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [Fact]
    public void Grid_movie_folder_uses_the_run_parameter_filename_and_keeps_previous_files()
    {
        var id = Guid.NewGuid().ToString("D");
        var info = new GridFileInfo(Path.Combine(temporary.FullName, "runParameters", id + ".msgpack"),
            "Grid", "test", new Dictionary<string, string>(), "");
        var first = new GridMovie(temporary.FullName, info.MovieFolderName());
        Assert.Equal(id, Path.GetFileName(first.Folder));
        File.WriteAllText(first.MoviePath, "original");
        var next = new GridMovie(temporary.FullName, info.MovieFolderName());
        Assert.Equal(id + " (2)", Path.GetFileName(next.Folder));
        Assert.Equal("original", File.ReadAllText(first.MoviePath));
    }

    [Fact]
    public void Grid_movie_finishes_on_leaving_and_uses_the_playback_speed() => GridDispatcher(async () =>
    {
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, Save(Store(), Summary(0, 5)));
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1000, Height = 750, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            window.UpdateLayout();
            var lattice = model.Lattice!;
            var name = Path.GetFileNameWithoutExtension(model.GridFile!.FullPath);
            await page.StartRecordingAsync(temporary.FullName);
            Assert.Equal(name, Path.GetFileName(page.MovieDirectory));
            await page.StopRecordingAsync();
            Assert.Empty(Directory.GetFiles(page.MovieDirectory!));
            int session = 1;
            foreach (var speed in lattice.PlaybackSpeeds)
            {
                lattice.PlaybackSpeed = speed;
                await page.StartRecordingAsync(temporary.FullName);
                session++;
                Assert.Equal($"{name} ({session})", Path.GetFileName(page.MovieDirectory));
                ClickSnapshot(page);
                await model.PendingGridCapture;
                if (speed == lattice.PlaybackSpeeds[^1]) page.DataContext = null;
                await page.StopRecordingAsync();
                var path = Path.Combine(page.MovieDirectory!, "Grid.mp4");
                Assert.True(File.Exists(path), ((TextBlock)page.FindName("MovieStatus")).Text);
                var bytes = await File.ReadAllBytesAsync(path, Token);
                var header = bytes.AsSpan().IndexOf("mvhd"u8);
                Assert.True(header > 0);
                var timeScale = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(header + 16));
                var duration = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(header + 20));
                Assert.InRange(Math.Abs((double)duration / timeScale - .75 / speed), 0, .005);
            }
        }
        finally { page.DataContext = null; window.Close(); }
    });

    [Fact]
    public void Grid_movie_play_captures_each_generation_with_the_same_color_scale() => GridDispatcher(async () =>
    {
        var summary = MovingCutoffSummary();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, Save(Store(), summary));
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1000, Height = 750, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            window.UpdateLayout();
            var grid = model.Lattice!;
            grid.PlaybackSpeed = .25;
            grid.SelectedGeneration = 10;
            var play = (Button)page.FindName("SharedPlayPauseButton");
            await page.StartRecordingAsync(temporary.FullName);
            play.Command.Execute(null);
            Assert.Equal(0, grid.SelectedGeneration);
            grid.AdvanceFrame();
            Assert.Equal(0, grid.SelectedGeneration); // The first PNG is still pending.
            await model.PendingGridCapture;
            grid.AdvanceFrame();
            await model.PendingGridCapture;
            Assert.Equal(5, grid.SelectedGeneration);
            Assert.Equal(.975, grid.LegendScale.MaximumSaturation, 6);
            grid.AdvanceFrame();
            Assert.False(grid.IsPlaying);
            Assert.Equal(.775, grid.LegendScale.MinimumSaturation, 6);
            await page.StopRecordingAsync(); // Also waits for the final PNG.
            var files = Directory.GetFiles(page.MovieDirectory!, "*.png").Order().ToArray();
            Assert.Equal(new[] { "000001_grid_g0.png", "000002_grid_g5.png", "000003_grid_g10.png" },
                files.Select(Path.GetFileName));
            Assert.True(File.Exists(Path.Combine(page.MovieDirectory!, "Grid.mp4")));
            foreach (var (file, value) in files.Zip(new[] { 30, 15, 45 }))
            {
                using var input = File.OpenRead(file);
                var image = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var pixels = new int[image.PixelWidth * image.PixelHeight];
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                var color = grid.ColorFor(value).Fill.Color;
                var rgb = color.R << 16 | color.G << 8 | color.B;
                Assert.True(pixels.Count(pixel => (pixel & 0xFFFFFF) == rgb) > 500, file);
                // Earlier values below the last generation's blue cutoff stay saturated.
                Assert.True(pixels.Count(pixel => (pixel & 0xFFFFFF) == 0x0000FF) > 250, file);
                Assert.True(pixels.Count(pixel => (pixel & 0xFFFFFF) == 0xFF0000) > 250, file);
            }
        }
        finally { page.DataContext = null; window.Close(); }
    });

    [Fact]
    public void Grid_movie_manual_navigation_and_pane_changes_leave_capture_to_the_snapshot_button() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1280, Height = 960, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            window.UpdateLayout();
            var record = (Button)page.FindName("RecordMovieButton");
            var snapshot = (Button)page.FindName("TakeSnapshotButton");
            Assert.Equal("Snapshot", snapshot.Content);
            Assert.False(snapshot.IsEnabled);
            var grid = model.Lattice!;
            var histogram = model.BinMovie!;
            grid.SelectedGeneration = 0;
            grid.SelectPoolCommand.Execute(grid.At(0, 0));
            histogram.SelectBinCommand.Execute(histogram.Visits.Counts.First().Key);
            Border Pane(string name) => (Border)page.FindName(name);
            Assert.True(Pane("HeatMapPane").Focus());
            Assert.True(record.Focus());
            await page.StartRecordingAsync(Environment.GetEnvironmentVariable("SORTOPIA_GRID_MOVIE_OUTPUT") ?? temporary.FullName);
            Assert.Equal("Stop", record.Content);
            Assert.Empty(Directory.GetFiles(page.MovieDirectory!));
            Assert.Same(page.FindResource("Workspace.Focus"), Pane("HeatMapPane").BorderBrush);
            ClickSnapshot(page);
            await model.PendingGridCapture;
            Assert.True(((Button)page.FindName("SharedPlayPauseButton")).Focus());
            grid.NextCommand.Execute(null);
            grid.NextCommand.Execute(null);
            Assert.Equal(2, grid.SelectedGeneration);
            Assert.True(Pane("HistogramPane").Focus());
            Assert.True(Pane("HeatMapPane").Focus());
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Single(Directory.GetFiles(page.MovieDirectory!));
            ClickSnapshot(page);
            await model.PendingGridCapture;
            grid.SelectedMetric = grid.Metrics.Last();
            window.UpdateLayout();
            ClickSnapshot(page);
            await model.PendingGridCapture;
            Assert.True(Pane("HistogramPane").Focus());
            ClickSnapshot(page);
            await model.PendingGridCapture;
            Assert.True(Pane("HeatMapLowerPane").Focus());
            ClickSnapshot(page);
            await model.PendingGridCapture;
            grid.SelectedGeneration = 4;
            ClickSnapshot(page);
            await model.PendingGridCapture;
            Assert.NotNull(model.GridPoolNetworks.Network);
            Assert.True(Pane("HistogramLowerPane").Focus());
            ClickSnapshot(page);
            await page.StopRecordingAsync();
            Assert.NotNull(model.GridBinNetworks.Network);
            Assert.False(snapshot.IsEnabled);
            Assert.Equal("Record…", record.Content);
            Assert.True(File.Exists(Path.Combine(page.MovieDirectory!, "Grid.mp4")), page.FindName("MovieStatus") is TextBlock text ? text.Text : "");
            var files = Directory.GetFiles(page.MovieDirectory!, "*.png").Order().Select(Path.GetFileName).ToArray();
            Assert.Equal(new[] { "000001_grid_g0.png", "000002_grid_g2.png", "000003_grid_g2.png",
                "000004_histogram_g2.png", "000005_pool_g2.png", "000006_pool_g4.png", "000007_bin_g4.png" }, files);
            Assert.NotEqual(File.ReadAllBytes(Path.Combine(page.MovieDirectory!, files[1]!)),
                File.ReadAllBytes(Path.Combine(page.MovieDirectory!, files[2]!)));
            foreach (var file in files)
            {
                using var input = File.OpenRead(Path.Combine(page.MovieDirectory!, file!));
                var image = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                // A generation caption alone must never pass as a rendered pane.
                var body = pixels.AsSpan(pixels.Length / 4);
                Assert.True(body.IndexOfAnyInRange((byte)160, (byte)254) >= 0, file);
            }
            grid.SelectedGeneration = 2;
            Assert.Equal(files.Length, Directory.GetFiles(page.MovieDirectory!, "*.png").Length);
        }
        finally { page.DataContext = null; window.Close(); }
    });

    [Fact]
    public void Grid_movie_keeps_labeled_pngs_and_encodes_different_pane_sizes() => GridDispatcher(async () =>
    {
        var movie = new GridMovie(temporary.FullName, "sample");
        async Task Add(int generation, int width, int height, Brush color)
        {
            var pane = new Border { Background = color };
            pane.Measure(new Size(width, height));
            pane.Arrange(new Rect(0, 0, width, height));
            pane.UpdateLayout();
            await movie.CaptureAsync(pane, "grid", generation, generation == 0 ? "" : "Repl 3 · Lifespan 100 · Capacity/pool 4 · MutationMod 6", TimeSpan.FromMilliseconds(750));
        }

        await Add(0, 401, 240, Brushes.Red);
        await Add(1234, 320, 301, Brushes.Blue);
        await movie.EncodeAsync();
        var files = Directory.GetFiles(movie.Folder, "*.png").Order().ToArray();
        Assert.Equal(new[] { "000001_grid_g0.png", "000002_grid_g1234.png" }, files.Select(Path.GetFileName));
        using var input = File.OpenRead(files[0]);
        var png = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var dpi = VisualTreeHelper.GetDpi(new Border());
        Assert.Equal((int)Math.Ceiling(401 * dpi.DpiScaleX), png.PixelWidth);
        Assert.Equal((int)Math.Ceiling(272 * dpi.DpiScaleY), png.PixelHeight);
        var pixels = new byte[png.PixelWidth * png.PixelHeight * 4];
        png.CopyPixels(pixels, png.PixelWidth * 4, 0);
        int header = (int)(32 * dpi.DpiScaleY);
        var label = Enumerable.Range(0, png.PixelWidth * header).Where(i => pixels[i * 4] > 200).ToArray();
        Assert.NotEmpty(label);
        Assert.All(label, i => Assert.True(i % png.PixelWidth > png.PixelWidth / 2));
        Assert.Equal(255, pixels[((header + 10) * png.PixelWidth + 20) * 4 + 2]);
        using var second = File.OpenRead(files[1]);
        var wrapped = BitmapFrame.Create(second, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        int wrappedHeader = wrapped.PixelHeight - (int)Math.Ceiling(301 * dpi.DpiScaleY);
        Assert.True(wrappedHeader > header);
        var caption = new byte[wrapped.PixelWidth * wrappedHeader * 4];
        wrapped.CopyPixels(new Int32Rect(0, 0, wrapped.PixelWidth, wrappedHeader), caption, wrapped.PixelWidth * 4, 0);
        var white = Enumerable.Range(0, caption.Length / 4).Where(i => caption[i * 4 + 2] > 235).ToArray();
        var blue = Enumerable.Range(0, caption.Length / 4).Where(i => caption[i * 4] - caption[i * 4 + 2] > 30).ToArray();
        Assert.True(blue.Min(i => i % wrapped.PixelWidth) > white.Max(i => i % wrapped.PixelWidth));
        Assert.Contains(blue, i => i / wrapped.PixelWidth > header);
        var bytes = await File.ReadAllBytesAsync(movie.MoviePath, Token);
        Assert.Equal("ftyp", System.Text.Encoding.ASCII.GetString(bytes, 4, 4));
        Assert.True(bytes.AsSpan().IndexOf("avc1"u8) > 0);
        Assert.True(bytes.AsSpan().IndexOf("moov"u8) > 0);
    });
}
