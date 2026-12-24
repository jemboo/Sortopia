using System.IO;
using Sortopia.FileDb;
using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed partial class FileInspectorPageViewModel
{
    private Func<string, Guid?, Task>? branchSnapshot;
    private bool branchingSnapshot;
    private bool snapshotBranchDisposed;
    public RelayCommand BranchFromSnapshotCommand { get; private set; } = null!;
    private string? BranchSnapshotPath => IsGridViewer
        ? gridSnapshotFiles.GetValueOrDefault(Lattice?.SelectedGeneration ?? BinMovie?.SelectedGeneration ?? -1)?.Path
        : HasSnapshotMembers && Selected is { } file && Directory.GetParent(file.FullPath)?.Parent?.Name == "results" ? file.FullPath : null;
    public string BranchSnapshotHint => BranchSnapshotPath is null
        ? "Choose a generation with a saved permanent snapshot."
        : "Create an editable evolution branch from this exact snapshot and its matching tests, starting at generation zero.";

    private void InitializeSnapshotBranch(Func<string, Guid?, Task>? action)
    {
        branchSnapshot = action;
        BranchFromSnapshotCommand = new RelayCommand(async () => await BranchFromSnapshotAsync(),
            () => !snapshotBranchDisposed && !IsInspecting && gridSeek is null && !branchingSnapshot && branchSnapshot is not null && BranchSnapshotPath is not null);
    }

    public async Task BranchFromSnapshotAsync()
    {
        if (!BranchFromSnapshotCommand.CanExecute(null) || BranchSnapshotPath is not { } path) return;
        branchingSnapshot = true;
        NotifySnapshotBranch();
        BinMovie?.Pause(); Lattice?.Pause();
        try
        {
            Guid? runId = ProducingRun?.Target?.RunId;
            if (IsGridViewer && GridFile is { } file && Path.GetFileName(Path.GetDirectoryName(file.FullPath)) == "runParameters")
                runId = RunParameterFiles.loadFile(file.FullPath).RunId;
            await branchSnapshot!(path, runId);
        }
        catch (Exception error) { Error = $"Cannot branch from this snapshot. {error.GetBaseException().Message}"; }
        finally { branchingSnapshot = false; NotifySnapshotBranch(); }
    }

    private void NotifySnapshotBranch()
    {
        if (snapshotBranchDisposed) return;
        BranchFromSnapshotCommand?.RaiseCanExecuteChanged();
        NotifyRegionAnalysis();
        OnPropertyChanged(nameof(BranchSnapshotHint));
    }
}
