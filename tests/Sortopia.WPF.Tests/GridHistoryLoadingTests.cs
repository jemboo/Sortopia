using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private static void GridDispatcher(Func<Task> action) => Sta(() =>
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        Exception? failure = null;
        dispatcher.BeginInvoke(async () =>
        {
            try { await action(); }
            catch (Exception error) { failure = error; }
            finally { dispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    });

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
