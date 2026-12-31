using System.Windows;
using System.Windows.Threading;
using Sortopia.Evaluation.Sgd;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Shared.Controls;

public sealed record HistogramPoolOption(int? Index, string Label);

/// <summary>Ordered frames from a summary batch or combined evolution history, with population and pool selection.</summary>
public sealed class SorterBinMovieViewModel : ViewModelBase, IDisposable
{
    private PoolSummaryFrames history = null!;
    private Guid testsId;
    private PoolHistogramFrame current = null!;
    private bool hasHistograms;
    internal IPoolFrameNavigation? Navigation { get; set; }
    private (int? Pool, bool Successful) frameSelection;
    private static readonly HistogramPoolOption AllPools = new(null, "All pools");
    private static readonly HistogramPoolOption SelectedRegion = new(null, "Selected region");
    internal IReadOnlySet<Guid>? RegionPoolIds { get; private set; }
    private string selectedHistogram = "Successful";
    private HistogramPoolOption selectedPool;
    private HistogramPoolOption? latticePool;
    private bool restrictToLatticePool;
    private int selectedFrameIndex;
    private Point? selectedPosition;
    private bool isPlaying, disposed, updatingSummary;
    private bool latticePlaying, scaleUpdatePending;
    private DispatcherTimer? timer;
    internal static TimeSpan PlaybackInterval => TimeSpan.FromMilliseconds(400);

    public SorterBinMovieViewModel(sorterPoolSummarySet summary) : this(PoolSummaryFrames.Create(summary)) { }
    internal static SorterBinMovieViewModel FromHistory(PoolSummaryFrames summary, LegendColorScale? gridLegend = null) => new(summary, gridLegend);
    private SorterBinMovieViewModel(PoolSummaryFrames summary, LegendColorScale? gridLegend = null)
    {
        LegendScale = gridLegend ?? new(false);
        SetSummaryData(summary);
        selectedPool = PoolOptions[0];
        PreviousCommand = new RelayCommand(() => SelectedFrameIndex--, () => !disposed && SelectedFrameIndex > 0);
        NextCommand = new RelayCommand(() => SelectedFrameIndex++, () => !disposed && SelectedFrameIndex < LastFrameIndex);
        PlayPauseCommand = new RelayCommand(TogglePlayback, () => !disposed && HasMultipleGenerations && hasHistograms);
        SelectBinCommand = new RelayCommand(value =>
        {
            if (value is Point point)
            {
                SetProperty(ref selectedPosition, point, nameof(SelectedPosition));
                OnPropertyChanged(nameof(SelectionText));
            }
        }, () => !disposed && Current.MissingPools == 0 && Current.PoolCount > 0);
        RebuildFrames();
    }

    public IReadOnlyList<string> HistogramKinds { get; } = ["Successful", "Unsuccessful"];
    public IReadOnlyList<int> Generations { get; private set; } = [];
    public IReadOnlyList<HistogramPoolOption> PoolOptions { get; private set; } = [];
    public LegendColorScale LegendScale { get; }
    public Rect AllBounds { get; private set; }
    public long FrequencyMinimum { get; private set; } = 1;
    public long FrequencyMaximum { get; private set; }
    public string FrequencyMinimumLabel => FrequencyMinimum.ToString("N0");
    public string FrequencyMaximumLabel => FrequencyMaximum.ToString("N0");
    public int LastFrameIndex => Generations.Count - 1;
    public bool HasMultipleGenerations => Generations.Count > 1;
    public bool IsPlaying => isPlaying;
    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand SelectBinCommand { get; }

    public string SelectedHistogram
    {
        get => selectedHistogram;
        set { if (!updatingSummary && HistogramKinds.Contains(value) && SetProperty(ref selectedHistogram, value)) { Pause(); RebuildFrames(); } }
    }
    public HistogramPoolOption SelectedPool
    {
        get => selectedPool;
        set
        {
            if (updatingSummary || value is null || !PoolOptions.Contains(value)) return;
            var regionChanged = selectedPool == SelectedRegion || value == SelectedRegion;
            if (!SetProperty(ref selectedPool, value)) return;
            Pause();
            RebuildFrames(clearBin: !regionChanged, poolChanged: true);
        }
    }
    internal void SetLatticeSelection(int? index, string? label, bool selectCurrent, IReadOnlySet<Guid>? region)
    {
        if (disposed || updatingSummary) return;
        restrictToLatticePool = true;
        var previous = RegionPoolIds;
        RegionPoolIds = region;
        if (region is not null)
        {
            if (previous == region) return;
            if (previous is not null)
            {
                // Moving the filter changes only the current histogram. Keep the
                // combo box, playback position and selected bin intact.
                current = SelectedFrame();
                NotifyHistogram();
                return;
            }
            latticePool = null;
            PoolOptions = [SelectedRegion];
            OnPropertyChanged(nameof(PoolOptions));
            SelectedPool = SelectedRegion;
            OnPropertyChanged(nameof(SelectedPool));
            return;
        }
        // An unsampled lattice pool still needs its own choice and an empty histogram.
        latticePool = index is null ? null : PoolOptions.FirstOrDefault(pool => pool.Index == index && (label is null || pool.Label == label))
            ?? new HistogramPoolOption(index, label ?? $"Pool {index}");
        HistogramPoolOption[] options = latticePool is null ? [AllPools] : [AllPools, latticePool];
        var next = (selectCurrent || SelectedPool.Index is not null) && latticePool is not null ? latticePool : AllPools;
        if (!PoolOptions.SequenceEqual(options))
        {
            PoolOptions = options;
            OnPropertyChanged(nameof(PoolOptions));
        }
        SelectedPool = next;
        OnPropertyChanged(nameof(SelectedPool)); // Restore the binding after ItemsSource changes.
    }
    internal void ClearLatticePoolRestriction()
    {
        if (disposed || !restrictToLatticePool) return;
        restrictToLatticePool = false;
        RegionPoolIds = null;
        latticePool = null;
        SetSummaryData(history);
        OnPropertyChanged(nameof(PoolOptions));
        SelectedPool = PoolOptions.FirstOrDefault(pool => pool.Index == SelectedPool.Index) ?? PoolOptions[0];
        OnPropertyChanged(nameof(SelectedPool));
    }
    public int SelectedFrameIndex
    {
        get => selectedFrameIndex;
        set
        {
            if (disposed || updatingSummary) return;
            var next = Math.Clamp(value, 0, LastFrameIndex);
            if (next == selectedFrameIndex) return;
            Pause(); SetFrame(next);
        }
    }
    public int SelectedGeneration
    {
        get => Generations[SelectedFrameIndex];
        set
        {
            var index = Array.IndexOf(history.Generations, value);
            if (index >= 0) SelectedFrameIndex = index;
        }
    }
    private PoolHistogramFrame Current => current;
    public EvolutionVisits Visits => Current.Visits;
    public Point? SelectedPosition => selectedPosition;
    internal long? SelectedBinCount => SelectedPosition is { } point && Current.MissingPools == 0 && Current.PoolCount > 0
        ? Visits.Counts.GetValueOrDefault(point) : null;
    internal bool KeepBinOnGenerationChange { get; set; }
    internal IReadOnlySet<Guid>? SelectedBinPoolIds() =>
        SelectedPosition is { } point && SelectedBinCount > 0
            ? history.Frames[SelectedFrameIndex].PoolsInBin(frameSelection.Pool, frameSelection.Successful, point, RegionPoolIds)
            : null;
    public string EmptyMessage => Current.MissingPools > 0 ? "Histograms unavailable."
        : Current.PoolCount == 0 ? RegionPoolIds is null ? "No sample for this pool." : "No samples in this region."
        : $"No {SelectedHistogram.ToLowerInvariant()} sorters.";
    public string Status => Current.PoolCount == 0 ? $"Generation {SelectedGeneration:N0}: no saved sample for {SelectedPool.Label}."
        : Current.MissingPools > 0 ? $"Generation {SelectedGeneration:N0}: histograms were not recorded for {Current.MissingPools:N0} of {Current.PoolCount:N0} selected pools."
        : $"Generation {SelectedGeneration:N0} · {SelectedFrameIndex + 1:N0} of {Generations.Count:N0} saved frames · {Current.PoolCount:N0} pools · {Current.Members:N0} {SelectedHistogram.ToLowerInvariant()} sorters · {Visits.Counts.Count:N0} occupied bins";
    public string SelectionText => SelectedPosition is { } point
        ? $"Stage count {point.X:N0} · CE count {point.Y:N0} · {Visits.Counts.GetValueOrDefault(point):N0} sorters"
        : LegendScale.IsAdjustable ? "Select a bin to see its count. Axes and colors use all pools in the first and last snapshots."
        : "Select a bin to see its count. Axes stay fixed across generations and populations.";

    private void SetSummaryData(PoolSummaryFrames summary)
    {
        if (testsId != Guid.Empty && summary.TestsId != testsId)
            throw new InvalidOperationException("Updated history belongs to a different test set.");
        var existingOptions = PoolOptions.Where(pool => pool.Index is not null).ToDictionary(pool => pool.Index!.Value);
        IEnumerable<int> indices = restrictToLatticePool ? latticePool?.Index is int pool ? [pool] : []
            : summary.Indices.Values.Distinct().Order();
        var options = indices.Select(index => existingOptions.GetValueOrDefault(index) ?? new HistogramPoolOption(index, $"Pool {index}"))
            .Prepend(RegionPoolIds is null ? AllPools : SelectedRegion).ToArray();
        testsId = summary.TestsId;
        history = summary;
        Generations = summary.Generations;
        PoolOptions = options;
    }

    /// Apply a validated history on the UI thread, preserving the position at the time it arrives.
    public void UpdateSummary(sorterPoolSummarySet summary) => UpdateHistory(PoolSummaryFrames.Create(summary));
    internal void UpdateHistory(PoolSummaryFrames summary)
    {
        if (disposed) return;
        var generation = SelectedGeneration;
        var pool = SelectedPool.Index;
        updatingSummary = true;
        try
        {
            SetSummaryData(summary);
            selectedPool = PoolOptions.FirstOrDefault(option => option.Index == pool) ?? PoolOptions[0];
            // Backfilled batches can change frame indices. Preserve the generation, or the nearest earlier frame if removed.
            selectedFrameIndex = Math.Max(0, Array.FindLastIndex(history.Generations, value => value <= generation));
            RebuildFrames(notify: false);
            foreach (var name in new[] { nameof(Generations), nameof(PoolOptions), nameof(SelectedPool),
                nameof(LastFrameIndex), nameof(HasMultipleGenerations) })
                OnPropertyChanged(name);
            NotifyFrame(clearBin: false);
            if (IsPlaying && !PlayPauseCommand.CanExecute(null)) Pause();
        }
        finally { updatingSummary = false; }
    }

    private PoolHistogramFrame SelectedFrame() =>
        history.Frames[selectedFrameIndex].Select(frameSelection.Pool, frameSelection.Successful, RegionPoolIds);

    private void RebuildFrames(bool notify = true, bool clearBin = true, bool poolChanged = false)
    {
        var successful = SelectedHistogram == "Successful";
        frameSelection = (SelectedPool.Index, successful);
        current = SelectedFrame();
        var maximum = history.FrequencyLimit(SelectedPool.Index, successful);
        hasHistograms = maximum >= 0;
        if (!LegendScale.IsAdjustable)
        {
            AllBounds = history.Bounds;
            FrequencyMaximum = Math.Max(1, maximum);
            NotifyScale();
        }
        else if (!poolChanged)
        {
            if (updatingSummary && (IsPlaying || latticePlaying)) scaleUpdatePending = true;
            else UpdateGridScale();
        }
        if (!notify) return;
        NotifyFrame(clearBin);
    }

    private void UpdateGridScale()
    {
        scaleUpdatePending = false;
        var (bounds, counts) = history.EndpointHistogram(frameSelection.Successful);
        AllBounds = bounds;
        FrequencyMinimum = (long)counts.Minimum;
        FrequencyMaximum = (long)counts.Maximum;
        LegendScale.SetRange(FrequencyMinimum, FrequencyMaximum, integers: true, log: true);
        LegendScale.AdjustForEndpoints(history.Endpoints, counts);
        NotifyScale();
    }
    private void NotifyScale()
    {
        foreach (var name in new[] { nameof(AllBounds), nameof(FrequencyMinimum), nameof(FrequencyMaximum),
            nameof(FrequencyMinimumLabel), nameof(FrequencyMaximumLabel) })
            OnPropertyChanged(name);
    }
    internal void SetLatticePlaying(bool playing)
    {
        latticePlaying = playing;
        if (scaleUpdatePending && !playing && !IsPlaying) UpdateGridScale();
    }
    internal void SetFrame(int index)
    {
        if (index == selectedFrameIndex || Navigation?.RequestFrame(index) == false) return;
        selectedFrameIndex = index;
        current = SelectedFrame();
        NotifyFrame(clearBin: !KeepBinOnGenerationChange);
        if (IsPlaying) Navigation?.PlaybackFrameReady();
    }
    private void NotifyFrame(bool clearBin = true)
    {
        if (clearBin) selectedPosition = null;
        NotifyHistogram(frameChanged: true);
    }
    private void NotifyHistogram(bool frameChanged = false)
    {
        if (frameChanged)
        {
            OnPropertyChanged(nameof(SelectedFrameIndex));
            OnPropertyChanged(nameof(SelectedGeneration));
        }
        foreach (var name in new[] { nameof(Visits),
            nameof(Status), nameof(EmptyMessage), nameof(SelectedPosition), nameof(SelectionText) })
            OnPropertyChanged(name);
        NotifyCommands();
    }
    private void NotifyCommands()
    {
        PreviousCommand.RaiseCanExecuteChanged(); NextCommand.RaiseCanExecuteChanged();
        PlayPauseCommand.RaiseCanExecuteChanged(); SelectBinCommand.RaiseCanExecuteChanged();
    }
    private void TogglePlayback()
    {
        if (IsPlaying) { Pause(); return; }
        if (SelectedFrameIndex == LastFrameIndex) SetFrame(0);
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PlaybackInterval };
            timer.Tick += OnTick;
        }
        isPlaying = true;
        OnPropertyChanged(nameof(IsPlaying)); OnPropertyChanged(nameof(PlayPauseLabel));
        timer.Start();
        Navigation?.PlaybackFrameReady();
    }
    private void OnTick(object? sender, EventArgs e) => AdvanceFrame();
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
        if (scaleUpdatePending && !latticePlaying) UpdateGridScale();
        OnPropertyChanged(nameof(IsPlaying)); OnPropertyChanged(nameof(PlayPauseLabel));
    }
    public void Dispose()
    {
        Pause(); disposed = true; Navigation = null;
        if (timer is not null) { timer.Tick -= OnTick; timer = null; }
        NotifyCommands();
    }
}
