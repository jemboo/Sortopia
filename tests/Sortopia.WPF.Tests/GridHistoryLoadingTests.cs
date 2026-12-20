using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.GridHistory;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private static void GridDispatcher(Func<Task> action) => WpfTestThread.RunWithDispatcher(action);

    [Fact]
    public void Grid_is_interactive_after_the_selected_file_before_remaining_files_finish() => GridDispatcher(async () =>
    {
        var store = Store();
        var path = Save(store, Summary(0, 10, 20, 30));
        Save(store, Summary(5, 40));
        Save(store, Summary(50));
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        var browser = new FileInspectorPage { DataContext = model };
        var observedPartial = false;
        var inputWhileLoading = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.GridHistoryStatus) || model.Lattice is not { } lattice || observedPartial) return;
            observedPartial = true;
            Assert.True(model.IsLoadingGridHistory);
            Assert.Equal(new[] { 0, 10, 20, 30 }, lattice.Generations);
            browser.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            lattice.SelectedGeneration = 10;
            lattice.SelectPoolCommand.Execute(lattice.At(3, 0));
            lattice.PlayPauseCommand.Execute(null);
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                inputWhileLoading = model.IsLoadingGridHistory;
                lattice.SelectedColorScale = "Selected generation";
            }));
        };
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.True(observedPartial); Assert.True(inputWhileLoading);
        Assert.False(model.IsLoadingGridHistory); Assert.Empty(model.Error);
        Assert.Equal(new[] { 0, 5, 10, 20, 30, 40, 50 }, model.Lattice!.Generations);
        Assert.True(model.Lattice.IsPlaying);
        Assert.Equal(10, model.Lattice.SelectedGeneration); Assert.Equal(10, model.BinMovie!.SelectedGeneration);
        Assert.Equal(1, model.BinMovie.SelectedPool.Index);
        Assert.Equal("Selected generation", model.Lattice.SelectedColorScale);
        var sameLattice = model.Lattice;
        var sameMovie = model.BinMovie;
        await model.RefreshAsync();
        Assert.Same(sameLattice, model.Lattice); Assert.Same(sameMovie, model.BinMovie);
        Assert.Equal(10, model.Lattice.SelectedGeneration); Assert.True(model.Lattice.IsPlaying);
    });

    [Fact]
    public void Leaving_during_loading_cancels_remaining_files_and_cannot_replace_the_next_file() => GridDispatcher(async () =>
    {
        var store = Store();
        var first = Save(store, Summary(0, 10));
        Save(store, Summary(20, 30));
        var cancelled = false;
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.GridHistoryStatus) || model.Lattice is null || cancelled) return;
            cancelled = true;
            model.Cancel();
        };
        await model.OpenFileAsync(temporary.FullName, first);
        Assert.True(cancelled); Assert.False(model.IsLoadingGridHistory);
        Assert.Equal(new[] { 0, 10 }, model.Lattice!.Generations);
        var unrelated = Save(store, Summary(100), repl: 1);
        await model.OpenFileAsync(temporary.FullName, unrelated);
        Assert.Equal(new[] { 100 }, model.Lattice!.Generations);
        Assert.Empty(model.Error);
    });

    [Fact]
    public void Grid_cache_reuses_unchanged_files_and_frames_and_keeps_good_history_after_a_bad_file()
    {
        var path = Path.Combine(temporary.FullName, "batch.msgpack");
        File.WriteAllText(path, "first");
        var reads = 0;
        var summary = Summary(0, 10);
        var file = new poolSummaryFile(path, FuncConvert.FromFunc<CancellationToken, sorterPoolSummarySet>(_ => { reads++; return summary; }));
        var cache = new GridHistoryCache();
        var first = cache.Read(file, Token)!;
        Assert.Null(cache.Read(file, Token)); Assert.Equal(1, reads);
        var secondPath = Path.Combine(temporary.FullName, "second.msgpack");
        File.WriteAllText(secondPath, "second");
        var second = new poolSummaryFile(secondPath, FuncConvert.FromFunc<CancellationToken, sorterPoolSummarySet>(_ => Summary(10, 20)));
        var extended = cache.Read(second, Token)!;
        Assert.Same(first.Frames[0], extended.Frames[0]);
        Assert.Same(first.Frames[0].Successful, extended.Frames[0].Successful);
        File.WriteAllText(path, "changed");
        summary = new(Guid.NewGuid(), Summary(0, 10).Rows, Summary(0).Lattice);
        Assert.Throws<InvalidOperationException>(() => cache.Read(file, Token));
        Assert.Same(extended, cache.History); Assert.Equal(2, cache.Count);
        summary = Summary(0, 5, 10);
        Assert.Equal(new[] { 0, 5, 10, 20 }, cache.Read(file, Token)!.Generations);
        File.Delete(secondPath);
        Assert.True(cache.RemoveMissing(new HashSet<string> { path }, false, Token));
        Assert.Equal(new[] { 0, 5, 10 }, cache.History!.Generations);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => cache.Read(file, cancelled.Token));
    }

    [Fact]
    public void Paged_history_updates_both_color_ranges_and_preserves_selections_across_seeks_and_return() => GridDispatcher(async () =>
    {
        var store = Store();
        string? path = null;
        for (var i = 0; i < 10; i++)
        {
            var summary = Summary(i * 10, i * 10 + 5);
            foreach (var row in summary.Rows)
            {
                var count = i == 7 ? 32 : i + 1;
                row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(count == 32
                    ? [new(40, 7, 32)] : [new(40, 7, count), new(45, 8, 32 - count)]);
                row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
            }
            var file = Save(store, summary);
            path ??= file;
        }
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path!);
        Assert.Empty(model.Error);
        var map = model.Lattice!;
        var movie = model.BinMovie!;
        Assert.Equal(20, map.Generations.Count);
        Assert.InRange(model.ResidentGridBatches, 1, 3);
        Assert.Equal((3L, 93L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        map.SelectPoolCommand.Execute(map.At(3, 0));
        Assert.Equal((1L, 31L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        map.PlaybackSpeed = 4;
        map.SelectedMetric = map.Metrics[2];
        var bin = new Point(7, 40);
        movie.SelectBinCommand.Execute(bin);
        map.SelectedGeneration = 95;
        var staleSeek = model.PendingGridFrame;
        map.SelectedGeneration = 0;
        await staleSeek;
        Assert.Equal(0, map.SelectedGeneration);
        Assert.Equal(0, movie.SelectedGeneration);
        foreach (var generation in new[] { 95, 25, 0, 55, 75 })
        {
            map.SelectedGeneration = generation;
            await model.PendingGridFrame;
            Assert.Equal(generation, map.SelectedGeneration);
            Assert.Equal(generation, movie.SelectedGeneration);
            Assert.Equal((20 + generation) / 2, map.SelectedCell!.Value);
            Assert.Equal((10 + generation) / 2, map.Minimum);
            Assert.Equal((30 + generation) / 2, map.Maximum);
            var expected = generation == 75 ? (32L, 32L) : (generation / 10 + 1L, 31L - generation / 10);
            Assert.Equal(expected, (movie.FrequencyMinimum, movie.FrequencyMaximum));
            Assert.Equal(generation == 75 ? new Rect(7, 40, 0, 0) : new Rect(7, 40, 1, 5), movie.AllBounds);
            Assert.Equal(bin, movie.SelectedPosition);
            Assert.Equal(PoolId(1), Assert.Single(map.HighlightedPoolIds!));
            Assert.InRange(model.ResidentGridBatches, 1, 3);
        }
        Assert.Equal(32, movie.SelectedBinCount);
        map.SelectedGeneration = 0;
        var interrupted = model.PendingGridFrame;
        model.StopHistoryMonitoring();
        await interrupted;
        Assert.Equal(0, model.ResidentGridBatches);
        await model.OpenFileAsync(temporary.FullName, path!);
        Assert.Empty(model.Error);
        Assert.Same(map, model.Lattice);
        Assert.Equal(75, map.SelectedGeneration);
        Assert.Equal((42d, 52d), (map.Minimum, map.Maximum));
        Assert.Equal((32L, 32L), (movie.FrequencyMinimum, movie.FrequencyMaximum));
        Assert.Equal(4, map.PlaybackSpeed);
        Assert.Equal(map.Metrics[2], map.SelectedMetric);
        Assert.Equal(bin, movie.SelectedPosition);
        Assert.Equal(PoolId(1), Assert.Single(map.HighlightedPoolIds!));
        map.SelectedGeneration = 95;
        await model.PendingGridFrame;
        map.PlayPauseCommand.Execute(null);
        // A tick during the return read must not treat the previous last frame as end of playback.
        if (!model.PendingGridFrame.IsCompleted) map.AdvanceFrame();
        await model.PendingGridFrame;
        Assert.True(map.IsPlaying);
        Assert.Equal(0, map.SelectedGeneration);
        Assert.Equal(0, movie.SelectedGeneration);
        map.Pause();
    });

    [Fact]
    public void Returning_after_the_displayed_file_was_deleted_falls_back_to_the_previous_generation() => GridDispatcher(async () =>
    {
        var store = Store();
        var path = Save(store, Summary(0, 10));
        var removed = Save(store, Summary(20, 30));
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path);
        model.Lattice!.SelectedGeneration = 30;
        model.StopHistoryMonitoring();
        File.Delete(removed);
        Save(store, Summary(40, 50));
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.Empty(model.Error);
        Assert.Equal(new[] { 0, 10, 40, 50 }, model.Lattice.Generations);
        Assert.Equal(10, model.Lattice.SelectedGeneration);
        Assert.Equal(10, model.BinMovie!.SelectedGeneration);
        Assert.Equal(20, model.Lattice.At(0, 0)!.Value);
    });

    [Fact]
    public void Window_budget_allows_an_oversize_current_batch_alone()
    {
        var summary = Summary(0, 10);
        var index = PoolSummaryFrames.FromValidated(summary, Token, reload: ct => GridIndexBatch.GroupRows(summary, ct, null));
        var other = Summary(20, 30);
        var next = PoolSummaryFrames.FromValidated(other, Token, reload: ct => GridIndexBatch.GroupRows(other, ct, null));
        var history = PoolSummaryFrames.Merge(index, next, Token);
        var window = new GridFrameWindow(1);
        window.Index(index, history, Token);
        Assert.True(window.Focus(history, 0));
        Assert.Equal(1, window.Count);
        Assert.Empty(window.MissingNeighbors(history));
        Assert.False(window.Focus(history, 2));
        var page = history.Frames[2].Page!;
        Assert.True(window.Focus(history, 2, page.Read(Token)));
        Assert.Null(index.Frames[0].Page!.Resident);
        Assert.Equal(1, window.Count);
        window.Clear();
        Assert.Null(page.Resident);
    }

    [Fact]
    public async Task Conflicting_later_batches_do_not_hide_the_selected_history()
    {
        var store = Store();
        var path = Save(store, Summary(0, 10));
        var conflicting = Summary(0); conflicting.Rows[0].MeanScore++;
        Save(store, conflicting);
        Save(store, Summary(20));
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.Equal(new[] { 0, 10, 20 }, model.Lattice!.Generations);
        Assert.Contains("conflicting samples", model.Error);
        Assert.False(model.IsLoadingGridHistory);
    }
}
