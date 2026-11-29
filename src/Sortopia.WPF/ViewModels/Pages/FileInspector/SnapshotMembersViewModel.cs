using Microsoft.FSharp.Core;
using System.Windows;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Models.Sorting;
using Sortopia.Sorting.Networks;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record SnapshotPoolChoice(int Index, sorterPool Pool)
{
    public string Label => $"Pool {Index + 1} · {Pool.Members.Length:N0} members";
}

public sealed record SnapshotMemberRow(int Number, sorterPoolMember Member)
{
    public Guid Id => Member.Id;
    public string ShortId => Id.ToString()[..8];
    public int Born => Member.ParentId is null ? 0 : Member.Birthday + 1;
    public int MutationIndex => Member.MutationIndex;
    public int CeCount => SorterEval.getCeLength(Member.Evaluation);
    public int StageCount => SorterEval.getStageLength(Member.Evaluation);
    public int UnsortedCount => SorterEval.getUnsortedCount(Member.Evaluation);
}

public sealed record SnapshotAncestorRow(int Number, sorterPoolAncestor Ancestor, string Role, int? BirthMutationIndex)
{
    public Guid Id => Ancestor.Id;
    public string ShortId => Id.ToString()[..8];
    public int Born => Ancestor.ParentId is null ? 0 : Ancestor.Birthday + 1;
}

/// <summary>Loads one population and one selected lineage on demand. No reads or writes occur during folder listing.</summary>
public sealed class SnapshotMembersViewModel(string root, string path) : ViewModelBase, IDisposable
{
    private sorterPoolSet? snapshot;
    private SnapshotPoolChoice? selectedPool;
    private SnapshotMemberRow? selectedMember;
    private SnapshotAncestorRow? selectedAncestor;
    private CancellationTokenSource? loadRequest, lineageRequest, previewRequest;
    private bool disposed;
    private IReadOnlyList<SnapshotPoolChoice> pools = [];
    private IReadOnlyList<SnapshotMemberRow> members = [];
    private Point? memberPositionFilter;
    private bool refreshingVisibleMembers;
    private IReadOnlyList<SnapshotAncestorRow> lineage = [];
    private string title = "Snapshot members", status = "Load this snapshot to select a pool member and inspect its ancestry.", error = "";
    private string ancestryStatus = "Select a member, then choose View ancestors.", previewTitle = "", previewDetails = "", previewStatus = "";
    private NetworkDefinition? network;
    private int selectedTab;
    private double zoom = 0.75;
    private RelayCommand? loadCommand, ancestorsCommand, cancelCommand, selectMemberPointCommand, showAllMembersCommand;
    public RelayCommand LoadCommand => loadCommand ??= new(async () => await LoadAsync(), () => !disposed && loadRequest is null);
    public RelayCommand AncestorsCommand => ancestorsCommand ??= new(async () => await LoadAncestorsAsync(), () => CanViewAncestors);
    public RelayCommand CancelCommand => cancelCommand ??= new(Cancel, () => IsBusy);
    public RelayCommand SelectMemberPointCommand => selectMemberPointCommand ??= new(value =>
    {
        if (value is not Point point || !MemberPlot.Counts.ContainsKey(point)) return;
        SelectedTab = 0;
        FilterMembers(point);
    }, () => !disposed && Members.Count > 0);
    public RelayCommand ShowAllMembersCommand => showAllMembersCommand ??= new(() => FilterMembers(null), () => !disposed && HasMemberFilter);

    public string Title { get => title; private set => SetProperty(ref title, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Error { get => error; private set => SetProperty(ref error, value); }
    public string AncestryStatus { get => ancestryStatus; private set => SetProperty(ref ancestryStatus, value); }
    public string PreviewTitle { get => previewTitle; private set => SetProperty(ref previewTitle, value); }
    public string PreviewDetails { get => previewDetails; private set => SetProperty(ref previewDetails, value); }
    public string PreviewStatus { get => previewStatus; private set => SetProperty(ref previewStatus, value); }
    public NetworkDefinition? Network { get => network; private set => SetProperty(ref network, value); }
    public bool HasSnapshot => snapshot is not null;
    public bool IsBusy => loadRequest is not null || lineageRequest is not null || previewRequest is not null;
    public bool CanViewAncestors => !disposed && loadRequest is null && lineageRequest is null && SelectedMember is not null
        && SelectedPool?.Pool.Genealogy is { } genealogy && genealogy.Value.BaseGeneration < snapshot!.Generation;
    public int SelectedTab
    {
        get => selectedTab;
        set
        {
            if (!SetProperty(ref selectedTab, value)) return;
            PendingPreview = value == 1 && SelectedAncestor is { } ancestor
                ? ShowModelAsync(ancestor.Ancestor.Model, ancestor.Role, ancestor.Id, ancestor.Ancestor.ParentId?.Value, ancestor.Ancestor.MutationMod)
                : ShowModelAsync(SelectedMember?.Member.Model, "Selected member", SelectedMember?.Id, SelectedMember?.Member.ParentId?.Value, SelectedMember?.Member.MutationMod);
        }
    }
    public double Zoom { get => zoom; set => SetProperty(ref zoom, Math.Clamp(value, 0.25, 1.5)); }
    public IReadOnlyList<SnapshotPoolChoice> Pools { get => pools; private set => SetProperty(ref pools, value); }
    public IReadOnlyList<SnapshotMemberRow> Members
    {
        get => members;
        private set
        {
            if (!SetProperty(ref members, value)) return;
            MemberPlot = EvolutionVisits.FromCounts(value.Select(row => new KeyValuePair<Point, long>(MemberPosition(row), 1)));
            OnPropertyChanged(nameof(MemberPlot)); OnPropertyChanged(nameof(MemberPlotSelection));
            FilterMembers(null);
            selectMemberPointCommand?.RaiseCanExecuteChanged();
        }
    }
    public IReadOnlyList<SnapshotMemberRow> VisibleMembers { get; private set; } = [];
    public bool HasMemberFilter => memberPositionFilter is not null;
    public string MemberFilterSummary => memberPositionFilter is { } point
        ? $"{VisibleMembers.Count:N0} of {Members.Count:N0} members · {point.X:N0} CEs, {point.Y:N0} stages" : "";
    private void FilterMembers(Point? position)
    {
        memberPositionFilter = position;
        var selection = SelectedMember;
        var visible = position is { } point ? Members.Where(row => MemberPosition(row) == point).ToArray() : Members;
        if (!VisibleMembers.SequenceEqual(visible))
        {
            // Replacing ItemsSource briefly clears WPF's selection. Preserve a member
            // that is still visible, including its loaded ancestry and network preview.
            refreshingVisibleMembers = true;
            try { VisibleMembers = visible; OnPropertyChanged(nameof(VisibleMembers)); }
            finally { refreshingVisibleMembers = false; }
        }
        SelectedMember = selection is not null && VisibleMembers.Contains(selection) ? selection : VisibleMembers.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedMember));
        OnPropertyChanged(nameof(HasMemberFilter)); OnPropertyChanged(nameof(MemberFilterSummary));
        showAllMembersCommand?.RaiseCanExecuteChanged();
    }
    public EvolutionVisits MemberPlot { get; private set; } = EvolutionVisits.Empty;
    private static Point MemberPosition(SnapshotMemberRow row) => new(row.CeCount, row.StageCount);
    public Point? SelectedMemberPosition => SelectedMember is { } row ? MemberPosition(row) : null;
    public string MemberPlotSelection => SelectedMemberPosition is { } point
        ? $"{point.X:N0} CEs · {point.Y:N0} stages · {MemberPlot.Counts.GetValueOrDefault(point):N0} member(s) at this position"
        : "Select a plotted position to filter members, or a member to view its network.";
    public IReadOnlyList<SnapshotAncestorRow> Lineage { get => lineage; private set => SetProperty(ref lineage, value); }
    internal Task PendingPreview { get; private set; } = Task.CompletedTask;

    public SnapshotPoolChoice? SelectedPool
    {
        get => selectedPool;
        set
        {
            if (value is not null && !Pools.Contains(value)) return;
            if (!SetProperty(ref selectedPool, value)) return;
            SelectedMember = null;
            Members = value?.Pool.Members.Select((m, i) => new SnapshotMemberRow(i + 1, m)).ToArray() ?? [];
            SelectedTab = 0;
            NotifyCommands();
        }
    }
    public SnapshotMemberRow? SelectedMember
    {
        get => selectedMember;
        set
        {
            if (refreshingVisibleMembers || value is not null && !VisibleMembers.Contains(value)) return;
            if (!SetProperty(ref selectedMember, value)) return;
            OnPropertyChanged(nameof(SelectedMemberPosition)); OnPropertyChanged(nameof(MemberPlotSelection));
            ClearLineage();
            Error = "";
            AncestryStatus = SelectedPool?.Pool.Genealogy is not { } g ? "This snapshot has no recorded genealogy. Tracking was disabled or the snapshot predates tracking. Its members can still be viewed."
                : g.Value.BaseGeneration == snapshot?.Generation ? "Initial snapshot: there are no earlier ancestors to reconstruct."
                : $"View this member’s ancestors back to generation {g.Value.BaseGeneration:N0}.";
            PendingPreview = ShowModelAsync(value?.Member.Model, "Selected member", value?.Id, value?.Member.ParentId?.Value, value?.Member.MutationMod);
            NotifyCommands();
        }
    }
    public SnapshotAncestorRow? SelectedAncestor
    {
        get => selectedAncestor;
        set
        {
            if (value is not null && !Lineage.Contains(value)) return;
            if (!SetProperty(ref selectedAncestor, value) || value is null) return;
            PendingPreview = ShowModelAsync(value.Ancestor.Model, value.Role, value.Id, value.Ancestor.ParentId?.Value, value.Ancestor.MutationMod);
        }
    }

    public async Task LoadAsync()
    {
        if (disposed) return;
        Cancel();
        using var request = new CancellationTokenSource();
        loadRequest = request;
        snapshot = null; SelectedPool = null; Members = []; Pools = []; ClearLineage(); ClearPreview();
        Error = ""; Status = "Loading snapshot members…"; OnPropertyChanged(nameof(HasSnapshot)); NotifyCommands();
        try
        {
            var loaded = await Task.Run(() => FileInspection.loadPoolSnapshot(WorkspaceFileInspection.checkedPath(root, path), request.Token), request.Token);
            if (request.IsCancellationRequested || disposed) return;
            snapshot = loaded;
            Title = $"Snapshot · generation {loaded.Generation:N0}";
            Pools = loaded.Pools.Select((pool, index) => new SnapshotPoolChoice(index, pool)).ToArray();
            SelectedPool = Pools.FirstOrDefault();
            Status = $"{loaded.Pools.Sum(p => p.Members.Length):N0} members in {Pools.Count:N0} pools. Select a member to view its model network.";
            OnPropertyChanged(nameof(HasSnapshot));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) { Error = e.GetBaseException().Message; Status = "Snapshot could not be loaded."; } }
        finally { if (ReferenceEquals(loadRequest, request)) { loadRequest = null; NotifyCommands(); } }
    }

    public async Task LoadAncestorsAsync()
    {
        if (!CanViewAncestors || snapshot is not { } current || SelectedPool is not { } pool || SelectedMember is not { } member) return;
        ClearLineage();
        using var request = new CancellationTokenSource();
        lineageRequest = request;
        SelectedTab = 1; Error = ""; AncestryStatus = "Reconstructing ancestors from the previous snapshot…"; NotifyCommands();
        try
        {
            var ancestors = await Task.Run(() => FileInspection.loadPoolLineage(path, current, pool.Index, member.Id, request.Token), request.Token);
            if (request.IsCancellationRequested || disposed || !ReferenceEquals(SelectedMember, member)) return;
            Lineage = ancestors.Select((ancestor, i) => new SnapshotAncestorRow(i + 1, ancestor,
                ancestors.Length == 1 ? "Present in both snapshots" : i == 0 ? "Previous snapshot" : i == ancestors.Length - 1 ? "Selected survivor" : "Ancestor",
                ancestor.BirthMutationIndex?.Value)).ToArray();
            AncestryStatus = ancestors.Length == 1
                ? $"This member was already present in generation {pool.Pool.Genealogy.Value.BaseGeneration:N0}; there are no new ancestors in this interval."
                : $"{ancestors.Length - 1:N0} ancestors · generation {pool.Pool.Genealogy.Value.BaseGeneration:N0} → {current.Generation:N0}. Oldest first; select a row to view its model.";
            SelectedAncestor = Lineage.FirstOrDefault();
            await PendingPreview;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) { Error = $"Cannot reconstruct ancestors: {e.GetBaseException().Message}"; AncestryStatus = "Ancestry is unavailable for this selection."; } }
        finally { if (ReferenceEquals(lineageRequest, request)) { lineageRequest = null; NotifyCommands(); } }
    }

    private async Task ShowModelAsync(sorterModel? model, string label, Guid? id, Guid? parentId, int? mutationMod)
    {
        previewRequest?.Cancel(); previewRequest = null; ClearPreview();
        if (model is null || disposed) return;
        using var request = new CancellationTokenSource();
        previewRequest = request;
        PreviewTitle = label; PreviewStatus = "Drawing model network…";
        PreviewDetails = $"Member: {id:D}\nParent: {(parentId is null ? "Initial member" : parentId.Value.ToString())}\nModel: {SorterModel.getId(model):D} · Mutation mod: {mutationMod}";
        NotifyCommands();
        try
        {
            var preview = await Task.Run(() =>
            {
                request.Token.ThrowIfCancellationRequested();
                const int limit = 1024;
                var materialized = SorterModel.makeSorter(model, FSharpOption<int>.Some(limit + 1));
                var ces = materialized.Ces;
                var truncated = ces.Length > limit;
                if (truncated) materialized = sorter.create(materialized.SorterId, materialized.ChannelCount, ces.Take(limit).ToArray());
                var definition = NetworkDefinition.FromSorter(label, materialized, Math.Min(SorterModel.getPrefix(model).Length, materialized.ceLength));
                return (definition, truncated);
            }, request.Token);
            if (request.IsCancellationRequested || disposed) return;
            Network = preview.definition;
            PreviewStatus = $"{Network.Width} channels · {Network.ComparatorCount:N0} comparators"
                + (preview.truncated ? " · Preview limited to the first 1,024 comparators." : " · Complete model network.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) PreviewStatus = $"Cannot draw this model: {e.GetBaseException().Message}"; }
        finally { if (ReferenceEquals(previewRequest, request)) { previewRequest = null; NotifyCommands(); } }
    }

    private void ClearPreview() { Network = null; PreviewTitle = ""; PreviewDetails = ""; PreviewStatus = ""; }
    private void ClearLineage()
    {
        lineageRequest?.Cancel(); lineageRequest = null;
        selectedAncestor = null; OnPropertyChanged(nameof(SelectedAncestor)); Lineage = [];
    }
    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanViewAncestors));
        loadCommand?.RaiseCanExecuteChanged(); ancestorsCommand?.RaiseCanExecuteChanged(); cancelCommand?.RaiseCanExecuteChanged();
    }
    public void Cancel()
    {
        if (!disposed)
        {
            if (loadRequest is not null) Status = "Snapshot loading stopped. Choose Load snapshot members to retry.";
            if (lineageRequest is not null) AncestryStatus = "Ancestor reconstruction stopped. Choose View ancestors to retry.";
            if (previewRequest is not null) PreviewStatus = "Network drawing stopped. Select another row or reload the snapshot to retry.";
        }
        loadRequest?.Cancel(); loadRequest = null;
        lineageRequest?.Cancel(); lineageRequest = null;
        previewRequest?.Cancel(); previewRequest = null;
        if (!disposed) NotifyCommands();
    }
    public void Dispose()
    {
        disposed = true; Cancel(); snapshot = null; selectedPool = null; selectedMember = null;
        selectedAncestor = null; pools = []; members = []; lineage = []; network = null;
        VisibleMembers = []; memberPositionFilter = null; showAllMembersCommand?.RaiseCanExecuteChanged();
        MemberPlot = EvolutionVisits.Empty; selectMemberPointCommand?.RaiseCanExecuteChanged();
    }
}
