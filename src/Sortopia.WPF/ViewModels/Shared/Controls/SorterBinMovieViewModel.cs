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
    private PoolHistogramFrame[] frames = [];
    private readonly Dictionary<int, (PoolSummaryFrame Source, PoolHistogramFrame Frame)> selectedFrames = [];
    private (int? Pool, bool Successful) frameSelection;
    private string selectedHistogram = "Successful";
    private HistogramPoolOption selectedPool;
    private HistogramPoolOption? latticePool;
    private bool restrictToLatticePool;
    private int selectedFrameIndex;
    private Point? selectedPosition;
    private bool isPlaying, disposed, updatingSummary;
    private DispatcherTimer? timer;

    public SorterBinMovieViewModel(sorterPoolSummarySet summary) : this(PoolSummaryFrames.Create(summary)) { }
    internal static SorterBinMovieViewModel FromHistory(PoolSummaryFrames summary) => new(summary);
    private SorterBinMovieViewModel(PoolSummaryFrames summary)
    {
        SetSummaryData(summary);
        selectedPool = PoolOptions[0];
        PreviousCommand = new RelayCommand(() => SelectedFrameIndex--, () => !disposed && SelectedFrameIndex > 0);
        NextCommand = new RelayCommand(() => SelectedFrameIndex++, () => !disposed && SelectedFrameIndex < LastFrameIndex);
        PlayPauseCommand = new RelayCommand(TogglePlayback, () => !disposed && HasMultipleGenerations && frames.Any(frame => frame.MissingPools == 0 && frame.PoolCount > 0));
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
    public Rect AllBounds { get; private set; }
    public long FrequencyMaximum { get; private set; }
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
        set { if (!updatingSummary && value is not null && PoolOptions.Contains(value) && SetProperty(ref selectedPool, value)) { Pause(); RebuildFrames(); } }
    }
    internal void SetLatticePool(int? index, string? label, bool selectCurrent)
    {
        if (disposed || updatingSummary) return;
        restrictToLatticePool = true;
        var all = PoolOptions.First(pool => pool.Index is null);
        // An unsampled lattice pool still needs its own choice and an empty histogram.
        latticePool = index is null ? null : PoolOptions.FirstOrDefault(pool => pool.Index == index && (label is null || pool.Label == label))
            ?? new HistogramPoolOption(index, label ?? $"Pool {index}");
        HistogramPoolOption[] options = latticePool is null ? [all] : [all, latticePool];
        var next = (selectCurrent || SelectedPool.Index is not null) && latticePool is not null ? latticePool : all;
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
            if (updatingSummary) return;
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
    private PoolHistogramFrame Current => frames[SelectedFrameIndex];
    public EvolutionVisits Visits => Current.Visits;
    public Point? SelectedPosition => selectedPosition;
    internal long? SelectedBinCount => SelectedPosition is { } point && Current.MissingPools == 0 && Current.PoolCount > 0
        ? Visits.Counts.GetValueOrDefault(point) : null;
    internal bool KeepBinOnGenerationChange { get; set; }
    internal IReadOnlySet<Guid>? SelectedBinPoolIds() =>
        SelectedPosition is { } point && SelectedBinCount > 0
            ? history.Frames[SelectedFrameIndex].PoolsInBin(frameSelection.Pool, frameSelection.Successful, point)
            : null;
    public string EmptyMessage => Current.MissingPools > 0 ? "Histograms unavailable."
        : Current.PoolCount == 0 ? "No sample for this pool." : $"No {SelectedHistogram.ToLowerInvariant()} sorters.";
    public string Status => Current.PoolCount == 0 ? $"Generation {SelectedGeneration:N0}: no saved sample for {SelectedPool.Label}."
        : Current.MissingPools > 0 ? $"Generation {SelectedGeneration:N0}: histograms were not recorded for {Current.MissingPools:N0} of {Current.PoolCount:N0} selected pools."
        : $"Generation {SelectedGeneration:N0} · {SelectedFrameIndex + 1:N0} of {Generations.Count:N0} saved frames · {Current.PoolCount:N0} pools · {Current.Members:N0} {SelectedHistogram.ToLowerInvariant()} sorters · {Visits.Counts.Count:N0} occupied bins";
    public string SelectionText => SelectedPosition is { } point
        ? $"Stage count {point.X:N0} · CE count {point.Y:N0} · {Visits.Counts.GetValueOrDefault(point):N0} sorters"
        : "Select a bin to see its count. Axes stay fixed across generations and populations.";

    private void SetSummaryData(PoolSummaryFrames summary)
    {
        if (testsId != Guid.Empty && summary.TestsId != testsId)
            throw new InvalidOperationException("Updated history belongs to a different test set.");
        var existingOptions = PoolOptions.Where(pool => pool.Index is not null).ToDictionary(pool => pool.Index!.Value);
        IEnumerable<int?> indices = restrictToLatticePool ? latticePool is null ? [] : new[] { latticePool.Index }
            : summary.Indices.Values.Select(index => (int?)index).Distinct().Order();
        var options = new int?[] { null }.Concat(indices)
            .Select(index => (index is null ? PoolOptions.FirstOrDefault(pool => pool.Index is null) : existingOptions.GetValueOrDefault(index.Value))
                ?? new HistogramPoolOption(index, index is null ? "All pools" : $"Pool {index}")).ToArray();
        testsId = summary.TestsId;
        history = summary;
        Generations = summary.Generations;
        PoolOptions = options;
        AllBounds = summary.Bounds;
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
            foreach (var name in new[] { nameof(Generations), nameof(PoolOptions), nameof(SelectedPool), nameof(AllBounds),
                nameof(LastFrameIndex), nameof(HasMultipleGenerations), nameof(FrequencyMaximum), nameof(FrequencyMaximumLabel) })
                OnPropertyChanged(name);
            NotifyFrame(clearBin: false);
            if (IsPlaying && !PlayPauseCommand.CanExecute(null)) Pause();
        }
        finally { updatingSummary = false; }
    }

    private void RebuildFrames(bool notify = true)
    {
        var successful = SelectedHistogram == "Successful";
        var selection = (SelectedPool.Index, successful);
        if (selection != frameSelection) { selectedFrames.Clear(); frameSelection = selection; }
        frames = history.Frames.Select(frame =>
        {
            if (selectedFrames.TryGetValue(frame.Generation, out var cached) && ReferenceEquals(frame, cached.Source)) return cached.Frame;
            var selected = frame.Select(SelectedPool.Index, successful);
            selectedFrames[frame.Generation] = (frame, selected);
            return selected;
        }).ToArray();
        if (selectedFrames.Count > frames.Length)
        {
            var generations = Generations.ToHashSet();
            foreach (var generation in selectedFrames.Keys.Where(generation => !generations.Contains(generation)).ToArray()) selectedFrames.Remove(generation);
        }
        FrequencyMaximum = Math.Max(1, frames.Max(frame => frame.Visits.Maximum));
        if (!notify) return;
        OnPropertyChanged(nameof(FrequencyMaximum)); OnPropertyChanged(nameof(FrequencyMaximumLabel));
        NotifyFrame();
    }
    private void SetFrame(int index)
    {
        if (index == selectedFrameIndex) return;
        selectedFrameIndex = index;
        NotifyFrame(clearBin: !KeepBinOnGenerationChange);
    }
    private void NotifyFrame(bool clearBin = true)
    {
        if (clearBin) selectedPosition = null;
        foreach (var name in new[] { nameof(SelectedFrameIndex), nameof(SelectedGeneration), nameof(Visits), nameof(Status), nameof(EmptyMessage), nameof(SelectedPosition), nameof(SelectionText) })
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
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += OnTick;
        }
        isPlaying = true;
        OnPropertyChanged(nameof(IsPlaying)); OnPropertyChanged(nameof(PlayPauseLabel));
        timer.Start();
    }
    private void OnTick(object? sender, EventArgs e) => AdvanceFrame();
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
        isPlaying = false;
        OnPropertyChanged(nameof(IsPlaying)); OnPropertyChanged(nameof(PlayPauseLabel));
    }
    public void Dispose()
    {
        Pause(); disposed = true;
        if (timer is not null) { timer.Tick -= OnTick; timer = null; }
        NotifyCommands();
    }
}
