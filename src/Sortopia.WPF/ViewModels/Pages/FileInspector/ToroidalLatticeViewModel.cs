using System.Globalization;
using System.Windows.Threading;
using Sortopia.Evaluation.Sgd;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Rendering;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record LatticeMetric(string Label, Func<sgdPoolStatistics, double> Read);
public sealed record LatticeLegendStep(double Value, string Label, string Description, LatticeColor Color);
public sealed record LatticePoolCell(Guid Id, int Index, int X, int Y, double? Value, int? Members)
{
    public string Details => $"Pool {Index} · ({X}, {Y}) · " + (Members == 0 ? "Empty pool · 0 members" : Value is { } value
        ? $"{value.ToString("G6", CultureInfo.CurrentCulture)} · {Members:N0} members" : "No saved sample");
}

/// <summary>Summary-only frames with fixed coordinates and a selectable color scale.</summary>
public sealed class ToroidalLatticeViewModel : ViewModelBase, IDisposable
{
    private sorterPoolSummarySet summary;
    private sgdPoolStatistics[][] frames = [];
    private Dictionary<(int, int), LatticePoolCell> positions = [];
    private Dictionary<Guid, int> indices = [];
    private LatticeMetric selectedMetric;
    private string selectedColorScale;
    private int selectedFrameIndex;
    private Guid? selectedPool;
    private double playbackSpeed = 1;
    private bool isPlaying, disposed, updating;
    private DispatcherTimer? timer;
    private double[] bandEdges = [];

    public ToroidalLatticeViewModel(sorterPoolSummarySet summary)
    {
        this.summary = summary;
        selectedMetric = Metrics[0];
        selectedColorScale = ColorScales[0];
        PreviousCommand = new RelayCommand(() => SelectedFrameIndex--, () => !disposed && SelectedFrameIndex > 0);
        NextCommand = new RelayCommand(() => SelectedFrameIndex++, () => !disposed && SelectedFrameIndex < LastFrameIndex);
        PlayPauseCommand = new RelayCommand(TogglePlayback, () => !disposed && HasMultipleGenerations);
        SelectPoolCommand = new RelayCommand(value => { if (!disposed && value is LatticePoolCell cell) { selectedPool = cell.Id; NotifySelection(); } });
        SetSummary(summary);
    }

    public IReadOnlyList<LatticeMetric> Metrics { get; } = [
        new("Min CE length", row => row.MinimumCeLength), new("Average CE length", row => row.MeanCeLength),
        new("Min stage length", row => row.MinimumStageLength), new("Average stage length", row => row.MeanStageLength),
        new("Min score", row => row.MinimumScore), new("Average score", row => row.MeanScore)];
    public IReadOnlyList<double> PlaybackSpeeds { get; } = [.25, .5, 1, 2, 4];
    public IReadOnlyList<string> ColorScales { get; } = ["12-step cycle", "All generations (fixed)", "Selected generation"];
    public IReadOnlyList<LatticeLegendStep> LegendSteps { get; private set; } = [];
    public bool UsesIntegerCycle { get; private set; }
    public IReadOnlyList<int> Generations { get; private set; } = [];
    public IReadOnlyList<LatticePoolCell> Cells { get; private set; } = [];
    public int Width => summary.Lattice.Value.Lengths[0];
    public int Height => summary.Lattice.Value.Lengths[1];
    public int LastFrameIndex => Generations.Count - 1;
    public bool HasMultipleGenerations => Generations.Count > 1;
    public double Minimum { get; private set; }
    public double Maximum { get; private set; }
    public string MinimumLabel => Minimum.ToString("G6", CultureInfo.CurrentCulture);
    public string MaximumLabel => Maximum.ToString("G6", CultureInfo.CurrentCulture);
    public bool UsesCyclicColors => SelectedColorScale == ColorScales[0];
    public string ScaleDescription => (LegendSteps.Count == 0 ? "No sampled values"
        : Minimum == Maximum ? "Constant value"
        : UsesIntegerCycle ? $"12-color cycle · repeats every 12 integers · legend shows one cycle starting at {MinimumLabel}"
        : $"12 equal-width bands · labels show each band's starting value · {(ScalePerGeneration ? "scaled to the selected generation" : "fixed across all loaded generations")}")
        + " · gray means an empty pool, no saved sample, or an unoccupied site";
    public bool IsPlaying => isPlaying;
    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";
    public string Status => $"Generation {SelectedGeneration:N0} · {SelectedFrameIndex + 1:N0} of {Generations.Count:N0} saved generations · {Width:N0} × {Height:N0} grid · {frames[SelectedFrameIndex].Length:N0} sampled pools";
    public LatticePoolCell? SelectedCell => Cells.FirstOrDefault(cell => cell.Id == selectedPool);
    public string SelectionText => SelectedCell is { } cell ? $"{SelectedMetric.Label} · {cell.Details}" : "Select a cell to inspect its value. Arrow keys move across the grid.";
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand SelectPoolCommand { get; }

    public LatticeMetric SelectedMetric
    {
        get => selectedMetric;
        set { if (!disposed && !updating && Metrics.Contains(value) && SetProperty(ref selectedMetric, value)) { Pause(); UpdateScale(); RebuildCells(); } }
    }
    public string SelectedColorScale
    {
        get => selectedColorScale;
        set { if (!disposed && !updating && ColorScales.Contains(value) && SetProperty(ref selectedColorScale, value)) UpdateScale(); }
    }
    private bool ScalePerGeneration => SelectedColorScale == ColorScales[2];
    public int SelectedFrameIndex
    {
        get => selectedFrameIndex;
        set
        {
            if (disposed || updating) return;
            var index = Math.Clamp(value, 0, LastFrameIndex);
            if (index != selectedFrameIndex) { Pause(); SetFrame(index); }
        }
    }
    public int SelectedGeneration
    {
        get => Generations[SelectedFrameIndex];
        set { var index = Generations.ToList().IndexOf(value); if (index >= 0) SelectedFrameIndex = index; }
    }
    public double PlaybackSpeed
    {
        get => playbackSpeed;
        set { if (!disposed && PlaybackSpeeds.Contains(value) && SetProperty(ref playbackSpeed, value) && timer is not null) timer.Interval = PlaybackInterval; }
    }
    private TimeSpan PlaybackInterval => TimeSpan.FromMilliseconds(750 / PlaybackSpeed);

    private void SetSummary(sorterPoolSummarySet value, int? selectedGeneration = null)
    {
        SorterPoolSummarySet.validate(value);
        if (value.Lattice?.Value.Lengths.Length != 2) throw new ArgumentException("A heat map requires a two-dimensional lattice.", nameof(value));
        if (summary.TestsId != value.TestsId || summary.Lattice is not null && !summary.Lattice.Equals(value.Lattice))
            throw new InvalidOperationException("Updated history has a different test identity or lattice layout.");
        summary = value;
        var groups = value.Rows.GroupBy(row => row.Generation).OrderBy(group => group.Key).ToArray();
        frames = groups.Select(group => group.ToArray()).ToArray();
        Generations = groups.Select(group => group.Key).ToArray();
        if (selectedGeneration is { } generation) selectedFrameIndex = Math.Max(0, Array.FindLastIndex(groups, group => group.Key <= generation));
        indices = value.Rows.DistinctBy(row => row.PoolId).ToDictionary(row => row.PoolId, row => row.PoolIndex);
        UpdateScale();
        RebuildCells();
    }
    public void UpdateSummary(sorterPoolSummarySet value)
    {
        if (disposed) return;
        var generation = SelectedGeneration;
        updating = true;
        try
        {
            // Preserve the selected generation when batches are backfilled or extended.
            SetSummary(value, generation);
            foreach (var name in new[] { nameof(Generations), nameof(LastFrameIndex), nameof(HasMultipleGenerations) }) OnPropertyChanged(name);
            NotifyFrame();
            if (!HasMultipleGenerations) Pause();
        }
        finally { updating = false; }
    }
    private void UpdateScale()
    {
        var rows = ScalePerGeneration ? frames[SelectedFrameIndex] : summary.Rows;
        var values = rows.Where(row => row.MemberCount > 0).Select(SelectedMetric.Read).ToArray();
        Minimum = values.Length == 0 ? 0 : values.Min();
        Maximum = values.Length == 0 ? 0 : values.Max();
        // Unit steps must be representable; very large scores use range bands.
        UsesIntegerCycle = UsesCyclicColors && values.Length > 0
            && values.All(value => value == Math.Truncate(value) && Math.Abs(value) <= 9007199254740979d);
        bandEdges = Enumerable.Range(0, LatticePalette.Count + 1).Select(index => RangeValue(index / (double)LatticePalette.Count)).ToArray();
        double[] labels = values.Length == 0 ? [] : Minimum == Maximum ? [Minimum]
            : Enumerable.Range(0, LatticePalette.Count).Select(index => UsesIntegerCycle ? Minimum + index : bandEdges[index]).ToArray();
        var precision = 6;
        while (precision < 17 && labels.Select(value => value.ToString($"G{precision}", CultureInfo.CurrentCulture)).Distinct().Count() < labels.Distinct().Count()) precision++;
        LegendSteps = labels.Select((value, index) => new LatticeLegendStep(value,
            value.ToString($"G{precision}", CultureInfo.CurrentCulture), Minimum == Maximum ? value.ToString("G17", CultureInfo.CurrentCulture)
                : UsesIntegerCycle ? $"{value:G17}, {value + LatticePalette.Count:G17}, … (repeats every 12 integers)"
                : $"{value:G17} ≤ value {(index == LatticePalette.Count - 1 ? "≤" : "<")} {bandEdges[index + 1]:G17}",
            ColorFor(value))).ToArray();
        foreach (var name in new[] { nameof(Minimum), nameof(Maximum), nameof(MinimumLabel), nameof(MaximumLabel), nameof(UsesCyclicColors), nameof(UsesIntegerCycle), nameof(LegendSteps), nameof(ScaleDescription) }) OnPropertyChanged(name);
    }
    private double RangeValue(double fraction)
    {
        if (fraction == 0) return Minimum;
        if (fraction == 1) return Maximum;
        var span = Maximum - Minimum;
        return double.IsFinite(span) ? Minimum + span * fraction : Minimum * (1 - fraction) + Maximum * fraction;
    }
    public LatticeColor ColorFor(double value)
    {
        if (UsesIntegerCycle) return LatticePalette.Colors[LatticePalette.IntegerIndex(value)];
        if (Minimum == Maximum) return LatticePalette.Colors[LatticePalette.Count / 2];
        // Use the same boundaries as the legend so rounding at an edge cannot
        // assign its displayed starting value to the preceding color.
        for (var index = LatticePalette.Count - 1; index > 0; index--)
            if (value >= bandEdges[index]) return LatticePalette.Colors[index];
        return LatticePalette.Colors[0];
    }
    private void RebuildCells()
    {
        var rows = frames[SelectedFrameIndex].ToDictionary(row => row.PoolId);
        Cells = summary.Lattice.Value.Positions.Select(pair =>
        {
            rows.TryGetValue(pair.Key, out var row);
            return new LatticePoolCell(pair.Key, row?.PoolIndex ?? indices.GetValueOrDefault(pair.Key, -1),
                pair.Value.Coords[0], pair.Value.Coords[1], row is null || row.MemberCount == 0 ? null : SelectedMetric.Read(row), row?.MemberCount);
        }).ToArray();
        positions = Cells.ToDictionary(cell => (cell.X, cell.Y));
        OnPropertyChanged(nameof(Cells));
        NotifySelection();
    }
    public LatticePoolCell? At(int x, int y) => positions.GetValueOrDefault(
        ((int)(((long)x % Width + Width) % Width), (int)(((long)y % Height + Height) % Height)));
    public double Normalize(double value) => Maximum == Minimum ? .5 : Math.Clamp(double.IsFinite(Maximum - Minimum)
        ? (value - Minimum) / (Maximum - Minimum) : (value * .5 - Minimum * .5) / (Maximum * .5 - Minimum * .5), 0, 1);
    private void SetFrame(int index)
    {
        selectedFrameIndex = index;
        if (ScalePerGeneration) UpdateScale();
        RebuildCells(); NotifyFrame();
    }
    private void NotifySelection() { OnPropertyChanged(nameof(SelectedCell)); OnPropertyChanged(nameof(SelectionText)); }
    private void NotifyFrame()
    {
        foreach (var name in new[] { nameof(SelectedFrameIndex), nameof(SelectedGeneration), nameof(Status), nameof(IsPlaying), nameof(PlayPauseLabel) }) OnPropertyChanged(name);
        PreviousCommand.RaiseCanExecuteChanged(); NextCommand.RaiseCanExecuteChanged(); PlayPauseCommand.RaiseCanExecuteChanged();
    }
    private void TogglePlayback()
    {
        if (IsPlaying) { Pause(); return; }
        if (disposed || !HasMultipleGenerations) return;
        if (SelectedFrameIndex == LastFrameIndex) SetFrame(0);
        if (timer is null) { timer = new DispatcherTimer(DispatcherPriority.Background); timer.Tick += OnTick; }
        timer.Interval = PlaybackInterval;
        isPlaying = true; NotifyFrame(); timer.Start();
    }
    private void OnTick(object? sender, EventArgs args) => AdvanceFrame();
    internal void AdvanceFrame()
    {
        if (!IsPlaying || disposed) return;
        if (SelectedFrameIndex < LastFrameIndex) SetFrame(SelectedFrameIndex + 1);
        if (SelectedFrameIndex == LastFrameIndex) Pause();
    }
    public void Pause()
    {
        timer?.Stop();
        if (!isPlaying) return;
        isPlaying = false; NotifyFrame();
    }
    public void Dispose() { Pause(); disposed = true; if (timer is not null) timer.Tick -= OnTick; timer = null; }
}
