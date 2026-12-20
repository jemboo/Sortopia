using System.IO;
using System.Windows.Threading;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.GridHistory;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

/// <summary>Index one history. File readers can share a mutable layout, so serialize decoding.</summary>
internal sealed class GridHistoryCache(string? measureText = null, GridHistoryIndex? index = null)
{
    private readonly Lock reader = new();
    internal GridFrameWindow Window { get; } = new();
    internal GridHistoryIndex? Index { get; } = index;
    internal int IndexedFiles { get; private set; }
    private readonly sorterEvalMeasure? measure = measureText is null ? null : SorterEvalMeasure.fromCompactStringOpt(measureText)?.Value;
    private sealed record Batch(poolSummaryFile File, SummaryStamp Stamp, PoolSummaryFrames Frames);
    private readonly Dictionary<string, Batch> batches = new(StringComparer.OrdinalIgnoreCase);
    internal PoolSummaryFrames? History { get; private set; }
    internal int Count => batches.Count;
    internal IEnumerable<poolSummaryFile> KnownFiles => batches.Values.Select(batch => batch.File).ToArray();
    internal PoolSummaryFrames? Read(poolSummaryFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var stamp = SummaryStamp.Read(file.Path);
        if (batches.TryGetValue(file.Path, out var previous) && previous.Stamp == stamp) return null;
        sorterPoolSummarySet Decode(CancellationToken ct)
        {
            lock (reader)
            {
                ct.ThrowIfCancellationRequested();
                if (stamp != SummaryStamp.Read(file.Path)) throw new IOException("The summary changed. Refresh its history.");
                var summary = file.Read.Invoke(ct);
                if (stamp != SummaryStamp.Read(file.Path)) throw new IOException("The summary changed while it was being read.");
                return summary;
            }
        }
        sgdPoolStatistics[][] Reload(CancellationToken ct) => GridIndexBatch.GroupRows(Decode(ct), ct, measure);
        var entry = Index?.TryRead(file.Path, stamp, token);
        sgdPoolStatistics[][]? rows = null;
        if (entry is null)
        {
            var summary = Decode(token);
            rows = GridIndexBatch.GroupRows(summary, token, measure);
            entry = GridIndexEntry.Build(summary, rows, token, History?.Lattice, History?.Indices);
        }
        var frames = PoolSummaryFrames.FromIndex(entry, token, Reload, rows, History);
        var history = previous is null ? PoolSummaryFrames.Merge(History, frames, token)
            : Combine(batches.Where(pair => !StringComparer.OrdinalIgnoreCase.Equals(pair.Key, file.Path)).Select(pair => pair.Value.Frames).Append(frames), token);
        token.ThrowIfCancellationRequested();
        if (stamp != SummaryStamp.Read(file.Path)) throw new IOException("The summary changed while it was being read; it will be retried.");
        if (rows is not null)
        {
            Index?.Save(file.Path, stamp, entry, token);
            IndexedFiles++;
        }
        Window.Index(frames, history, token);
        batches[file.Path] = new(file, stamp, frames);
        History = history;
        return history;
    }
    internal bool RemoveMissing(ISet<string> seen, bool parameterHistory, CancellationToken token)
    {
        var removed = batches.Keys.Where(path => !seen.Contains(path) && (parameterHistory || !File.Exists(path))).ToArray();
        if (removed.Length == 0) return false;
        var remaining = batches.Where(pair => !removed.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)).ToArray();
        var history = Combine(remaining.Select(pair => pair.Value.Frames), token);
        token.ThrowIfCancellationRequested();
        Window.Index(null, history, token);
        foreach (var path in removed) batches.Remove(path);
        History = history;
        return true;
    }
    private static PoolSummaryFrames? Combine(IEnumerable<PoolSummaryFrames> frames, CancellationToken token)
    {
        PoolSummaryFrames? combined = null;
        foreach (var frame in frames) combined = PoolSummaryFrames.Merge(combined, frame, token);
        return combined;
    }
}

public sealed partial class FileInspectorPageViewModel
{
    internal string? GridLocalFolder { get; init; } = GridHistoryIndex.DefaultFolder;
    internal string? GridIndexFolder { get; init; }
    internal int GridIndexHits => gridHistoryCache?.Index?.Hits ?? 0;
    internal int GridIndexWrites => gridHistoryCache?.Index?.Writes ?? 0;
    internal int GridIndexedFiles => gridHistoryCache?.IndexedFiles ?? 0;
    private GridHistoryCache? gridHistoryCache;
    private PoolSummaryFrames? gridDisplayedHistory;
    private CancellationTokenSource? gridLoadCancellation;
    private readonly SemaphoreSlim gridHistoryReader = new(1, 1);
    private int gridFilesLoaded;
    public bool IsLoadingGridHistory => gridLoadCancellation is not null;
    private string GridLoadingStatus => IsLoadingGridHistory ? $" · Loading summary files… {gridFilesLoaded:N0} loaded" : "";

    private async Task LoadGridHistoryAsync(InspectorFile file, CancellationToken cancellationToken)
    {
        gridLoadCancellation?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        gridLoadCancellation = request;
        var token = request.Token;
        var measure = GridFile?.Values.GetValueOrDefault("SorterEvalMeasure");
        var cache = gridHistoryCache ??= new(measure,
            new GridHistoryIndex(GridLocalFolder, measure, GridHistoryStorage.summaryChecksum, GridIndexFolder));
        gridFilesLoaded = cache.Count;
        OnPropertyChanged(nameof(IsLoadingGridHistory)); NotifyGridHeader();
        var parameters = string.Equals(Path.GetFileName(Path.GetDirectoryName(file.FullPath)), "runParameters", StringComparison.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var acquired = false;
        IEnumerable<poolSummaryFile> Files()
        {
            if (parameters)
            {
                var item = RunParameterFiles.loadFile(file.FullPath);
                var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(file.FullPath)!);
                foreach (var batch in RunOutputFiles.summaryFiles(folder, item, token)) yield return batch;
            }
            else
            {
                using var source = FileInspection.poolSummaryFiles(file.FullPath, token).GetEnumerator();
                if (source.MoveNext()) yield return source.Current;
                // Known files must still report corruption even if their headers are no longer discoverable.
                foreach (var batch in cache.KnownFiles.Where(batch => File.Exists(batch.Path))) yield return batch;
                while (source.MoveNext()) yield return source.Current;
            }
        }
        try
        {
            await gridHistoryReader.WaitAsync(token);
            acquired = true;
            // A read may finish just as the page unloads. Publish that cached batch on return.
            if (!gridSuspended && cache.History is { } loaded && !ReferenceEquals(loaded, gridDisplayedHistory))
                await PublishGridHistoryAsync(loaded, token);
            using var files = Files().GetEnumerator();
            var snapshotsDiscovered = false;
            while (await Task.Run(files.MoveNext, token))
            {
                token.ThrowIfCancellationRequested();
                var batch = files.Current;
                if (!seen.Add(batch.Path)) continue;
                try
                {
                    var hits = GridIndexHits;
                    var history = await Task.Run(() => cache.Read(batch, token), token);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(gridLoadCancellation, request)) return;
                    // Make the first frame interactive immediately. Group subsequent disk hits
                    // so a warm open doesn't redraw thousands of cells for every index entry.
                    if (history is not null && !gridSuspended && (gridDisplayedHistory is null || hits == GridIndexHits))
                        await PublishGridHistoryAsync(history, token);
                    if (!snapshotsDiscovered)
                    {
                        await RefreshGridSnapshotsAsync(file, token);
                        snapshotsDiscovered = true;
                    }
                    gridFilesLoaded = cache.Count;
                    NotifyGridHeader();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    failures.Add($"{Path.GetFileName(batch.Path)}: {error.GetBaseException().Message}");
                    Error = $"Some summary files could not be loaded. Available generations remain usable. {failures[^1]}";
                }
                if (SynchronizationContext.Current is DispatcherSynchronizationContext)
                    await Dispatcher.Yield(DispatcherPriority.Background);
            }
            // Recheck stamps and deletions first. The selected file may have changed while away.
            if (await Task.Run(() => cache.RemoveMissing(seen, parameters, token), token) || gridSuspended
                || !ReferenceEquals(cache.History, gridDisplayedHistory))
            {
                token.ThrowIfCancellationRequested();
                CancelGridPrefetch();
                await PublishGridHistoryAsync(cache.History, token);
            }
            token.ThrowIfCancellationRequested();
            if (!snapshotsDiscovered) await RefreshGridSnapshotsAsync(file, token);
            Error = failures.Count == 0 ? "" : $"{failures.Count:N0} summary files could not be loaded. Available generations remain usable. {failures[0]}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (acquired) gridHistoryReader.Release();
            if (ReferenceEquals(gridLoadCancellation, request))
            {
                gridLoadCancellation = null;
                OnPropertyChanged(nameof(IsLoadingGridHistory)); NotifyGridHeader();
            }
        }
    }
}
