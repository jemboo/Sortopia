using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.WPF.Commands;
using Sortopia.Workspaces.Persistence;
using System.Windows.Threading;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record LatticePoolNode(int Index, Guid Id, int X, int Y, int Count, int Successful,
    int BestUnsorted, IReadOnlySet<Guid> MemberIds)
{
    public string Label => $"Pool {Index + 1} · ({X}, {Y})";
    public string Details => $"{Label}\n{Id}\n{Count:N0} members · {Successful:N0} successful · best unsorted {BestUnsorted:N0}";
}

public sealed record LatticeTransfer(sorterPoolMigrationEvent Event, LatticePoolNode Source, LatticePoolNode Destination)
{
    public int Generation => Event.Generation;
    public Guid MemberId => Event.MemberId;
    public string Member => MemberId.ToString()[..8];
    public string From => Source.Label;
    public string To => Destination.Label;
    public string Outcome => Event.Retained ? "Retained" : "Discarded";
    public string Explanation => $"Generation {Generation:N0} · member {MemberId}\n{From} → {To}\n"
        + $"{Outcome} by destination selection at that generation. Already present before exchange: {(Event.AlreadyPresent ? "Yes" : "No")}.\n"
        + "Every delivered copy is recorded, including copies merged with residents or other incoming copies. Later survival may differ.";
}

public sealed record LatticeRoute(LatticePoolNode Source, LatticePoolNode Destination, int Count);
public sealed record LatticeSnapshotChoice(int Generation, string Path)
{
    public string Label => $"After generation {Generation:N0}";
}
public sealed record LatticeGenerationChoice(int? Generation)
{
    public string Label => Generation is { } generation ? $"Generation {generation:N0}" : "All recorded generations";
}

/// <summary>Displays recorded exports, including discarded and duplicate copies. Never infers events from survivors.</summary>
public sealed class ToroidalLatticeViewModel : ViewModelBase, IDisposable
{
    private readonly sorterPoolSet current;
    private readonly string root, path;
    private CancellationTokenSource? request;
    private bool disposed;
    private bool isPlaying;
    private DispatcherTimer? playbackTimer;
    private double playbackSpeed = 1;
    private LatticePoolNode? selectedPool;
    private Guid? selectedMemberId;
    private LatticeSnapshotChoice? comparison;
    private LatticeGenerationChoice? generation;
    private int generationIndex;
    private LatticeTransfer? selectedTransfer;
    private string status = "", error = "";
    private IReadOnlyList<LatticeTransfer> transfers = [];
    private readonly Dictionary<(int, int), LatticePoolNode> positions;

    public ToroidalLatticeViewModel(string root, string path, sorterPoolSet current, Action<int> selectPool)
    {
        this.root = root; this.path = path; this.current = current;
        var lattice = current.Lattice?.Value ?? throw new ArgumentException("A mapped pool set is required.");
        if (lattice.Lengths.Length != 2) throw new ArgumentException("A 2D lattice is required.");
        Width = lattice.Lengths[0]; Height = lattice.Lengths[1];
        Nodes = current.Pools.Select((pool, index) =>
        {
            var coords = lattice.Positions[pool.Id].Coords;
            return new LatticePoolNode(index, pool.Id, coords[0], coords[1], pool.Members.Length,
                pool.Members.Count(m => SorterEval.getUnsortedCount(m.Evaluation) == 0),
                pool.Members.Min(m => SorterEval.getUnsortedCount(m.Evaluation)), pool.Members.Select(m => (Guid)m.Id).ToHashSet());
        }).ToArray();
        positions = Nodes.ToDictionary(n => (n.X, n.Y));
        SelectPoolCommand = new(value => { if (value is LatticePoolNode node && Nodes.Contains(node)) selectPool(node.Index); }, () => !disposed);
        LoadComparisonsCommand = new(() => PendingComparison = LoadComparisonsAsync(), () => !disposed && !IsBusy && HasRecordedHistory);
        CancelCommand = new(Cancel, () => IsBusy);
        PreviousCommand = new(() => StepGeneration(-1), () => CanNavigate && GenerationIndex != 1);
        NextCommand = new(() => StepGeneration(1), () => CanNavigate && GenerationIndex < Generations.Count - 1);
        PlayPauseCommand = new(TogglePlayback, () => !disposed && !IsBusy && (IsPlaying || Generations.Count > 2));
        InspectTransferCommand = new(value =>
        {
            if (value is not LatticeTransfer transfer || !VisibleTransfers.Contains(transfer)) return;
            var location = transfer.Destination.MemberIds.Contains(transfer.MemberId) ? transfer.Destination
                : Nodes.FirstOrDefault(node => node.MemberIds.Contains(transfer.MemberId));
            if (location is null)
            {
                Status = $"Member {transfer.MemberId} no longer exists in generation {current.Generation:N0}. Its recorded copy and selection outcome remain available.";
                return;
            }
            selectPool(location.Index); InspectMember?.Invoke(transfer.MemberId);
        }, () => !disposed);
        if (current.MigrationLog is { } log)
        {
            comparison = new(log.Value.BaseGeneration, ""); Comparisons = [comparison];
            SetEvents(log.Value.Events.Reverse().ToArray(), log.Value.BaseGeneration);
        }
        else Status = "Actual migration events were not recorded in this snapshot. Older snapshots cannot supply an exact event history.";
    }

    public Action<Guid>? InspectMember { get; set; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<LatticePoolNode> Nodes { get; }
    public bool HasRecordedHistory => current.MigrationLog is not null;
    public string Summary => $"{Width:N0} × {Height:N0} torus · {Nodes.Count:N0} occupied / {(long)Width * Height:N0} sites · snapshot {current.Generation:N0}";
    public string Legend => "Blue: selected · teal: neighbors · gold ring: selected member · arrows: recorded copies (counts include discarded copies). Opposite edges join.";
    public bool IsBusy => request is not null;
    public bool IsPlaying => isPlaying;
    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";
    public IReadOnlyList<double> PlaybackSpeeds { get; } = Array.AsReadOnly<double>([0.25, 0.5, 1, 2, 4]);
    public double PlaybackSpeed
    {
        get => playbackSpeed;
        set
        {
            if (disposed || !PlaybackSpeeds.Contains(value) || !SetProperty(ref playbackSpeed, value)) return;
            if (playbackTimer is not null) playbackTimer.Interval = PlaybackInterval;
            OnPropertyChanged(nameof(PlaybackSpeedDescription));
        }
    }
    private TimeSpan PlaybackInterval => TimeSpan.FromMilliseconds(750 / PlaybackSpeed);
    public string PlaybackSpeedDescription => $"{PlaybackSpeed:0.##}× speed · {PlaybackInterval.TotalMilliseconds:0.#} ms per recorded migration generation";
    private bool CanNavigate => !disposed && !IsBusy && Generations.Count > 1;
    // Index zero is the combined view, never a playback frame.
    private int GenerationIndex => generationIndex;
    public string PlaybackStatus => Generations.Count <= 1 ? "No recorded migration generations to play."
        : Generation?.Generation is { } g ? $"Generation {g:N0} · {GenerationIndex:N0} / {Generations.Count - 1:N0} recorded generations"
        : $"All {Generations.Count - 1:N0} recorded migration generations";
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Error { get => error; private set => SetProperty(ref error, value); }
    public IReadOnlyList<LatticeSnapshotChoice> Comparisons { get; private set; } = [];
    public IReadOnlyList<LatticeGenerationChoice> Generations { get; private set; } = [];
    public IReadOnlyList<LatticeRoute> Routes { get; private set; } = [];
    public IReadOnlyList<LatticeTransfer> VisibleTransfers { get; private set; } = [];
    public string TransferSummary => $"Recorded copies involving this pool ({VisibleTransfers.Count:N0})";
    public string SelectionSummary => SelectedPool is { } pool
        ? $"{pool.Label} · {pool.Count:N0} members · {pool.Successful:N0} successful · {Neighbors(pool).Count:N0} neighbors"
        : "Select a pool to inspect its members. Arrow keys move across the torus.";
    public LatticePoolNode? SelectedPool
    {
        get => selectedPool;
        private set { if (SetProperty(ref selectedPool, value)) { Pause(); RefreshSelection(); } }
    }
    public Guid? SelectedMemberId { get => selectedMemberId; set => SetProperty(ref selectedMemberId, value); }
    public LatticeTransfer? SelectedTransfer
    {
        get => selectedTransfer;
        set
        {
            if (value is not null && !VisibleTransfers.Contains(value) || !SetProperty(ref selectedTransfer, value)) return;
            if (value is not null) Pause();
            RefreshRoutes();
        }
    }
    public LatticeGenerationChoice? Generation
    {
        get => generation;
        set
        {
            if (disposed || value is null || Equals(generation, value)) return;
            for (var index = 0; index < Generations.Count; index++)
                if (Equals(Generations[index], value)) { Pause(); SetGeneration(index); return; }
        }
    }
    public LatticeSnapshotChoice? Comparison
    {
        get => comparison;
        set
        {
            if (value is null || !Comparisons.Contains(value) || !SetProperty(ref comparison, value)) return;
            PendingComparison = LoadComparisonAsync(value);
        }
    }
    internal Task PendingComparison { get; private set; } = Task.CompletedTask;
    public RelayCommand SelectPoolCommand { get; }
    public RelayCommand InspectTransferCommand { get; }
    public RelayCommand LoadComparisonsCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand PlayPauseCommand { get; }

    private void SetGeneration(int index)
    {
        generationIndex = index;
        if (SetProperty(ref generation, Generations[index], nameof(Generation))) RefreshSelection();
        NotifyPlayback();
    }
    private void StepGeneration(int direction)
    {
        if (!CanNavigate) return;
        Pause();
        var index = GenerationIndex;
        SetGeneration(index == 0 ? (direction > 0 ? 1 : Generations.Count - 1)
            : Math.Clamp(index + direction, 1, Generations.Count - 1));
    }
    private void TogglePlayback()
    {
        if (IsPlaying) { Pause(); return; }
        if (!CanNavigate || Generations.Count <= 2) return;
        if (GenerationIndex <= 0 || GenerationIndex == Generations.Count - 1) SetGeneration(1);
        // A manually selected transfer must not hide the other copies in the first frame.
        SelectedTransfer = null;
        if (playbackTimer is null)
        {
            playbackTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PlaybackInterval };
            playbackTimer.Tick += OnPlaybackTick;
        }
        isPlaying = true; NotifyPlayback(); playbackTimer.Start();
    }
    private void OnPlaybackTick(object? sender, EventArgs args) => AdvanceFrame();
    internal void AdvanceFrame()
    {
        if (!IsPlaying || disposed) return;
        if (!CanNavigate) { Pause(); return; }
        if (GenerationIndex < Generations.Count - 1) SetGeneration(GenerationIndex + 1);
        if (GenerationIndex == Generations.Count - 1) Pause();
    }
    public void Pause()
    {
        playbackTimer?.Stop();
        if (!isPlaying) return;
        isPlaying = false; NotifyPlayback();
    }
    private void NotifyPlayback()
    {
        OnPropertyChanged(nameof(IsPlaying)); OnPropertyChanged(nameof(PlayPauseLabel)); OnPropertyChanged(nameof(PlaybackStatus));
        PreviousCommand.RaiseCanExecuteChanged(); NextCommand.RaiseCanExecuteChanged(); PlayPauseCommand.RaiseCanExecuteChanged();
    }
    public void SelectPool(int index) => SelectedPool = Nodes.FirstOrDefault(n => n.Index == index);
    public LatticePoolNode? At(int x, int y) => positions.GetValueOrDefault(
        ((int)(((long)x % Width + Width) % Width), (int)(((long)y % Height + Height) % Height)));
    public IReadOnlyList<LatticePoolNode> Neighbors(LatticePoolNode node) =>
        new[] { At(node.X == 0 ? Width - 1 : node.X - 1, node.Y), At(node.X == Width - 1 ? 0 : node.X + 1, node.Y),
            At(node.X, node.Y == 0 ? Height - 1 : node.Y - 1), At(node.X, node.Y == Height - 1 ? 0 : node.Y + 1) }
        .OfType<LatticePoolNode>().Where(n => n.Id != node.Id).DistinctBy(n => n.Id).ToArray();

    private void RefreshSelection()
    {
        selectedTransfer = null; OnPropertyChanged(nameof(SelectedTransfer));
        VisibleTransfers = transfers.Where(t => (t.Destination.Id == SelectedPool?.Id || t.Source.Id == SelectedPool?.Id)
            && (Generation?.Generation is not { } g || t.Generation == g)).ToArray();
        OnPropertyChanged(nameof(VisibleTransfers)); OnPropertyChanged(nameof(TransferSummary)); OnPropertyChanged(nameof(SelectionSummary));
        RefreshRoutes();
    }
    private void RefreshRoutes()
    {
        var events = SelectedTransfer is { } selected ? [selected] : VisibleTransfers;
        Routes = events.GroupBy(t => (t.Source.Id, t.Destination.Id))
            .Select(group => new LatticeRoute(group.First().Source, group.First().Destination, group.Count())).ToArray();
        OnPropertyChanged(nameof(Routes));
    }
    private void SetEvents(sorterPoolMigrationEvent[] events, int fromGeneration)
    {
        Pause();
        var nodes = Nodes.ToDictionary(n => n.Id);
        transfers = events.Select(e => new LatticeTransfer(e, nodes[e.SourcePoolId], nodes[e.DestinationPoolId])).ToArray();
        Generations = [new(null), ..events.Select(e => e.Generation).Distinct().Order().Select(g => new LatticeGenerationChoice(g))];
        generationIndex = 0; generation = Generations[0]; OnPropertyChanged(nameof(Generations)); OnPropertyChanged(nameof(Generation));
        RefreshSelection();
        NotifyPlayback();
        Status = $"Recorded generations ({fromGeneration:N0}, {current.Generation:N0}]: {events.Length:N0} copies; "
            + $"{events.Count(e => e.Retained):N0} retained, {events.Count(e => !e.Retained):N0} discarded at destination selection. Pool contents show the final snapshot.";
    }
    private void ClearEvents()
    {
        Pause();
        transfers = []; Generations = []; generation = null; generationIndex = 0;
        OnPropertyChanged(nameof(Generations)); OnPropertyChanged(nameof(Generation)); RefreshSelection();
        NotifyPlayback();
    }

    public async Task LoadComparisonsAsync()
    {
        if (disposed || !HasRecordedHistory) return;
        Cancel(); ClearEvents();
        comparison = null; Comparisons = []; OnPropertyChanged(nameof(Comparison)); OnPropertyChanged(nameof(Comparisons));
        using var pending = new CancellationTokenSource();
        request = pending; NotifyBusy(); Error = ""; Status = "Finding recorded migration intervals…";
        LatticeSnapshotChoice? latest = null;
        try
        {
            var files = await Task.Run(() => FileInspection.listPoolSnapshots(WorkspaceFileInspection.checkedPath(root, path), pending.Token), pending.Token);
            if (pending.IsCancellationRequested || disposed) return;
            var start = current.MigrationLog!.Value.BaseGeneration;
            Comparisons = files.Where(f => f.Generation < current.Generation).Select(f => new LatticeSnapshotChoice(f.Generation, f.Path))
                .Append(new(start, "")).DistinctBy(c => c.Generation).OrderByDescending(c => c.Generation).ToArray();
            OnPropertyChanged(nameof(Comparisons)); latest = Comparisons.First(c => c.Generation == start);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!pending.IsCancellationRequested && !disposed) { Error = e.GetBaseException().Message; Status = "Migration history unavailable."; } }
        finally { if (ReferenceEquals(request, pending)) { request = null; NotifyBusy(); } }
        if (latest is not null && !disposed && !pending.IsCancellationRequested)
        {
            comparison = latest; OnPropertyChanged(nameof(Comparison)); await LoadComparisonAsync(latest);
        }
    }

    public async Task LoadComparisonAsync(LatticeSnapshotChoice choice)
    {
        if (disposed || !Comparisons.Contains(choice)) return;
        Cancel(); ClearEvents();
        using var pending = new CancellationTokenSource();
        request = pending; NotifyBusy(); Error = "";
        Status = $"Loading recorded copies after generation {choice.Generation:N0}…";
        try
        {
            var events = await Task.Run(() => FileInspection.loadPoolMigrationEvents(
                WorkspaceFileInspection.checkedPath(root, path), current, choice.Generation, pending.Token), pending.Token);
            if (pending.IsCancellationRequested || disposed) return;
            SetEvents(events, choice.Generation);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!pending.IsCancellationRequested && !disposed) { Error = e.GetBaseException().Message; Status = "Migration history unavailable. No partial or inferred paths are shown."; } }
        finally { if (ReferenceEquals(request, pending)) { request = null; NotifyBusy(); } }
    }
    private void NotifyBusy() { OnPropertyChanged(nameof(IsBusy)); LoadComparisonsCommand.RaiseCanExecuteChanged(); CancelCommand.RaiseCanExecuteChanged(); NotifyPlayback(); }
    public void Cancel()
    {
        Pause();
        if (request is not null) Status = "History loading stopped. Choose Load earlier events to retry.";
        request?.Cancel(); request = null; NotifyBusy();
    }
    public void Dispose()
    {
        disposed = true; Cancel(); InspectMember = null; ClearEvents();
        if (playbackTimer is not null) { playbackTimer.Tick -= OnPlaybackTick; playbackTimer = null; }
    }
}
