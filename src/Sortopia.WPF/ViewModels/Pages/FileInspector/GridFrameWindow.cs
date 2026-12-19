using Sortopia.Evaluation.Sgd;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

/// <summary>Keep the displayed batch and at most two neighbors. A large batch can run alone.</summary>
internal sealed class GridFrameWindow(long budget = 128L << 20)
{
    private readonly Lock gate = new();
    private readonly HashSet<PoolRowPage> resident = [];
    private PoolRowPage? current;
    internal int Count { get { lock (gate) return resident.Count; } }

    // The loader may index a new file while a previously published frame is still on screen.
    // Never evict the displayed page from the background thread, including during replacement.
    internal void Index(PoolSummaryFrames? batch, PoolSummaryFrames? history, CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (batch?.Frames.FirstOrDefault()?.Page is { Resident: not null } page) resident.Add(page);
            if (history is not null)
                foreach (var frame in history.Frames)
                    if (frame.Page is { Resident: not null } available) resident.Add(available);
            Trim(history, current ?? history?.Frames.FirstOrDefault()?.Page);
        }
    }

    private static IEnumerable<PoolRowPage> Nearby(PoolSummaryFrames history, PoolRowPage page)
    {
        var frames = history.Frames;
        var i = Array.FindIndex(frames, frame => frame.Page == page);
        if (i < 0) yield break;
        var next = frames.Skip(i + 1).Select(frame => frame.Page!).Where(candidate => candidate != page).Distinct().Take(2).ToArray();
        if (next.Length > 0) yield return next[0];
        if (i > 0) yield return frames[i - 1].Page!;
        else if (next.Length > 1) yield return next[1];
    }

    private void Trim(PoolSummaryFrames? history, PoolRowPage? focus)
    {
        var keep = new HashSet<PoolRowPage>();
        if (focus is not null)
        {
            keep.Add(focus);
            var remaining = budget - focus.EstimatedBytes;
            if (history is not null)
                foreach (var page in Nearby(history, focus))
                    if (page.Resident is not null && page.EstimatedBytes <= remaining && keep.Add(page))
                        remaining -= page.EstimatedBytes;
        }
        foreach (var page in resident)
            if (!keep.Contains(page)) page.Resident = null;
        resident.IntersectWith(keep);
    }

    // All changes of focus run on the UI thread. Never hold the window lock for file IO.
    internal bool Focus(PoolSummaryFrames history, int index, sgdPoolStatistics[][]? loaded = null)
    {
        lock (gate)
        {
            var page = history.Frames[index].Page!;
            page.Resident ??= loaded;
            if (page.Resident is null) return false;
            if (current == page) return true;
            current = page;
            resident.Add(page);
            Trim(history, page);
            return true;
        }
    }

    internal PoolRowPage[] MissingNeighbors(PoolSummaryFrames history)
    {
        lock (gate)
        {
            if (current is null) return [];
            var remaining = budget - current.EstimatedBytes;
            var result = new List<PoolRowPage>();
            foreach (var page in Nearby(history, current).Distinct())
            {
                if (page.EstimatedBytes > remaining) continue;
                remaining -= page.EstimatedBytes;
                if (page.Resident is null) result.Add(page);
            }
            return result.ToArray();
        }
    }

    internal void Prefetch(PoolSummaryFrames history, PoolRowPage page, CancellationToken token)
    {
        var data = page.Read(token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            page.Resident = data;
            resident.Add(page);
            Trim(history, current);
        }
    }

    internal void Clear()
    {
        lock (gate)
        {
            current = null;
            Trim(null, null);
        }
    }
}
