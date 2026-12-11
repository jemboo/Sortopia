using System.IO;
using System.Text.Json;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record GridFileInfo(string FullPath, string ProjectName, string FunctionName, string Parameters, string Generations)
{
    public string FileName => Path.GetFileName(FullPath);

    internal static GridFileInfo? Read(string path, dataFileInspection inspection)
    {
        if (inspection.Json.Length == 0) return null;
        using var json = JsonDocument.Parse(inspection.Json);
        var data = json.RootElement;
        if (!data.TryGetProperty("FunctionName", out var function)) return null;
        var name = function.GetString() ?? "";
        if (!name.StartsWith("sorter-sgd.toroidal-standard.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal-scan.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal-diffuse.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal.", StringComparison.Ordinal)) return null;
        var parameters = inspection.Kind == "Run parameters";
        if (!parameters && (inspection.Kind != "Results data"
            || !data.TryGetProperty("DataType", out var type) || type.GetString() != "SorterPoolSummarySet")) return null;
        var values = data.GetProperty(parameters ? "Parameters" : "QueryParameters").EnumerateArray()
            .ToDictionary(value => value.GetProperty("Key").GetString()!, value => value.GetProperty("Value").GetString()!);
        var labels = new List<string>();
        if (values.TryGetValue("ToroidalMode", out var modeText))
        {
            switch (ToroidalMode.tryParse(modeText)?.Value)
            {
                case toroidalMode.Standard mode:
                    labels.Add($"Mode Standard · Migration interval {mode.Item.Interval} · Migrants/neighbor {mode.Item.Count}"); break;
                case toroidalMode.Scan mode:
                    labels.Add($"Mode Scan · Dwell {mode.Item.DwellTime}"); break;
                case toroidalMode.Diffuse mode:
                    labels.Add($"Mode Diffuse · Diffusion seed {mode.gridDiffusionSeed}"); break;
                default: labels.Add($"Mode {modeText}"); break;
            }
        }
        foreach (var (key, label) in new[] { ("SorterCountPerPool", "Capacity/pool"), ("MutationMod", "MutationMod") })
        {
            if (values.TryGetValue(key, out var value)) labels.Add($"{label} {value}");
        }
        var generations = "";
        if (values.TryGetValue("GenerationCurrent", out var last))
            generations = values.TryGetValue("GenerationFirst", out var first) && first != last
                ? $"File generations {first}–{last}" : $"File generation {last}";
        var folder = Path.GetDirectoryName(path)!;
        var project = parameters ? Path.GetDirectoryName(folder)! : Directory.GetParent(folder)!.Parent!.Parent!.FullName;
        return new(path, Path.GetFileName(project), name, string.Join(" · ", labels), generations);
    }
}

public sealed partial class FileInspectorPageViewModel
{
    private GridFileInfo? gridFile;
    private bool isGridViewer, directlyOpenedFile;
    private GridSelectionSynchronization? gridSynchronization;
    public bool IsGridViewer
    {
        get => isGridViewer;
        private set { SetProperty(ref isGridViewer, value); ConfigureGridPlayback(); NotifySnapshotBranch(); }
    }
    public object? GridPlayback => IsGridViewer ? (object?)Lattice ?? BinMovie : null;
    public GridFileInfo? GridFile { get => gridFile; private set { SetProperty(ref gridFile, value); NotifyGridHeader(); } }
    public RelayCommand GridReturnCommand { get; private set; } = null!;
    public string GridHeader => GridFile is null ? "Reading selected file…" : string.Join(" · ", new[] {
        GridFile.ProjectName,
        Lattice is null ? "" : $"{Lattice.Width} × {Lattice.Height} torus",
        GridFile.Parameters, GridFile.Generations }.Where(value => value.Length > 0));
    public string GridHistoryStatus => BinMovie is { Generations.Count: > 0 } movie
        ? $"{movie.Generations.Count:N0} saved generations · {movie.Generations[0]:N0}–{movie.Generations[^1]:N0}" + GridLoadingStatus
        : IsLoadingGridHistory ? $"Loading saved summaries… {gridFilesLoaded:N0} files loaded"
        : IsInspecting ? "Reading saved summaries…" : "No saved pool summaries yet. New summaries appear automatically.";
    public string GridLatticeMessage => HasBinMovie
        ? "The heat map requires a two-dimensional toroidal lattice."
        : GridHistoryStatus;
    private void InitializeGridViewer()
    {
        GridReturnCommand = new RelayCommand(() =>
        {
            if (directlyOpenedFile) ReturnCommand.Execute(null);
            else { Cancel(); IsGridViewer = false; }
        });
    }
    private void NotifyGridHeader()
    {
        OnPropertyChanged(nameof(GridHeader));
        OnPropertyChanged(nameof(GridHistoryStatus));
        OnPropertyChanged(nameof(GridLatticeMessage));
    }
    private void ClearGridSynchronization()
    {
        gridSynchronization?.Dispose();
        gridSynchronization = null;
    }
    private void ConfigureGridPlayback()
    {
        if (!IsGridViewer) ClearGridSynchronization();
        else if (gridSynchronization is null && Lattice is { } lattice && BinMovie is { } movie)
            gridSynchronization = new(lattice, movie);
        OnPropertyChanged(nameof(GridPlayback));
        ConfigureGridNetworks();
    }
    private void UpdateSummaryViews(sorterPoolSummarySet? summary) => UpdatePreparedSummaryViews(summary is null ? null : PoolSummaryFrames.Create(summary));
    private void UpdatePreparedSummaryViews(PoolSummaryFrames? summary)
    {
        // Backfilled generations change frame indices. Publish both histories before resynchronizing.
        var synchronization = gridSynchronization;
        synchronization?.BeginUpdate();
        try
        {
            if (summary is null) BinMovie = null;
            else if (BinMovie is { } movie) movie.UpdateHistory(summary);
            else BinMovie = SorterBinMovieViewModel.FromHistory(summary);
            if (summary?.Lattice?.Value.Lengths.Length != 2) Lattice = null;
            else if (Lattice is { } lattice) lattice.UpdateHistory(summary);
            else Lattice = ToroidalLatticeViewModel.FromHistory(summary);
            gridDisplayedHistory = summary;
        }
        finally { synchronization?.EndUpdate(); ConfigureGridPlayback(); }
    }
}
