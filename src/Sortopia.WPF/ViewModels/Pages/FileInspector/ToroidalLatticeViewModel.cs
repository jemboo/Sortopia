using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.WPF.Commands;
using Sortopia.Workspaces.Persistence;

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
    private LatticePoolNode? selectedPool;
    private Guid? selectedMemberId;
    private LatticeSnapshotChoice? comparison;
    private LatticeGenerationChoice? generation;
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
        private set { if (SetProperty(ref selectedPool, value)) RefreshSelection(); }
    }
    public Guid? SelectedMemberId { get => selectedMemberId; set => SetProperty(ref selectedMemberId, value); }
    public LatticeTransfer? SelectedTransfer
    {
        get => selectedTransfer;
        set
        {
            if (value is not null && !VisibleTransfers.Contains(value) || !SetProperty(ref selectedTransfer, value)) return;
            RefreshRoutes();
        }
    }
    public LatticeGenerationChoice? Generation
    {
        get => generation;
        set { if (value is not null && Generations.Contains(value) && SetProperty(ref generation, value)) RefreshSelection(); }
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
        var nodes = Nodes.ToDictionary(n => n.Id);
        transfers = events.Select(e => new LatticeTransfer(e, nodes[e.SourcePoolId], nodes[e.DestinationPoolId])).ToArray();
        Generations = [new(null), ..events.Select(e => e.Generation).Distinct().Order().Select(g => new LatticeGenerationChoice(g))];
        generation = Generations[0]; OnPropertyChanged(nameof(Generations)); OnPropertyChanged(nameof(Generation));
        RefreshSelection();
        Status = $"Recorded generations ({fromGeneration:N0}, {current.Generation:N0}]: {events.Length:N0} copies; "
            + $"{events.Count(e => e.Retained):N0} retained, {events.Count(e => !e.Retained):N0} discarded at destination selection. Pool contents show the final snapshot.";
    }
    private void ClearEvents()
    {
        transfers = []; Generations = []; generation = null;
        OnPropertyChanged(nameof(Generations)); OnPropertyChanged(nameof(Generation)); RefreshSelection();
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
    private void NotifyBusy() { OnPropertyChanged(nameof(IsBusy)); LoadComparisonsCommand.RaiseCanExecuteChanged(); CancelCommand.RaiseCanExecuteChanged(); }
    public void Cancel()
    {
        if (request is not null) Status = "History loading stopped. Choose Load earlier events to retry.";
        request?.Cancel(); request = null; NotifyBusy();
    }
    public void Dispose() { disposed = true; Cancel(); InspectMember = null; ClearEvents(); }
}
