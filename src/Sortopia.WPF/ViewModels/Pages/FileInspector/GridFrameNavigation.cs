using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed partial class FileInspectorPageViewModel : IPoolFrameNavigation
{
    bool IPoolFrameNavigation.IsSeeking => gridSeek is not null;
    bool IPoolFrameNavigation.CanAdvance => gridSeek is null && PendingGridCapture.IsCompleted;
    internal event Action? GridPlaybackFrameReady;
    void IPoolFrameNavigation.PlaybackFrameReady()
    {
        // Starting from the end can require an asynchronous rewind. SetFrame
        // will signal again when the first generation has actually loaded.
        if (gridSeek is null) GridPlaybackFrameReady?.Invoke();
    }

    internal Task PendingGridCapture { get; set; } = Task.CompletedTask;
    internal int? GridGeneration => Lattice?.SelectedGeneration ?? BinMovie?.SelectedGeneration;
    private bool gridSuspended;
    private CancellationTokenSource? gridSeek, gridPrefetch;
    private int? requestedGeneration;
    private PoolRowPage? prefetchOrigin;
    internal Task PendingGridFrame { get; private set; } = Task.CompletedTask;
    internal int ResidentGridBatches => gridHistoryCache?.Window.Count ?? 0;

    private async Task PublishGridHistoryAsync(PoolSummaryFrames? history, CancellationToken token)
    {
        var window = gridHistoryCache!.Window;
        if (history is not null)
        {
            while (true)
            {
                var selected = Lattice?.SelectedGeneration ?? BinMovie?.SelectedGeneration ?? history.Generations[0];
                var index = Math.Max(0, Array.FindLastIndex(history.Generations, generation => generation <= selected));
                if (window.Focus(history, index)) break;
                var rows = await Task.Run(() => history.Frames[index].Page!.Read(token), token);
                token.ThrowIfCancellationRequested();
                // A manual seek or a playback tick can arrive while a replacement file is being read.
                if ((Lattice?.SelectedGeneration ?? BinMovie?.SelectedGeneration ?? selected) != selected) continue;
                window.Focus(history, index, rows);
                break;
            }
        }
        else window.Clear();
        gridSuspended = false;
        UpdatePreparedSummaryViews(history);
        if (gridSuspended || token.IsCancellationRequested) return;
        if (Lattice is not null) Lattice.Navigation = this;
        if (BinMovie is not null) BinMovie.Navigation = this;
        if (history is not null) PrefetchNeighbors(history, Lattice?.SelectedFrameIndex ?? BinMovie!.SelectedFrameIndex);
    }

    // Both playback controls enter here before changing their selection. A cache miss leaves
    // the old frame fully interactive until the entire new batch can be published together.
    bool IPoolFrameNavigation.RequestFrame(int index)
    {
        if (gridSuspended || gridDisplayedHistory is not { } history || gridHistoryCache is not { } cache) return false;
        var frame = history.Frames[index];
        if (requestedGeneration == frame.Generation) return false;
        CancelGridSeek();
        if (cache.Window.Focus(history, index))
        {
            PrefetchNeighbors(history, index);
            return true;
        }
        CancelGridPrefetch();
        PendingGridFrame = SeekGridAsync(cache, frame);
        return false;
    }

    private async Task SeekGridAsync(GridHistoryCache cache, PoolSummaryFrame target)
    {
        using var request = new CancellationTokenSource();
        gridSeek = request;
        requestedGeneration = target.Generation;
        NotifySnapshotBranch();
        try
        {
            var rows = await Task.Run(() => target.Page!.Read(request.Token), request.Token);
            if (request.IsCancellationRequested || gridDisplayedHistory is not { } history) return;
            var index = Array.BinarySearch(history.Generations, target.Generation);
            if (index < 0) return;
            gridSeek = null;
            requestedGeneration = null;
            if (history.Frames[index] == target) cache.Window.Focus(history, index, rows);
            if (Lattice is not null) Lattice.SetFrame(index);
            else BinMovie?.SetFrame(index);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
            {
                Lattice?.Pause(); BinMovie?.Pause();
                Error = $"Cannot read generation {target.Generation:N0}. {error.GetBaseException().Message}";
            }
        }
        finally
        {
            if (gridSeek == request) { gridSeek = null; requestedGeneration = null; NotifySnapshotBranch(); }
        }
    }

    private void PrefetchNeighbors(PoolSummaryFrames history, int index)
    {
        var page = history.Frames[index].Page!;
        if (prefetchOrigin == page) return;
        CancelGridPrefetch();
        prefetchOrigin = page;
        var window = gridHistoryCache!.Window;
        var missing = window.MissingNeighbors(history);
        if (missing.Length != 0) _ = PrefetchAsync(window, history, missing);
    }

    private async Task PrefetchAsync(GridFrameWindow window, PoolSummaryFrames history, PoolRowPage[] pages)
    {
        using var request = new CancellationTokenSource();
        gridPrefetch = request;
        try
        {
            foreach (var page in pages)
                await Task.Run(() => window.Prefetch(history, page, request.Token), request.Token);
        }
        // Speculative reads never replace the visible frame. A foreground seek retries and reports errors.
        catch (Exception) { }
        finally { if (gridPrefetch == request) gridPrefetch = null; }
    }

    private void CancelGridSeek()
    {
        if (gridSeek is null) return;
        gridSeek.Cancel();
        gridSeek = null;
        requestedGeneration = null;
        NotifySnapshotBranch();
    }

    private void CancelGridPrefetch()
    {
        gridPrefetch?.Cancel();
        gridPrefetch = null;
        prefetchOrigin = null;
    }
}
