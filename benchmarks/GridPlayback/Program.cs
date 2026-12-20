using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sortopia.FileDb;
using Sortopia.GridHistory;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;

// A third argument isolates index writes from the project for cold/warm measurements.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [var file, "--publish", var folder])
        {
            MeasurePublication(Path.GetFullPath(file), Path.GetFullPath(folder));
            return 0;
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        var result = 0;
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await Measure(Path.GetFullPath(args[0]), args.Length > 1 ? int.Parse(args[1]) : 100,
                args.Length > 2 ? Path.GetFullPath(args[2]) : null); }
            catch (Exception e) { Console.Error.WriteLine(e); result = 1; }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        return result;
    }

    // Replay the runner's per-batch hook with real rows. Decode before starting
    // each timer because the live runner already holds the summary in memory.
    private static void MeasurePublication(string path, string indexFolder)
    {
        var project = Directory.GetParent(path)!.Parent!.FullName;
        var item = RunParameterFiles.loadFile(path);
        var measure = item.Parameters.ParamMap.Select(pair => pair.Value)
            .Single(binding => binding.KeyName == "SorterEvalMeasure").FormattedValue;
        var index = new GridHistoryIndex(null, measure, GridHistoryStorage.summaryChecksum, indexFolder);
        var samples = new List<double>();
        foreach (var file in RunOutputFiles.summaryFiles(project, item, CancellationToken.None))
        {
            var summary = file.Read.Invoke(CancellationToken.None);
            var start = Stopwatch.GetTimestamp();
            index.IndexPublished(file.Path, summary, CancellationToken.None);
            samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        if (samples.Count == 0 || samples.Count != index.Writes) throw new InvalidOperationException("Index publication incomplete.");
        Console.WriteLine($"written={index.Writes} totalSeconds={samples.Sum() / 1000:F3} medianMs={samples.Order().ElementAt(samples.Count / 2):F2} maxMs={samples.Max():F2}");
    }

    private static async Task Measure(string path, int steps, string? indexFolder)
    {
        using var process = Process.GetCurrentProcess();
        using var viewer = new FileInspectorPageViewModel(() => { }, _ => null)
        {
            GridIndexFolder = indexFolder,
            GridLocalFolder = indexFolder is null ? GridHistoryIndex.DefaultFolder : null
        };
        var page = new SorterPoolSetGridPage { DataContext = viewer };
        var target = new RenderTargetBitmap(1440, 900, 96, 96, PixelFormats.Pbgra32);
        void Render()
        {
            page.Measure(new Size(1440, 900));
            page.Arrange(new Rect(0, 0, 1440, 900));
            page.UpdateLayout();
            target.Clear();
            target.Render(page);
        }
        void Memory(string label)
        {
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            var live = GC.GetTotalMemory(true);
            process.Refresh();
            Console.WriteLine($"{label} liveMiB={live / 1048576d:F2} peakWorkingSetMiB={process.PeakWorkingSet64 / 1048576d:F2}");
        }
        Render();
        Memory("empty");
        var timer = Stopwatch.StartNew();
        await viewer.OpenFileAsync(Directory.GetParent(path)!.Parent!.FullName, path);
        if (viewer.Error != "" || viewer.Lattice is null) throw new InvalidOperationException(viewer.Error);
        Render();
        var lattice = viewer.Lattice;
        Console.WriteLine($"openSeconds={timer.Elapsed.TotalSeconds:F3} frames={lattice.Generations.Count} last={lattice.Generations[^1]} snapshots={viewer.GridSnapshotGenerations.Count} reused={viewer.GridIndexHits} indexed={viewer.GridIndexedFiles} written={viewer.GridIndexWrites}");
        if (steps < 0 || steps > lattice.LastFrameIndex) throw new ArgumentOutOfRangeException(nameof(steps));
        Memory("open");
        if (steps == 0) return;
        lattice.PlaybackSpeed = 4;
        var elapsed = new List<double>();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = 0d;
        var cpu = process.TotalProcessorTime;
        long members = 0, counts = 0;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(lattice.SelectedGeneration) || lattice.SelectedFrameIndex <= elapsed.Count) return;
            try
            {
                if (lattice.SelectedFrameIndex != elapsed.Count + 1 || viewer.BinMovie!.SelectedGeneration != lattice.SelectedGeneration)
                    throw new InvalidOperationException("Skipped or unsynchronized frame");
                Render();
                var now = timer.Elapsed.TotalMilliseconds;
                elapsed.Add(now - previous);
                previous = now;
                members += lattice.Cells.Sum(cell => cell.Members ?? 0);
                counts += viewer.BinMovie.Visits.Counts.Values.Sum();
                if (elapsed.Count == steps) finished.TrySetResult();
            }
            catch (Exception error) { finished.TrySetException(error); }
        }
        lattice.PropertyChanged += Changed;
        timer.Restart();
        lattice.PlayPauseCommand.Execute(null);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(steps + 60));
        lattice.PropertyChanged -= Changed;
        lattice.Pause();
        if (viewer.Error.Length > 0) throw new InvalidOperationException(viewer.Error);
        Console.WriteLine($"steps={steps} through={lattice.SelectedGeneration} members={members} counts={counts} seconds={previous / 1000:F2} cpuSeconds={(process.TotalProcessorTime - cpu).TotalSeconds:F2} meanMs={elapsed.Average():F1} p95Ms={elapsed.Order().ElementAt((int)Math.Ceiling(steps * 0.95) - 1):F1} maxMs={elapsed.Max():F1}");
        await Task.Delay(1500);
        Memory("played");
        page.DataContext = null;
        viewer.StopHistoryMonitoring();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(500);
        Memory("away");
        GC.KeepAlive(viewer);
    }
}
