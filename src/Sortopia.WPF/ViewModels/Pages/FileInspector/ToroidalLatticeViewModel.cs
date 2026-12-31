using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Sortopia.Evaluation.Sgd;
using Sortopia.GridHistory;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record LatticeLegendStep(double Value, string Label, string Description, LatticeColor Color);
public sealed record LatticePoolCell(Guid Id, int Index, int X, int Y, double? Value, int? Members, int? TotalMembers = null)
{
    public string Details => $"Pool {Index} · ({X}, {Y}) · " + (Members switch
    {
        null => "No saved sample",
        0 when TotalMembers > 0 => "No successful sorters",
        0 => "Empty pool · 0 members",
        _ when Value is null => "Successful sorter statistic unavailable",
        _ => $"{Value.Value.ToString("G6", CultureInfo.CurrentCulture)} · {Members:N0} of {TotalMembers ?? Members:N0} successful"
    });
}

/// <summary>Summary-only frames with fixed coordinates and a selectable color scale.</summary>
public sealed class ToroidalLatticeViewModel : ViewModelBase, IDisposable
{
    private PoolSummaryFrames summary;
    private Dictionary<(int, int), LatticePoolCell> positions = [];
    private int selectedMetricIndex;
    private string selectedColorScale;
    private int selectedFrameIndex;
    internal IPoolFrameNavigation? Navigation { get; set; }
    private Guid? selectedPool;
    private IReadOnlySet<Guid>? highlightedPoolIds;
    private double playbackSpeed = 1;
    private bool isPlaying, disposed, updating, scaleUpdatePending;
    private DispatcherTimer? timer;
    private double[] bandEdges = [];
    private double legendMaximum;
    private string legendFormat = "0";

    public ToroidalLatticeViewModel(sorterPoolSummarySet summary) : this(PoolSummaryFrames.Create(summary)) { }
    internal static ToroidalLatticeViewModel FromHistory(PoolSummaryFrames summary, LegendColorScale? gridLegend = null) => new(summary, gridLegend);
    private ToroidalLatticeViewModel(PoolSummaryFrames summary, LegendColorScale? gridLegend = null)
    {
        this.summary = summary;
        UsesGradient = gridLegend is not null;
        LegendScale = gridLegend ?? new(false);
        selectedColorScale = ColorScales[0];
        PreviousCommand = new RelayCommand(() => SelectedFrameIndex--, () => !disposed && SelectedFrameIndex > 0);
        NextCommand = new RelayCommand(() => SelectedFrameIndex++, () => !disposed && SelectedFrameIndex < LastFrameIndex);
        PlayPauseCommand = new RelayCommand(TogglePlayback, () => !disposed && HasMultipleGenerations);
        SelectPoolCommand = new RelayCommand(value => { if (value is LatticePoolCell cell) SelectPool(cell.Id); });
        ClearRegionCommand = new RelayCommand(() => SelectRegion(null), () => SelectedRegion.HasValue);
        SetSummary(summary);
    }

    public IReadOnlyList<LatticeMetric> Metrics => LatticeMetric.All;
    public IReadOnlyList<double> PlaybackSpeeds { get; } = [.25, .5, 1, 2, 4];
    public IReadOnlyList<string> ColorScales { get; } = ["12-step cycle", "All generations (fixed)", "Selected generation"];
    public IReadOnlyList<LatticeLegendStep> LegendSteps { get; private set; } = [];
    public bool UsesGradient { get; }
    public LegendColorScale LegendScale { get; }
    public bool HasLegendValues { get; private set; }
    public bool UsesIntegerCycle { get; private set; }
    public bool UsesFractionalCycle { get; private set; }
    public IReadOnlyList<int> Generations { get; private set; } = [];
    public IReadOnlyList<LatticePoolCell> Cells { get; private set; } = [];
    public int Width => summary.Lattice!.Value.Lengths[0];
    public int Height => summary.Lattice!.Value.Lengths[1];
    public int LastFrameIndex => Generations.Count - 1;
    public bool HasMultipleGenerations => Generations.Count > 1;
    public double Minimum { get; private set; }
    public double Maximum { get; private set; }
    public string MinimumLabel => Minimum.ToString(legendFormat, CultureInfo.CurrentCulture);
    public string MaximumLabel => Maximum.ToString(legendFormat, CultureInfo.CurrentCulture);
    public string LegendMinimumLabel => UsesIntegerCycle ? FrameRange.Minimum.ToString(legendFormat, CultureInfo.CurrentCulture) : MinimumLabel;
    public string LegendMaximumLabel => (UsesIntegerCycle ? FrameRange.Maximum : legendMaximum).ToString(legendFormat, CultureInfo.CurrentCulture);
    public string LegendRangeTitle => UsesFractionalCycle ? "Cycle range: " : "Value range: ";
    public bool UsesCyclicColors => !UsesGradient && SelectedColorScale == ColorScales[0];
    public bool IsPlaying => isPlaying;
    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";
    public string Status => $"Generation {SelectedGeneration:N0} · {SelectedFrameIndex + 1:N0} of {Generations.Count:N0} saved generations · {Width:N0} × {Height:N0} grid · {summary.Frames[SelectedFrameIndex].Successful.PoolCount:N0} sampled pools";
    public LatticePoolCell? SelectedCell => selectedPool is { } id ? Cells.FirstOrDefault(cell => cell.Id == id) : null;
    internal Int32Rect? SelectedRegion { get; private set; }
    internal IReadOnlySet<Guid>? RegionPoolIds { get; private set; }
    internal IReadOnlySet<Guid>? HighlightedPoolIds
    {
        get => highlightedPoolIds;
        set => SetProperty(ref highlightedPoolIds, value);
    }
    public string SelectionText => SelectedCell is { } cell ? $"{SelectedMetric.Label} · {cell.Details}" : "Select a cell to inspect its value. Arrow keys move across the grid.";
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand SelectPoolCommand { get; }
    public RelayCommand ClearRegionCommand { get; }

    public LatticeMetric SelectedMetric
    {
        get => Metrics[selectedMetricIndex];
        set
        {
            if (disposed || updating) return;
            var index = Metrics.ToList().IndexOf(value);
            if (index >= 0 && SetProperty(ref selectedMetricIndex, index)) { Pause(); UpdateScale(); RebuildCells(); }
        }
    }
    public string SelectedColorScale
    {
        get => selectedColorScale;
        set { if (!disposed && !updating && ColorScales.Contains(value) && SetProperty(ref selectedColorScale, value)) UpdateScale(); }
    }
    private bool ScalePerGeneration => !UsesGradient && SelectedColorScale == ColorScales[2];
    public int SelectedFrameIndex
    {
        get => selectedFrameIndex;
        set
        {
            if (disposed || updating) return;
            var index = Math.Clamp(value, 0, LastFrameIndex);
            if (index != selectedFrameIndex) { Pause(); SetFrame(index); }
            else if (!IsPlaying && Navigation?.IsSeeking == true) Navigation.RequestFrame(index);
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
    internal TimeSpan PlaybackInterval => TimeSpan.FromMilliseconds(750 / PlaybackSpeed);

    private void SetSummary(PoolSummaryFrames value, int? selectedGeneration = null)
    {
        if (value.Lattice?.Value.Lengths.Length != 2) throw new ArgumentException("A heat map requires a two-dimensional lattice.", nameof(value));
        if (summary.TestsId != value.TestsId || summary.Lattice is not null && !ReferenceEquals(summary.Lattice, value.Lattice) && !summary.Lattice.Equals(value.Lattice))
            throw new InvalidOperationException("Updated history has a different test identity or lattice layout.");
        summary = value;
        Generations = value.Generations;
        if (selectedGeneration is { } generation) selectedFrameIndex = Math.Max(0, Array.FindLastIndex(value.Generations, value => value <= generation));
        // New batches can arrive during playback. Keep the original colors until it stops.
        if (UsesGradient && IsPlaying) scaleUpdatePending = true;
        else UpdateScale();
        RebuildCells();
    }
    public void UpdateSummary(sorterPoolSummarySet value) => UpdateHistory(PoolSummaryFrames.Create(value));
    internal void UpdateHistory(PoolSummaryFrames value)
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
    private PoolMetricRange FrameRange => summary.Frames[SelectedFrameIndex].Ranges[selectedMetricIndex];

    private void UpdateScale()
    {
        var legendFrame = UsesGradient ? summary.LastMetricFrame(selectedMetricIndex) : null;
        var range = legendFrame?.Ranges[selectedMetricIndex]
            ?? (ScalePerGeneration ? FrameRange : summary.Ranges[selectedMetricIndex]);
        Minimum = range.Minimum;
        Maximum = range.Maximum;
        // Unit steps must be representable; very large scores use range bands.
        UsesIntegerCycle = UsesCyclicColors && range.HasValues && range.Integer;
        UsesFractionalCycle = UsesCyclicColors && range.HasValues && !range.WholeNumbers;
        legendMaximum = UsesFractionalCycle ? range.CycleMaximum : Maximum;
        if (legendFrame is not null)
        {
            legendFormat = SelectedMetric.LegendFormat ?? (range.WholeNumbers ? "0" : "F2");
            LegendScale.SetRange(Minimum, Maximum, integers: legendFormat == "0");
            LegendScale.AdjustForEndpoints((legendFrame.Generation, legendFrame.Generation), range);
        }
        else if (UsesIntegerCycle)
        {
            legendFormat = SelectedMetric.LegendFormat ?? "0";
            LegendSteps = IntegerLegend(FrameRange);
        }
        else
        {
            UpdateBandLegend(range);
        }
        HasLegendValues = UsesGradient ? range.HasValues : LegendSteps.Count > 0;
        foreach (var name in new[] { nameof(HasLegendValues), nameof(Minimum), nameof(Maximum), nameof(MinimumLabel), nameof(MaximumLabel), nameof(LegendMinimumLabel), nameof(LegendMaximumLabel),
            nameof(LegendRangeTitle), nameof(UsesCyclicColors), nameof(UsesIntegerCycle), nameof(UsesFractionalCycle), nameof(LegendSteps) }) OnPropertyChanged(name);
    }

    private LatticeLegendStep[] IntegerLegend(PoolMetricRange frame)
    {
        // Colors are absolute across playback. Only the labels follow the values present in the frame.
        var values = frame.DistinctValues.ToArray();
        string Format(double value) => value.ToString(legendFormat, CultureInfo.CurrentCulture);
        if (values.Length <= LatticePalette.Count)
            return values.Select(value => new LatticeLegendStep(value, Format(value), Format(value), ColorFor(value))).ToArray();

        // Bound the number of swatches even for a wide or sparse score distribution.
        return values.GroupBy(LatticePalette.IntegerIndex).Select(group =>
        {
            var labels = group.Select(Format).ToArray();
            var label = labels.Length <= 3 ? string.Join("\n", labels) : $"{labels[0]}\n…\n{labels[^1]}";
            return new LatticeLegendStep(group.First(), label, string.Join(", ", labels), ColorFor(group.First()));
        }).ToArray();
    }

    private void UpdateBandLegend(PoolMetricRange range)
    {
        bandEdges = Enumerable.Range(0, LatticePalette.Count + 1).Select(index => RangeValue(index / (double)LatticePalette.Count)).ToArray();
        double[] labels = !range.HasValues ? [] : Minimum == legendMaximum ? [Minimum]
            : bandEdges[..^1];
        legendFormat = SelectedMetric.LegendFormat
            ?? (!range.WholeNumbers || labels.Any(value => value != Math.Truncate(value)) ? "F2" : "0");
        LegendSteps = labels.Select((value, index) => new LatticeLegendStep(value,
            value.ToString(legendFormat, CultureInfo.CurrentCulture), Minimum == legendMaximum ? value.ToString("G17", CultureInfo.CurrentCulture)
                : UsesFractionalCycle ? $"{value:G17} ≤ value < {bandEdges[index + 1]:G17} (repeats over the cycle {Minimum:G17}–{legendMaximum:G17})"
                : $"{value:G17} ≤ value {(index == LatticePalette.Count - 1 ? "≤" : "<")} {bandEdges[index + 1]:G17}",
            ColorFor(value))).ToArray();
    }
    private double RangeValue(double fraction)
    {
        if (fraction == 0) return Minimum;
        if (fraction == 1) return legendMaximum;
        var span = legendMaximum - Minimum;
        return double.IsFinite(span) ? Minimum + span * fraction : Minimum * (1 - fraction) + legendMaximum * fraction;
    }
    public LatticeColor ColorFor(double value)
    {
        if (UsesGradient) return LatticePalette.GradientColor(
            value <= Minimum ? 0 : value >= Maximum ? 1 : Normalize(value), LegendScale.MinimumSaturation, LegendScale.MaximumSaturation);
        if (UsesIntegerCycle) return LatticePalette.Colors[LatticePalette.IntegerIndex(value)];
        if (Minimum == legendMaximum) return LatticePalette.Colors[LatticePalette.Count / 2];
        if (UsesFractionalCycle && (value < Minimum || value >= legendMaximum))
        {
            // Scaling before subtraction also handles finite values spanning more than double.MaxValue.
            var scale = double.IsFinite(value - Minimum) && double.IsFinite(legendMaximum - Minimum) ? 1 : .5;
            var minimum = Minimum * scale;
            var period = legendMaximum * scale - minimum;
            // Reduce separately so a very large outlier does not erase the fractional cycle origin.
            var valueRemainder = value * scale % period;
            var minimumRemainder = minimum % period;
            if (valueRemainder < 0) valueRemainder += period;
            if (minimumRemainder < 0) minimumRemainder += period;
            var remainder = valueRemainder >= minimumRemainder ? valueRemainder - minimumRemainder
                : period - (minimumRemainder - valueRemainder);
            value = (minimum + remainder) / scale;
        }
        // Use the same boundaries as the legend so rounding at an edge cannot
        // assign its displayed starting value to the preceding color.
        for (var index = LatticePalette.Count - 1; index > 0; index--)
            if (value >= bandEdges[index]) return LatticePalette.Colors[index];
        return LatticePalette.Colors[0];
    }
    private void RebuildCells()
    {
        if (summary.Frames[SelectedFrameIndex].Page is { Resident: null }) return;
        var rows = summary.Frames[SelectedFrameIndex].Rows.ToDictionary(row => row.PoolId);
        Cells = summary.Lattice!.Value.Positions.Select(pair =>
        {
            rows.TryGetValue(pair.Key, out var row);
            return new LatticePoolCell(pair.Key, row?.PoolIndex ?? summary.Indices.GetValueOrDefault(pair.Key, -1),
                pair.Value.Coords[0], pair.Value.Coords[1], row is null ? null : SelectedMetric.Read(row), row?.SuccessfulCount, row?.MemberCount);
        }).ToArray();
        positions = Cells.ToDictionary(cell => (cell.X, cell.Y));
        OnPropertyChanged(nameof(Cells));
        NotifySelection();
    }
    internal void ReleaseCells()
    {
        // The selected pool ID and scale survive navigation. Rebuild from the selected
        // batch on return, without keeping the coordinate dictionary and cell objects.
        Cells = [];
        positions = [];
        highlightedPoolIds = null;
    }
    public LatticePoolCell? At(int x, int y) => positions.GetValueOrDefault(
        ((int)(((long)x % Width + Width) % Width), (int)(((long)y % Height + Height) % Height)));
    public double Normalize(double value) => Maximum == Minimum ? .5 : Math.Clamp(double.IsFinite(Maximum - Minimum)
        ? (value - Minimum) / (Maximum - Minimum) : (value * .5 - Minimum * .5) / (Maximum * .5 - Minimum * .5), 0, 1);
    internal void SetFrame(int index)
    {
        if (Navigation?.RequestFrame(index) == false) return;
        selectedFrameIndex = index;
        if (ScalePerGeneration || UsesIntegerCycle) UpdateScale();
        RebuildCells(); NotifyFrame();
        if (IsPlaying) Navigation?.PlaybackFrameReady();
    }
    internal void SelectPool(Guid? id)
    {
        if (disposed || selectedPool == id) return;
        selectedPool = id;
        NotifySelection();
    }
    internal void SelectRegion(Int32Rect? region)
    {
        if (disposed || !UsesGradient || SelectedRegion == region) return;
        // Lattice positions are fixed across generations, including unsampled pools.
        // Keep a region with no pools distinct from an unrestricted selection.
        var availabilityChanged = SelectedRegion.HasValue != region.HasValue;
        RegionPoolIds = region is { } area ? PoolsInRegion(area) : null;
        SelectedRegion = region;
        OnPropertyChanged(nameof(SelectedRegion));
        if (availabilityChanged) ClearRegionCommand.RaiseCanExecuteChanged();
    }
    private HashSet<Guid> PoolsInRegion(Int32Rect area)
    {
        // Use the coordinate lookup for small moving regions. On a sparse lattice
        // visiting the known cells may be cheaper than walking the rectangle.
        var size = (long)area.Width * area.Height;
        var ids = new HashSet<Guid>((int)Math.Min(size, Cells.Count));
        if (size < Cells.Count)
        {
            for (int y = area.Y; y < area.Y + area.Height; y++)
            for (int x = area.X; x < area.X + area.Width; x++)
                if (positions.TryGetValue((x, y), out var cell)) ids.Add(cell.Id);
        }
        else
        {
            foreach (var cell in Cells)
                if (cell.X >= area.X && cell.X < area.X + area.Width &&
                    cell.Y >= area.Y && cell.Y < area.Y + area.Height) ids.Add(cell.Id);
        }
        return ids;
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
        Navigation?.PlaybackFrameReady();
    }
    private void OnTick(object? sender, EventArgs args) => AdvanceFrame();
    internal void AdvanceFrame()
    {
        if (!IsPlaying || disposed || Navigation?.CanAdvance == false) return;
        if (SelectedFrameIndex < LastFrameIndex) SetFrame(SelectedFrameIndex + 1);
        if (SelectedFrameIndex == LastFrameIndex) Pause();
    }
    public void Pause()
    {
        timer?.Stop();
        if (!isPlaying) return;
        isPlaying = false;
        if (scaleUpdatePending) { scaleUpdatePending = false; UpdateScale(); }
        NotifyFrame();
    }
    public void Dispose() { Pause(); disposed = true; Navigation = null; if (timer is not null) timer.Tick -= OnTick; timer = null; }
}
