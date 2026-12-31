using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.GridHistory;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private string IndexFolder => Path.Combine(temporary.FullName, "index");

    // The small synthetic summary files below have no Sortopia envelope.
    private static GridHistoryCache SyntheticCache(string folder, string? measure = null) =>
        new(measure, new GridHistoryIndex(null, measure, (path, _) => SHA256.HashData(File.ReadAllBytes(path)), folder));

    [Fact]
    public void Index_reuses_unchanged_batches_and_only_decodes_new_or_changed_files()
    {
        var reads = new List<string>();
        poolSummaryFile Batch(string name, int generation)
        {
            var path = Path.Combine(temporary.FullName, name);
            File.WriteAllText(path, "0");
            return new(path, FuncConvert.FromFunc<CancellationToken, sorterPoolSummarySet>(_ =>
            {
                reads.Add(name);
                return Summary(generation + int.Parse(File.ReadAllText(path)));
            }));
        }
        var first = Batch("first", 0);
        var second = Batch("second", 10);
        var third = Batch("third", 20);
        var cold = SyntheticCache(IndexFolder);
        foreach (var file in new[] { first, second, third }) cold.Read(file, Token);
        Assert.Equal(3, cold.Index!.Writes);
        Assert.Single(Directory.GetFiles(IndexFolder, "*.layout", SearchOption.AllDirectories));
        reads.Clear();

        var warm = SyntheticCache(IndexFolder);
        foreach (var file in new[] { third, second, first }) warm.Read(file, Token);
        Assert.Empty(reads);
        Assert.Equal(3, warm.Index!.Hits);
        Assert.Equal(0, warm.IndexedFiles);
        Assert.Equal(0, warm.Window.Count);
        Assert.Equal(cold.History!.Generations, warm.History!.Generations);
        Assert.Equal(cold.History.Lattice, warm.History.Lattice);
        Assert.Equal(cold.History.Indices, warm.History.Indices);
        Assert.Equal(cold.History.Frames[0].Successful.MissingPools, warm.History.Frames[0].Successful.MissingPools);
        Assert.Equal(cold.History.Bounds, warm.History.Bounds);
        foreach (var (original, saved) in cold.History.Ranges.Zip(warm.History.Ranges))
            Assert.Equal(original.ToCounts(), saved.ToCounts());
        Assert.Equal(10, warm.History.Frames[1].ReadRows(Token)[0].Generation);
        Assert.Equal(new[] { "second" }, reads);
        reads.Clear();

        var originalTime = File.GetLastWriteTimeUtc(second.Path);
        File.WriteAllText(second.Path, "5");
        File.SetLastWriteTimeUtc(second.Path, originalTime);
        File.Delete(third.Path);
        var fourth = Batch("fourth", 30);
        var changed = SyntheticCache(IndexFolder);
        foreach (var file in new[] { first, second, fourth }) changed.Read(file, Token);
        Assert.Equal(new[] { "second", "fourth" }, reads);
        Assert.Equal(1, changed.Index!.Hits);
        Assert.Equal(2, changed.Index.Writes);
        Assert.Equal(new[] { 0, 15, 30 }, changed.History!.Generations);
        Assert.Null(changed.Read(second, Token));
        Assert.Equal(2, reads.Count);
        var otherMeasure = SyntheticCache(IndexFolder, "CeLen(fUnsorted=false, fRefl=false)");
        otherMeasure.Read(first, Token);
        Assert.Equal(0, otherMeasure.Index!.Hits);
        Assert.Equal(1, otherMeasure.IndexedFiles);
    }

    [Fact]
    public void Missing_damaged_or_unwritable_index_is_disposable()
    {
        var path = Path.Combine(temporary.FullName, "summary");
        File.WriteAllText(path, "source");
        var reads = 0;
        var file = new poolSummaryFile(path, FuncConvert.FromFunc<CancellationToken, sorterPoolSummarySet>(_ =>
        {
            reads++;
            return Summary(10, 20);
        }));
        GridHistoryCache Open(string folder)
        {
            var cache = SyntheticCache(folder);
            Assert.Equal(new[] { 10, 20 }, cache.Read(file, Token)!.Generations);
            return cache;
        }
        Assert.Equal(1, Open(IndexFolder).Index!.Writes);
        foreach (var pattern in new[] { "*.idx", "*.layout" })
        {
            var entry = Assert.Single(Directory.GetFiles(IndexFolder, pattern, SearchOption.AllDirectories));
            var bytes = File.ReadAllBytes(entry);
            bytes[^1] ^= 1;
            File.WriteAllBytes(entry, bytes);
            Assert.Equal(1, Open(IndexFolder).Index!.Writes);
            Assert.Equal(1, Open(IndexFolder).Index!.Hits);
        }
        Assert.Equal(3, reads);
        Assert.Equal(0, Open(path).Index!.Writes);
        Assert.Equal(4, reads);
        Assert.Equal("source", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(IndexFolder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void First_open_uses_publication_index_and_fills_a_cancelled_or_unwritable_entry() => GridDispatcher(async () =>
    {
        var store = Store();
        var initial = Summary(0, 5);
        var path = Save(store, initial);
        var next = Summary(10, 15);
        var nextPath = Save(store, next);
        var publisher = new GridHistoryIndex(null, null, GridHistoryStorage.summaryChecksum);
        publisher.IndexPublished(path, initial, Token);
        publisher.IndexPublished(nextPath, next, new CancellationToken(canceled: true));
        Assert.Equal(1, publisher.Writes);
        // A file where a cache directory is expected must not throw into evolution.
        var blocked = new GridHistoryIndex(null, null, GridHistoryStorage.summaryChecksum, path);
        blocked.IndexPublished(nextPath, next, Token);
        Assert.Equal(0, blocked.Writes);
        using var viewer = new FileInspectorPageViewModel(() => { }, _ => null) { GridLocalFolder = null };
        await viewer.OpenFileAsync(temporary.FullName, path);
        Assert.Empty(viewer.Error);
        Assert.Equal(1, viewer.GridIndexHits);
        Assert.Equal(1, viewer.GridIndexWrites);
        Assert.Equal(new[] { 0, 5, 10, 15 }, viewer.Lattice!.Generations);
        Assert.Equal((25d, 45d), (viewer.Lattice.Minimum, viewer.Lattice.Maximum));
        viewer.Lattice.SelectedGeneration = 15;
        await viewer.PendingGridFrame;
        Assert.Equal((25d, 45d), (viewer.Lattice.Minimum, viewer.Lattice.Maximum));
    });

    [Fact]
    public void Copied_results_reuse_the_published_history_with_new_paths_and_timestamps() => GridDispatcher(async () =>
    {
        var store = Store();
        var publisher = new GridHistoryIndex(null, null, GridHistoryStorage.summaryChecksum);
        var first = Summary(0, 5);
        var second = Summary(10, 15);
        var path = Save(store, first);
        var other = Save(store, second);
        publisher.IndexPublished(path, first, Token);
        publisher.IndexPublished(other, second, Token);
        Assert.Equal(2, publisher.Writes);
        var source = Path.GetDirectoryName(path)!;
        var destination = Path.Combine(temporary.FullName, "copy", "data", "results", "SorterPoolSummarySet");
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-5));
        }
        var copy = Path.Combine(destination, Path.GetFileName(path));
        using var viewer = new FileInspectorPageViewModel(() => { }, _ => null) { GridLocalFolder = null };
        await viewer.OpenFileAsync(Path.Combine(temporary.FullName, "copy"), copy);
        Assert.Empty(viewer.Error);
        Assert.Equal(2, viewer.GridIndexHits);
        Assert.Equal(0, viewer.GridIndexWrites);
        Assert.Equal(0, viewer.GridIndexedFiles);
        Assert.Equal(new[] { 0, 5, 10, 15 }, viewer.Lattice!.Generations);

        // Same result identity, new payload. Only its entry must be rebuilt.
        File.Delete(other);
        foreach (var row in second.Rows) row.MinimumCeLength = 1;
        Assert.Equal(other, Save(store, second));
        using var changed = new FileInspectorPageViewModel(() => { }, _ => null) { GridLocalFolder = null };
        await changed.OpenFileAsync(temporary.FullName, path);
        Assert.Empty(changed.Error);
        Assert.Equal(1, changed.GridIndexHits);
        Assert.Equal(1, changed.GridIndexedFiles);
        Assert.Equal(1, changed.GridIndexWrites);
        Assert.Equal((1d, 1d), (changed.Lattice!.Minimum, changed.Lattice.Maximum));
        changed.Lattice.SelectedGeneration = 10;
        await changed.PendingGridFrame;
        Assert.Equal((1d, 1d), (changed.Lattice.Minimum, changed.Lattice.Maximum));
    });

    [Fact]
    public void Unwritable_results_use_local_cache_and_promote_it_when_writable()
    {
        var summary = Summary(0, 5);
        var path = Save(Store(), summary);
        var blocked = Path.Combine(Path.GetDirectoryName(path)!, "GridHistory");
        File.WriteAllText(blocked, "keep");
        var stamp = SummaryStamp.Read(path);
        GridHistoryIndex Open(string? local) => new(local, null, GridHistoryStorage.summaryChecksum);
        Open(IndexFolder).IndexPublished(path, summary, Token);
        Assert.Single(Directory.GetFiles(IndexFolder, "*.idx", SearchOption.AllDirectories));
        Assert.NotNull(Open(IndexFolder).TryRead(path, stamp, Token));
        Assert.Equal("keep", File.ReadAllText(blocked));
        File.Delete(blocked);
        var migrated = Open(IndexFolder);
        Assert.NotNull(migrated.TryRead(path, stamp, Token));
        Assert.Equal(1, migrated.Writes);
        Assert.NotNull(Open(null).TryRead(path, stamp, Token));
    }

    [Fact]
    public void Persisted_history_drives_the_same_grid_histogram_and_highlights_after_a_fresh_open() => GridDispatcher(async () =>
    {
        var store = Store();
        string? path = null;
        for (var index = 0; index < 6; index++)
        {
            var summary = Summary(index * 10, index * 10 + 5);
            foreach (var row in summary.Rows)
            {
                row.SuccessfulCount = 31;
                row.SuccessFraction = 31d / 32;
                row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                    [new(40, 7, 10 + index), new(50, 8, 21 - index)]);
                row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(65, 12, 1)]);
            }
            var file = Save(store, summary);
            path ??= file;
        }
        using var original = new FileInspectorPageViewModel(() => { }, _ => null) { GridLocalFolder = null };
        await original.OpenFileAsync(temporary.FullName, path!);
        Assert.Empty(original.Error);
        Assert.Equal(6, original.GridIndexWrites);
        using var viewer = new FileInspectorPageViewModel(() => { }, _ => null) { GridLocalFolder = null };
        await viewer.OpenFileAsync(temporary.FullName, path!);
        Assert.Empty(viewer.Error);
        Assert.Equal(6, viewer.GridIndexHits);
        Assert.Equal(0, viewer.GridIndexedFiles);
        var map = viewer.Lattice!;
        var movie = viewer.BinMovie!;
        Assert.Equal(original.BinMovie!.AllBounds, movie.AllBounds);
        Assert.Equal(63, movie.FrequencyMaximum);
        movie.SelectBinCommand.Execute(new Point(7, 40));
        foreach (var generation in new[] { 0, 55, 10, 35 })
        {
            map.SelectedGeneration = generation;
            original.Lattice!.SelectedGeneration = generation;
            await Task.WhenAll(viewer.PendingGridFrame, original.PendingGridFrame);
            Assert.Equal(generation, map.SelectedGeneration);
            Assert.Equal(original.Lattice.Cells, map.Cells);
            Assert.Equal(original.Lattice.LegendSteps, map.LegendSteps);
            Assert.Equal(3 * (10 + generation / 10), movie.SelectedBinCount);
            Assert.Equal((30L, 63L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
            Assert.Equal(3, map.HighlightedPoolIds!.Count);
            Assert.InRange(viewer.ResidentGridBatches, 1, 3);
        }
        map.SelectPoolCommand.Execute(map.At(0, 0));
        Assert.Equal((30L, 63L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        movie.SelectedHistogram = "Unsuccessful";
        Assert.Equal((3L, 3L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        Assert.Equal(1, movie.Visits.Counts[new Point(12, 65)]);
    });
}
