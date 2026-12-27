using System.IO;
using System.Text.Json;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Shared;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record GridFileInfo(string FullPath, string ProjectName, string FunctionName, IReadOnlyDictionary<string, string> Values, string Generations)
{
    public string FileName => Path.GetFileName(FullPath);
    internal SetupQueryData Setup { get; init; } = new();

    internal string MovieFolderName()
    {
        // Only a directly opened summary needs a lookup, and only when starting a movie.
        if (string.Equals(Path.GetFileName(Path.GetDirectoryName(FullPath)), "SorterPoolSummarySet", StringComparison.OrdinalIgnoreCase)
            && FileInspection.producingParameters(FullPath, CancellationToken.None) is [var producer])
            return producer.Id.ToString("D");
        return Path.GetFileNameWithoutExtension(FileName);
    }

    internal static GridFileInfo? Read(string path, dataFileInspection inspection, CancellationToken token = default)
    {
        if (inspection.Json.Length == 0) return null;
        using var json = JsonDocument.Parse(inspection.Json);
        var data = json.RootElement;
        if (!data.TryGetProperty("FunctionName", out var function)) return null;
        var name = function.GetString() ?? "";
        if (name != ResultsFunctionNames.toroidalSgd
            && !name.StartsWith("sorter-sgd.toroidal-standard.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal-scan.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal-diffuse.", StringComparison.Ordinal)
            && !name.StartsWith("sorter-sgd.toroidal.", StringComparison.Ordinal)) return null;
        var parameters = inspection.Kind == "Run parameters";
        if (!parameters && (inspection.Kind != "Results data"
            || !data.TryGetProperty("DataType", out var type) || type.GetString() != "SorterPoolSummarySet")) return null;
        var values = data.GetProperty(parameters ? "Parameters" : "QueryParameters").EnumerateArray()
            .ToDictionary(value => value.GetProperty("Key").GetString()!, value => value.GetProperty("Value").GetString()!);
        var generations = "";
        if (values.TryGetValue("GenerationCurrent", out var last))
            generations = values.TryGetValue("GenerationFirst", out var first) && first != last
                ? $"File generations {first}–{last}" : $"File generation {last}";
        var folder = Path.GetDirectoryName(path)!;
        var project = parameters ? Path.GetDirectoryName(folder)! : Directory.GetParent(folder)!.Parent!.Parent!.FullName;
        var info = new GridFileInfo(path, Path.GetFileName(project), name, values, generations);
        if (parameters || !data.TryGetProperty("First100Dependencies", out var dependencies)) return info;
        // Summary files carry the exact setup references even without a parameter file.
        var inputs = dependencies.EnumerateArray().Where(d => d.GetProperty("Phase").GetString() == "Setup")
            .Select(d => new storedDataReference(d.GetProperty("ProjectId").GetGuid(), d.GetProperty("DataId").GetGuid(),
                d.GetProperty("QueryId").GetGuid(), runExecutionPhase.Setup,
                SortopiaDataType.create(d.GetProperty("DataType").GetString()!, d.GetProperty("Label").GetString()!))).ToArray();
        return info with { Setup = new SavedSetupQueries(project).Read(data.GetProperty("ProjectId").GetGuid(), inputs, token).Queries };
    }

    internal string VisibleAttributes(ExecutionColumnSettings columns)
    {
        var labels = new List<string>();
        var setupKeys = Setup.Keys.OrderBy(key => key.Name, StringComparer.Ordinal).ThenBy(key => key.DataTypeLabel, StringComparer.Ordinal).ToArray();
        foreach (var key in setupKeys.Where(key => columns.IsVisible(key.ColumnId)))
        {
            var input = setupKeys.Count(other => other.Name == key.Name) > 1 ? key.DataTypeLabel + " · " : "";
            var value = Setup.Inputs[key.DataType]!.Single(binding => binding.KeyName == key.Name).FormattedValue;
            labels.Add($"Setup · {input}{key.Name} {value}");
        }
        foreach (var (key, value) in Values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            // Summary coordinates identify a sampled file, not execution parameter columns.
            if (key is "SummaryGenerations" or "GenerationFirst" or "GenerationCurrent" or "SnapshotInterval"
                || !columns.IsVisible(ExecutionColumnId.Parameter(key))) continue;
            labels.Add(key switch
            {
                "ToroidalMode" => ToroidalMode.tryParse(value)?.Value switch
                {
                    toroidalMode.Standard mode => $"Mode Standard · Migration interval {mode.Item.Interval} · Migrants/neighbor {mode.Item.Count}",
                    toroidalMode.Scan mode => $"Mode Scan · Dwell {mode.Item.DwellTime}",
                    toroidalMode.Diffuse mode => $"Mode Diffuse · Diffusion seed {mode.gridDiffusionSeed}",
                    _ => $"Mode {value}"
                },
                "SorterCountPerPool" => $"Capacity/pool {value}",
                _ => $"{key} {value}"
            });
        }
        return string.Join(" · ", labels);
    }
}

internal sealed record GridPaneLayout(
    (double Left, double Right) Columns,
    (double Top, double Bottom) HeatMap,
    (double Top, double Bottom) Histogram);

public sealed partial class FileInspectorPageViewModel
{
    private GridFileInfo? gridFile;
    private bool isGridViewer, directlyOpenedFile;
    private GridSelectionSynchronization? gridSynchronization;
    internal GridPaneLayout? PaneLayout { get; set; }
    // The viewer outlives individual runs and their chart models.
    private readonly LegendColorScale heatMapLegend = new(true);
    private readonly LegendColorScale histogramLegend = new(true);

    public bool IsGridViewer
    {
        get => isGridViewer;
        private set { SetProperty(ref isGridViewer, value); ConfigureGridPlayback(); NotifySnapshotBranch(); }
    }
    public object? GridPlayback => IsGridViewer ? (object?)Lattice ?? BinMovie : null;
    public GridFileInfo? GridFile { get => gridFile; private set { SetProperty(ref gridFile, value); NotifyGridHeader(); } }
    public RelayCommand GridReturnCommand { get; private set; } = null!;
    public string GridHeader => GridFile?.VisibleAttributes(columnSettings) ?? "";
    public string GridFileName => columnSettings.IsVisible(ExecutionColumnId.File("File name")) ? GridFile?.FileName ?? "" : "";
    public string GridContext => GridFile is null ? "Reading selected file…" : string.Join(" · ", new[] {
        GridFile.ProjectName,
        Lattice is null ? "" : $"{Lattice.Width} × {Lattice.Height} torus",
        columnSettings.IsVisible(ExecutionColumnId.File("Generations")) ? GridFile.Generations : "",
        columnSettings.IsVisible(ExecutionColumnId.File("Executor")) ? GridFile.FunctionName : ""
        }.Where(value => value.Length > 0));
    public string GridHistoryStatus => BinMovie is { Generations.Count: > 0 } movie
        ? $"{movie.Generations.Count:N0} saved generations · {movie.Generations[0]:N0}–{movie.Generations[^1]:N0}" + GridLoadingStatus
        : IsLoadingGridHistory ? $"Loading saved summaries… {gridFilesLoaded:N0} files loaded"
        : IsInspecting ? "Reading saved summaries…" : "No saved pool summaries yet. New summaries appear automatically.";
    public string GridBinSummary
    {
        get
        {
            if (BinMovie is not { SelectedPosition: { } bin } movie) return "Select a bin to see its counts and matching pools.";
            var count = movie.SelectedBinCount?.ToString("N0") ?? "—";
            var highlighted = Lattice?.HighlightedPoolIds?.Count ?? 0;
            return $"CE {bin.Y:N0}  ·  Stages {bin.X:N0}  ·  Bin count {count}  ·  Highlighted pools {highlighted:N0}";
        }
    }
    public string GridLatticeMessage => HasBinMovie
        ? "The heat map requires a two-dimensional toroidal lattice."
        : GridHistoryStatus;
    private void InitializeGridViewer()
    {
        AnalyzeRegionCommand = new RelayCommand(OpenRegionAnalysis, () => RegionAnalysisUnavailable is null);
        GridReturnCommand = new RelayCommand(() =>
        {
            if (directlyOpenedFile) ReturnCommand.Execute(null);
            else { Cancel(); IsGridViewer = false; }
        });
    }
    private void NotifyGridHeader()
    {
        OnPropertyChanged(nameof(GridHeader));
        OnPropertyChanged(nameof(GridContext));
        OnPropertyChanged(nameof(GridFileName));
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
        if (BinMovie is { } histogram) histogram.KeepBinOnGenerationChange = IsGridViewer;
        if (!IsGridViewer) ClearGridSynchronization();
        else if (!gridSuspended && gridSynchronization is null && Lattice is { } lattice && BinMovie is { } movie)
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
            else BinMovie = SorterBinMovieViewModel.FromHistory(summary, IsGridViewer ? histogramLegend : null);
            if (summary?.Lattice?.Value.Lengths.Length != 2) Lattice = null;
            else if (Lattice is { } lattice) lattice.UpdateHistory(summary);
            else Lattice = ToroidalLatticeViewModel.FromHistory(summary, IsGridViewer ? heatMapLegend : null);
            gridDisplayedHistory = summary;
        }
        finally { synchronization?.EndUpdate(); ConfigureGridPlayback(); }
    }
}
