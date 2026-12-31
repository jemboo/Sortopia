using System.IO;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

internal sealed record RegionMutationSource(mergedSorterPool Parents, sortableTests Tests, parameterSet Settings)
{
    internal FSharpOption<poolSelectionMeasures>? Measures { get; } = ReadMeasures(Settings);

    private static FSharpOption<poolSelectionMeasures>? ReadMeasures(parameterSet settings)
    {
        if (settings.TryFind(ParamKeys.sorterEvalLKey) is not null || settings.TryFind(ParamKeys.sorterEvalRKey) is not null)
            return FSharpOption<poolSelectionMeasures>.Some(EvolutionSampling.measures(settings));
        // Older snapshots without a usable measure still support hash comparisons.
        return settings.TryFind(ParamKeys.sorterEvalMeasureKey)?.Value is { } text &&
            SorterEvalFunctions.fromCompactStringOpt(text) is { } measure
            ? FSharpOption<poolSelectionMeasures>.Some(PoolSelectionMeasures.uniform(measure.Value)) : null;
    }

    internal static RegionMutationSource Read(string root, GridSnapshotFile file, Guid testsId,
        IReadOnlySet<Guid> ids, GridSnapshotData? cached, CancellationToken token)
    {
        var path = WorkspaceFileInspection.checkedPath(root, file.Path);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Length || info.LastWriteTimeUtc != file.Modified)
            throw new InvalidOperationException("The snapshot changed. Refresh the grid and select the generation again.");
        var snapshot = cached?.Snapshot ?? FileInspection.loadPoolSnapshot(path, token);
        if (snapshot.Generation != file.Generation || snapshot.TestsId != testsId)
            throw new InvalidOperationException("The snapshot generation or test identity does not match the selected summary.");
        var parents = PoolMutationAnalysis.merge(snapshot, ids, token);
        var settings = parameterSet.fromBindings(FileInspection.readDataQuery(path, token).Parameters);
        // Reject missing or incompatible settings before offering the editor.
        SgdFunctions.modelMutator(settings, parents.Pool.Members[0].Model);
        var tests = cached?.Tests ?? FileInspection.loadPoolTests(path, snapshot, token);
        return new(parents, tests, settings);
    }
}

public sealed partial class FileInspectorPageViewModel
{
    private PoolAnalysisPageViewModel? poolAnalysis;
    public PoolAnalysisPageViewModel? PoolAnalysis
    {
        get => poolAnalysis;
        private set
        {
            if (!SetProperty(ref poolAnalysis, value)) return;
            OnPropertyChanged(nameof(IsPoolAnalysis));
            NotifyRegionAnalysis();
        }
    }
    public bool IsPoolAnalysis => PoolAnalysis is not null;
    public RelayCommand AnalyzeRegionCommand { get; private set; } = null!;
    public string AnalyzeRegionHint => RegionAnalysisUnavailable ??
        "Merge every member in the rectangle, including unsuccessful sorters, and analyze independent mutations.";

    private string? RegionAnalysisUnavailable =>
        !IsGridViewer || Lattice?.RegionPoolIds is not { } ids ? "Drag a rectangle on the heat map first." :
        ids.Count == 0 ? "The selected region contains no pools." :
        snapshotBranchDisposed || IsPoolAnalysis || gridSuspended || IsInspecting || gridSeek is not null || gridDisplayedHistory is null
            ? "Wait for the selected generation to load." :
        BranchSnapshotPath is null ? "Choose a generation with a saved snapshot (marked in red)." : null;

    private void NotifyRegionAnalysis()
    {
        AnalyzeRegionCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(AnalyzeRegionHint));
    }

    private void OpenRegionAnalysis()
    {
        if (Lattice is not { SelectedRegion: { } area, RegionPoolIds: { } ids } lattice ||
            gridDisplayedHistory is not { } history || !gridSnapshotFiles.TryGetValue(lattice.SelectedGeneration, out var file)) return;
        lattice.Pause();
        BinMovie?.Pause();
        var cached = file == gridLoadedSnapshotFile ? gridSnapshot : null;
        ReleaseGridSnapshot();
        var root = historySource?.ProjectFolder ?? RootFolder;
        var title = $"Generation {file.Generation:N0}  ·  X {area.X}–{area.X + area.Width - 1}  ·  Y {area.Y}–{area.Y + area.Height - 1}  ·  {ids.Count:N0} pools";
        var page = new PoolAnalysisPageViewModel(title, GridFile!.FullPath, CloseRegionAnalysis);
        PoolAnalysis = page;
        page.Load(async token =>
        {
            await gridSnapshotReader.WaitAsync(token);
            try { return await Task.Run(() => RegionMutationSource.Read(root, file, history.TestsId, ids, cached, token), token); }
            finally { gridSnapshotReader.Release(); }
        });
    }

    private void CloseRegionAnalysis()
    {
        PoolAnalysis?.Dispose();
        PoolAnalysis = null;
        UpdateGridNetworkSelection();
    }
}
