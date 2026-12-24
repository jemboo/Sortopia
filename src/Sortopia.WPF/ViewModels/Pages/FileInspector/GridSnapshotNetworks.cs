using System.ComponentModel;
using System.IO;
using Sortopia.FileDb;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

internal sealed record GridSnapshotFile(int Generation, string Path, long Length, DateTime Modified);

public sealed partial class FileInspectorPageViewModel
{
    private IReadOnlyDictionary<int, GridSnapshotFile> gridSnapshotFiles = new Dictionary<int, GridSnapshotFile>();
    private IReadOnlySet<int> gridSnapshotGenerations = new HashSet<int>();
    private ToroidalLatticeViewModel? networkLattice;
    private SorterBinMovieViewModel? networkHistogram;
    private GridSnapshotData? gridSnapshot;
    private GridSnapshotFile? gridLoadedSnapshotFile, gridRequestedSnapshotFile;
    private bool seekingGridGeneration;
    private CancellationTokenSource? gridSnapshotCancellation;
    private readonly SemaphoreSlim gridSnapshotReader = new(1, 1);
    public IReadOnlySet<int> GridSnapshotGenerations => gridSnapshotGenerations;
    public GridNetworkPaneViewModel GridPoolNetworks { get; } = new("Selected pool networks");
    public GridNetworkPaneViewModel GridBinNetworks { get; } = new("Selected bin networks");
    internal Task PendingGridSnapshot { get; private set; } = Task.CompletedTask;
    internal bool HasGridSnapshot => gridSnapshot is not null;

    internal void SetGridGenerationSeeking(bool seeking)
    {
        if (seekingGridGeneration == seeking) return;
        seekingGridGeneration = seeking;
        if (!seeking && gridSeek is null) UpdateGridNetworkSelection();
    }

    private void ConfigureGridNetworks()
    {
        var lattice = IsGridViewer ? Lattice : null;
        var histogram = IsGridViewer ? BinMovie : null;
        if (!ReferenceEquals(networkLattice, lattice))
        {
            if (networkLattice is not null) networkLattice.PropertyChanged -= GridNetworkSelectionChanged;
            networkLattice = lattice;
            if (lattice is not null) lattice.PropertyChanged += GridNetworkSelectionChanged;
        }
        if (!ReferenceEquals(networkHistogram, histogram))
        {
            if (networkHistogram is not null) networkHistogram.PropertyChanged -= GridNetworkSelectionChanged;
            networkHistogram = histogram;
            if (histogram is not null) histogram.PropertyChanged += GridNetworkSelectionChanged;
        }
        OnPropertyChanged(nameof(GridBinSummary));
        UpdateGridNetworkSelection();
    }

    private void GridNetworkSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ToroidalLatticeViewModel.SelectedRegion)) NotifyRegionAnalysis();
        if (args.PropertyName is nameof(SorterBinMovieViewModel.SelectedPosition) or nameof(ToroidalLatticeViewModel.HighlightedPoolIds))
            OnPropertyChanged(nameof(GridBinSummary));
        if (args.PropertyName is "SelectedGeneration" or "SelectedCell" or "SelectedPool" or "SelectedPosition" or "SelectedHistogram")
            UpdateGridNetworkSelection();
    }

    private static GridSnapshotFile[] DiscoverGridSnapshots(string path, CancellationToken token)
    {
        IEnumerable<poolSnapshotFile> files;
        if (string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "runParameters", StringComparison.OrdinalIgnoreCase))
        {
            var item = RunParameterFiles.loadFile(path);
            var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(path)!);
            var store = new SortopiaFileDb(folder, item.ProjectId);
            files = RunOutputFiles.samples(item).Snapshots.Select(pair => new poolSnapshotFile(pair.Item1, store.GetPath(pair.Item2.Reference)));
        }
        else files = FileInspection.listPoolSnapshots(path, token);
        var found = new List<GridSnapshotFile>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(file.Path);
            if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                found.Add(new(file.Generation, info.FullName, info.Length, info.LastWriteTimeUtc));
        }
        return found.OrderBy(file => file.Generation).ToArray();
    }

    private async Task RefreshGridSnapshotsAsync(InspectorFile file, CancellationToken token)
    {
        try
        {
            var files = await Task.Run(() => DiscoverGridSnapshots(file.FullPath, token), token);
            token.ThrowIfCancellationRequested();
            if (GridFile?.FullPath != file.FullPath) return;
            if (!gridSnapshotFiles.Values.OrderBy(value => value.Generation).SequenceEqual(files))
            {
                gridSnapshotFiles = files.ToDictionary(value => value.Generation);
                gridSnapshotGenerations = files.Select(value => value.Generation).ToHashSet();
                OnPropertyChanged(nameof(GridSnapshotGenerations));
            }
            UpdateGridNetworkSelection();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) ClearGridNetworkPanes($"Cannot find saved snapshots: {error.GetBaseException().Message}");
        }
    }

    private void UpdateGridNetworkSelection()
    {
        NotifySnapshotBranch();
        if (gridSuspended || !IsGridViewer || BinMovie is not { } histogram)
        {
            if (gridSnapshot is not null || gridRequestedSnapshotFile is not null) ReleaseGridSnapshot();
            return;
        }
        var generation = Lattice?.SelectedGeneration ?? histogram.SelectedGeneration;
        if (!gridSnapshotFiles.TryGetValue(generation, out var file))
        {
            ReleaseGridSnapshot($"No sorterModels are available for generation {generation:N0}.");
            return;
        }
        var pool = Lattice?.SelectedCell;
        if (pool is null && (histogram.SelectedGeneration != generation || histogram.SelectedPosition is null))
        {
            ReleaseGridSnapshot("Select a pool in the heat map.", "Select a performance bin in the histogram.");
            return;
        }
        if (gridLoadedSnapshotFile != file || gridSnapshot is null)
        {
            if (gridRequestedSnapshotFile == file) return;
            if (seekingGridGeneration)
            {
                ReleaseGridSnapshot($"Generation {generation:N0} has saved models. Release the slider to load them.");
                return;
            }
            ReleaseGridSnapshot($"Loading sorterModels for generation {generation:N0}…");
            PendingGridSnapshot = LoadGridSnapshotAsync(file);
            return;
        }

        if (gridRequestedSnapshotFile is not null && gridRequestedSnapshotFile != file) CancelGridSnapshotLoading();
        var data = gridSnapshot;
        var poolRows = pool is null ? [] : data.Pool(pool.Id);
        GridPoolNetworks.Show(data, poolRows, pool is null ? "Select a pool in the heat map."
            : $"Generation {generation:N0} · ({pool.X}, {pool.Y}) · {poolRows.Count:N0} members");
        if (histogram.SelectedGeneration != generation || histogram.SelectedPosition is not { } position)
        {
            GridBinNetworks.Show(data, [], "Select a performance bin in the histogram.");
            return;
        }
        Guid? poolId = histogram.SelectedPool.Index is { } index
            ? gridDisplayedHistory?.Indices.FirstOrDefault(pair => pair.Value == index).Key ?? Guid.Empty : null;
        var binRows = data.Bin(poolId, histogram.SelectedHistogram == "Successful", (int)position.X, (int)position.Y,
            histogram.RegionPoolIds);
        GridBinNetworks.Show(data, binRows, $"Generation {generation:N0} · {position.X:N0} stages · {position.Y:N0} CEs · {binRows.Count:N0} members");
    }

    private async Task LoadGridSnapshotAsync(GridSnapshotFile file)
    {
        using var request = new CancellationTokenSource();
        gridSnapshotCancellation = request; gridRequestedSnapshotFile = file;
        var acquired = false;
        try
        {
            // A directly browsed summary folder has sibling snapshot/test folders in its project.
            var path = WorkspaceFileInspection.checkedPath(historySource?.ProjectFolder ?? RootFolder, file.Path);
            var testsId = gridDisplayedHistory!.TestsId;
            await gridSnapshotReader.WaitAsync(request.Token); acquired = true;
            var loaded = await Task.Run(() => GridSnapshotData.Read(path, file.Generation, testsId, request.Token), request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(gridSnapshotCancellation, request)) return;
            gridSnapshot = loaded; gridLoadedSnapshotFile = file;
            UpdateGridNetworkSelection();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested && ReferenceEquals(gridSnapshotCancellation, request))
                ClearGridNetworkPanes($"Cannot load generation {file.Generation:N0}: {error.GetBaseException().Message}");
        }
        finally
        {
            if (acquired) gridSnapshotReader.Release();
            if (ReferenceEquals(gridSnapshotCancellation, request)) { gridSnapshotCancellation = null; gridRequestedSnapshotFile = null; }
        }
    }

    private void ClearGridNetworkPanes(string message)
    {
        GridPoolNetworks.Show(null, [], message);
        GridBinNetworks.Show(null, [], message);
    }
    private void CancelGridSnapshotLoading()
    {
        gridSnapshotCancellation?.Cancel(); gridSnapshotCancellation = null; gridRequestedSnapshotFile = null;
        GridPoolNetworks.Cancel(); GridBinNetworks.Cancel();
    }
    private void ReleaseGridSnapshot(string message = "Select a red generation to inspect saved models.", string? binMessage = null)
    {
        CancelGridSnapshotLoading();
        gridSnapshot = null; gridLoadedSnapshotFile = null;
        GridPoolNetworks.Show(null, [], message);
        GridBinNetworks.Show(null, [], binMessage ?? message);
    }
    private void ClearGridSnapshots()
    {
        ReleaseGridSnapshot();
        gridSnapshotFiles = new Dictionary<int, GridSnapshotFile>(); gridSnapshotGenerations = new HashSet<int>();
        OnPropertyChanged(nameof(GridSnapshotGenerations));
    }
}
