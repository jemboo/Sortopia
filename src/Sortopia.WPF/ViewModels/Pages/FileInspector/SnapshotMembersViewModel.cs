using Microsoft.FSharp.Core;
using System.Windows;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Models.Sorting;
using Sortopia.Sorting.Inputs;
using Sortopia.Sorting.Networks;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

// WPF uses item equality, hashing and ToString during selection and automation.
// Keep these wrappers lightweight: structural records would traverse whole models/pools.
public sealed class SnapshotPoolChoice(int index, sorterPool? pool, int totalMemberCount = 0)
{
    public int Index { get; } = index;
    public sorterPool? Pool { get; } = pool;
    public string Label => Pool is null ? $"All pools · {totalMemberCount:N0} members" : $"Pool {Index + 1} · {Pool.Members.Length:N0} members";
    public override string ToString() => Label;
}

public sealed class SnapshotMemberRow(int number, sorterPoolMember member, sorterEval evaluation, int poolIndex = 0)
{
    public int Number { get; } = number;
    public sorterPoolMember Member { get; } = member;
    public sorterEval Evaluation { get; } = evaluation;
    public int PoolIndex { get; } = poolIndex;
    public int PoolNumber => PoolIndex + 1;
    public Guid Id => Member.Id;
    public string ShortId => Id.ToString()[..8];
    public int Born => Member.ParentId is null ? 0 : Member.Birthday + 1;
    public string Lifespan => Member.Lifespan == 0 ? "Unlimited" : Member.Lifespan.ToString();
    public int MutationIndex => Member.MutationIndex;
    public int CeCount => SorterEval.getCeLength(Evaluation);
    public int StageCount => SorterEval.getStageLength(Evaluation);
    public int UnsortedCount => SorterEval.getUnsortedCount(Evaluation);
    public override string ToString() => $"Pool {PoolNumber} · member {ShortId}";
}

public sealed class SnapshotAncestorRow(int number, sorterPoolAncestor ancestor, string role, int? birthMutationIndex, sorterEval evaluation)
{
    public int Number { get; } = number;
    public sorterPoolAncestor Ancestor { get; } = ancestor;
    public string Role { get; } = role;
    public int? BirthMutationIndex { get; } = birthMutationIndex;
    public sorterEval Evaluation { get; } = evaluation;
    public Guid Id => Ancestor.Id;
    public string ShortId => Id.ToString()[..8];
    public int Born => Ancestor.ParentId is null ? 0 : Ancestor.Birthday + 1;
    public int CeCount => SorterEval.getCeLength(Evaluation);
    public int StageCount => SorterEval.getStageLength(Evaluation);
    public int UnsortedCount => SorterEval.getUnsortedCount(Evaluation);
    public override string ToString() => $"{Role} · member {ShortId}";
}

/// <summary>Loads one population and one selected lineage on demand. No reads or writes occur during folder listing.</summary>
public sealed class SnapshotMembersViewModel(string root, string path) : ViewModelBase, IDisposable
{
    private sorterPoolSet? snapshot;
    private sortableTests? evaluationTests;
    private SnapshotMemberRow[][] poolMembers = [];
    private SnapshotMemberRow[] allMembers = [];
    private SnapshotPoolChoice? selectedPool;
    private SnapshotMemberRow? selectedMember;
    private SnapshotAncestorRow? selectedAncestor;
    private CancellationTokenSource? loadRequest, lineageRequest, previewRequest;
    private bool disposed;
    private IReadOnlyList<SnapshotPoolChoice> pools = [];
    private IReadOnlyList<SnapshotPoolChoice> poolChoices = [];
    private IReadOnlyList<SnapshotMemberRow> members = [];
    private Point? memberPositionFilter;
    private bool refreshingVisibleMembers;
    private IReadOnlyList<SnapshotAncestorRow> lineage = [];
    private Point? ancestorPositionFilter;
    private bool refreshingVisibleAncestors;
    private string title = "Snapshot members", status = "Load this snapshot to select a pool member and inspect its ancestry.", error = "";
    private string ancestryStatus = "Select a member, then choose View ancestors.", previewTitle = "", previewDetails = "", previewStatus = "";
    private string previewSummary = "";
    private NetworkDefinition? network;
    private NetworkCheckResult? usage;
    private int selectedTab;
    private int displayMode;
    private int preferredPoolIndex, preferredTab;
    private Guid? preferredMemberId, preferredAncestorId;
    private int? preferredMemberPoolIndex;
    private bool includeEarlierSnapshots;
    internal bool IsRestoringSelection { get; private set; }
    private double zoom = 0.75;
    private RelayCommand? loadCommand, ancestorsCommand, allAncestorsCommand, cancelCommand, selectMemberPointCommand, selectPlotPointCommand, showAllMembersCommand, showAllAncestorsCommand;
    public RelayCommand LoadCommand => loadCommand ??= new(async () => await LoadAsync(), () => !disposed && !HasSnapshot && loadRequest is null);
    public RelayCommand AncestorsCommand => ancestorsCommand ??= new(async () => await LoadAncestorsAsync(), () => CanViewAncestors);
    public RelayCommand AllAncestorsCommand => allAncestorsCommand ??= new(() => PendingAncestors = LoadAllAncestorsAsync(), () => CanViewAncestors);
    public RelayCommand CancelCommand => cancelCommand ??= new(Cancel, () => IsBusy);
    public RelayCommand SelectMemberPointCommand => selectMemberPointCommand ??= new(value =>
    {
        if (value is not Point point || !MemberPlot.Counts.ContainsKey(point)) return;
        SelectedTab = 0;
        FilterMembers(point);
    }, () => !disposed && Members.Count > 0);
    public RelayCommand ShowAllMembersCommand => showAllMembersCommand ??= new(() => FilterMembers(null), () => !disposed && HasMemberFilter);
    public RelayCommand ShowAllAncestorsCommand => showAllAncestorsCommand ??= new(() => FilterAncestors(null), () => !disposed && HasAncestorFilter);
    public RelayCommand SelectPlotPointCommand => selectPlotPointCommand ??= new(value =>
    {
        if (SelectedTab == 0) SelectMemberPointCommand.Execute(value);
        else if (value is Point point && AncestorPlot.Counts.ContainsKey(point))
            FilterAncestors(point);
    }, () => !disposed && Plot.Counts.Count > 0);

    public string Title { get => title; private set => SetProperty(ref title, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Error { get => error; private set => SetProperty(ref error, value); }
    public string AncestryStatus { get => ancestryStatus; private set => SetProperty(ref ancestryStatus, value); }
    public string PreviewTitle { get => previewTitle; private set => SetProperty(ref previewTitle, value); }
    public string PreviewDetails { get => previewDetails; private set => SetProperty(ref previewDetails, value); }
    public string PreviewSummary { get => previewSummary; private set => SetProperty(ref previewSummary, value); }
    public string PreviewStatus { get => previewStatus; private set => SetProperty(ref previewStatus, value); }
    public NetworkDefinition? Network
    {
        get => network;
        private set { if (SetProperty(ref network, value)) OnPropertyChanged(nameof(CanChooseTestedLayouts)); }
    }
    public NetworkCheckResult? Usage
    {
        get => usage;
        private set { if (SetProperty(ref usage, value)) OnPropertyChanged(nameof(CanChooseTestedLayouts)); }
    }
    public bool CanChooseTestedLayouts => Network is not null && Usage is not null;
    public int DisplayMode
    {
        get => displayMode;
        set { if (value is >= 0 and <= 3) SetProperty(ref displayMode, value); }
    }
    public IReadOnlyList<Rendering.UsageBand> UsageBands => Rendering.UsagePalette.LegendBands;
    public bool HasSnapshot => snapshot is not null;
    public bool IsBusy => loadRequest is not null || lineageRequest is not null || previewRequest is not null;
    public bool IncludeEarlierSnapshots { get => includeEarlierSnapshots; private set => SetProperty(ref includeEarlierSnapshots, value); }
    private sorterPool? SelectedMemberPool => SelectedMember is { } member && snapshot is { } current
        ? current.Pools[member.PoolIndex] : null;
    public bool HasAncestors => !disposed && SelectedMember?.Member.ParentId is not null
        && SelectedMemberPool?.Genealogy is { } genealogy && genealogy.Value.BaseGeneration < snapshot!.Generation;
    public bool CanViewAncestors => HasAncestors && loadRequest is null && lineageRequest is null;
    public int SelectedTab
    {
        get => selectedTab;
        set
        {
            if (value is not (0 or 1)) return;
            if (value == 1 && !HasAncestors) value = 0;
            if (!SetProperty(ref selectedTab, value)) return;
            if (!IsRestoringSelection) preferredTab = value;
            NotifyPlot();
            if (value == 1 && !IsRestoringSelection && lineageRequest is null && Lineage.Count == 0 && CanViewAncestors)
                PendingAncestors = LoadAncestorsAsync(IncludeEarlierSnapshots);
            else PendingPreview = ShowSelectedModelAsync();
        }
    }
    public double Zoom { get => zoom; set => SetProperty(ref zoom, Math.Clamp(value, 0.25, 1.5)); }
    public IReadOnlyList<SnapshotPoolChoice> Pools { get => pools; private set => SetProperty(ref pools, value); }
    public IReadOnlyList<SnapshotPoolChoice> PoolChoices { get => poolChoices; private set => SetProperty(ref poolChoices, value); }
    public IReadOnlyList<SnapshotMemberRow> Members
    {
        get => members;
        private set
        {
            if (!SetProperty(ref members, value)) return;
            MemberPlot = EvolutionVisits.FromCounts(value.Select(row => new KeyValuePair<Point, long>(MemberPosition(row), 1)));
            OnPropertyChanged(nameof(MemberPlot)); OnPropertyChanged(nameof(MemberPlotSelection));
            NotifyPlot();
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
        SelectedMember = selection is not null && VisibleMembers.Contains(selection) ? selection
            : (IsRestoringSelection ? PreferredMember(VisibleMembers) : null) ?? VisibleMembers.FirstOrDefault();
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
    public IReadOnlyList<SnapshotAncestorRow> Lineage
    {
        get => lineage;
        private set
        {
            if (!SetProperty(ref lineage, value)) return;
            AncestorPlot = EvolutionVisits.FromCounts(value.Select(row => new KeyValuePair<Point, long>(AncestorPosition(row), 1)));
            OnPropertyChanged(nameof(AncestorPlot)); NotifyPlot();
            FilterAncestors(null);
        }
    }
    public IReadOnlyList<SnapshotAncestorRow> VisibleAncestors { get; private set; } = [];
    public bool HasAncestorFilter => ancestorPositionFilter is not null;
    public string AncestorFilterSummary => ancestorPositionFilter is { } point
        ? $"{VisibleAncestors.Count:N0} of {Lineage.Count:N0} ancestors · {point.X:N0} CEs, {point.Y:N0} stages" : "";
    private void FilterAncestors(Point? position)
    {
        ancestorPositionFilter = position;
        var selection = SelectedAncestor;
        var visible = position is { } point ? Lineage.Where(row => AncestorPosition(row) == point).ToArray() : Lineage;
        if (!VisibleAncestors.SequenceEqual(visible))
        {
            // Keep selection and its evaluated preview through WPF's ItemsSource reset.
            refreshingVisibleAncestors = true;
            try { VisibleAncestors = visible; OnPropertyChanged(nameof(VisibleAncestors)); }
            finally { refreshingVisibleAncestors = false; }
        }
        SelectedAncestor = selection is not null && VisibleAncestors.Contains(selection) ? selection
            : (IsRestoringSelection ? VisibleAncestors.FirstOrDefault(row => row.Id == preferredAncestorId) : null) ?? VisibleAncestors.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedAncestor));
        OnPropertyChanged(nameof(HasAncestorFilter)); OnPropertyChanged(nameof(AncestorFilterSummary));
        showAllAncestorsCommand?.RaiseCanExecuteChanged();
    }
    public EvolutionVisits AncestorPlot { get; private set; } = EvolutionVisits.Empty;
    private static Point AncestorPosition(SnapshotAncestorRow row) => new(row.CeCount, row.StageCount);
    public EvolutionVisits Plot => SelectedTab == 1 ? AncestorPlot : MemberPlot;
    public Rect PlotBounds => Rect.Union(MemberPlot.Bounds, AncestorPlot.Bounds);
    public Point? SelectedPlotPosition => SelectedTab == 1
        ? SelectedAncestor is { } row ? AncestorPosition(row) : null : SelectedMemberPosition;
    public string PlotTitle => SelectedTab == 1 ? "Selected member’s ancestry" : SelectedPool?.Index == -1 ? "All pool members" : "Pool members";
    public string PlotEmptyMessage => SelectedTab == 1 ? "No ancestors loaded." : "No members in this selection.";
    public string PlotSelection => SelectedTab == 0 ? MemberPlotSelection
        : SelectedAncestor is { } row
            ? $"#{row.Number} · {row.ShortId} · {row.CeCount:N0} CEs · {row.StageCount:N0} stages · {AncestorPlot.Counts.GetValueOrDefault(AncestorPosition(row)):N0} lineage member(s) at this position"
            : "Select a plotted position to filter ancestors, or an ancestor to view its network.";
    private void NotifyPlot()
    {
        OnPropertyChanged(nameof(Plot)); OnPropertyChanged(nameof(PlotBounds)); OnPropertyChanged(nameof(SelectedPlotPosition));
        OnPropertyChanged(nameof(PlotTitle)); OnPropertyChanged(nameof(PlotEmptyMessage)); OnPropertyChanged(nameof(PlotSelection));
        selectPlotPointCommand?.RaiseCanExecuteChanged();
    }
    internal Task PendingPreview { get; private set; } = Task.CompletedTask;
    internal Task PendingAncestors { get; private set; } = Task.CompletedTask;

    private SnapshotMemberRow? PreferredMember(IReadOnlyList<SnapshotMemberRow> rows) => rows.FirstOrDefault(row =>
        row.Id == preferredMemberId && (preferredMemberPoolIndex is null || row.PoolIndex == preferredMemberPoolIndex));

    internal void RestoreViewerSelection(int poolIndex, int tab, Guid? memberId = null, Guid? ancestorId = null, bool includeEarlier = false,
        int? memberPoolIndex = null)
    {
        preferredPoolIndex = poolIndex;
        preferredTab = tab;
        preferredMemberId = memberId;
        preferredMemberPoolIndex = memberPoolIndex;
        preferredAncestorId = ancestorId;
        var ancestryModeChanged = IncludeEarlierSnapshots != includeEarlier;
        IncludeEarlierSnapshots = includeEarlier;
        // Binding may attach while the snapshot is still being read. Apply these choices
        // once its pools and evaluated members are available.
        if (loadRequest is not null) return;
        IsRestoringSelection = true;
        try
        {
            if (ancestryModeChanged) ClearLineage();
            SelectedPool = PoolChoices.FirstOrDefault(pool => pool.Index == preferredPoolIndex) ?? Pools.FirstOrDefault();
            var member = preferredMemberId is not null ? PreferredMember(Members) ?? Members.FirstOrDefault()
                : SelectedMember ?? Members.FirstOrDefault();
            if (member is not null && !VisibleMembers.Contains(member)) FilterMembers(null);
            SelectedMember = member;
            var ancestor = preferredAncestorId is not null ? Lineage.FirstOrDefault(row => row.Id == preferredAncestorId) ?? Lineage.FirstOrDefault()
                : SelectedAncestor ?? Lineage.FirstOrDefault();
            if (ancestor is not null && !VisibleAncestors.Contains(ancestor)) FilterAncestors(null);
            SelectedAncestor = ancestor;
            SelectedTab = preferredTab;
        }
        finally { IsRestoringSelection = false; }
        RestoreAncestorsIfNeeded();
    }

    private void RestoreAncestorsIfNeeded()
    {
        if (SelectedTab == 1 && lineageRequest is null && Lineage.Count == 0 && CanViewAncestors)
            PendingAncestors = LoadAncestorsAsync(IncludeEarlierSnapshots);
    }

    public SnapshotPoolChoice? SelectedPool
    {
        get => selectedPool;
        set
        {
            if (value is not null && !PoolChoices.Contains(value)) return;
            if (!SetProperty(ref selectedPool, value)) return;
            if (!IsRestoringSelection && value is not null) preferredPoolIndex = value.Index;
            SelectedTab = 0;
            SelectedMember = null;
            Members = value is null ? [] : value.Index == -1 ? allMembers : poolMembers[value.Index];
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
            if (!IsRestoringSelection && value is not null) { preferredMemberId = value.Id; preferredMemberPoolIndex = value.PoolIndex; }
            OnPropertyChanged(nameof(SelectedMemberPosition)); OnPropertyChanged(nameof(MemberPlotSelection));
            ClearLineage();
            SelectedTab = 0; NotifyPlot();
            Error = "";
            AncestryStatus = SelectedMemberPool?.Genealogy is not { } g ? "This snapshot has no recorded genealogy. Tracking was disabled or the snapshot predates tracking. Its members can still be viewed."
                : g.Value.BaseGeneration == snapshot?.Generation ? "Initial snapshot: there are no earlier ancestors to reconstruct."
                : value?.Member.ParentId is null ? "This is an initial member with no ancestors."
                : $"View this member’s ancestors back to generation {g.Value.BaseGeneration:N0}.";
            PendingPreview = ShowSelectedModelAsync();
            NotifyCommands();
        }
    }
    public SnapshotAncestorRow? SelectedAncestor
    {
        get => selectedAncestor;
        set
        {
            if (refreshingVisibleAncestors || value is not null && !VisibleAncestors.Contains(value)) return;
            if (!SetProperty(ref selectedAncestor, value)) return;
            if (!IsRestoringSelection && value is not null) preferredAncestorId = value.Id;
            NotifyPlot();
            if (SelectedTab == 1) PendingPreview = ShowSelectedModelAsync();
        }
    }

    public async Task LoadAsync()
    {
        if (disposed) return;
        Cancel();
        using var request = new CancellationTokenSource();
        loadRequest = request;
        IsRestoringSelection = true;
        snapshot = null; evaluationTests = null; poolMembers = []; allMembers = [];

        SelectedPool = null; Members = []; Pools = []; PoolChoices = []; ClearLineage(); ClearPreview();
        Error = ""; Status = "Loading snapshot and recomputing member evaluations…"; OnPropertyChanged(nameof(HasSnapshot)); NotifyCommands();
        try
        {
            var loaded = await Task.Run(() =>
            {
                var checkedPath = WorkspaceFileInspection.checkedPath(root, path);
                var population = FileInspection.loadPoolSnapshot(checkedPath, request.Token);
                var tests = FileInspection.loadPoolTests(checkedPath, population, request.Token);
                var models = population.Pools.SelectMany(pool => pool.Members).Select(member => member.Model).DistinctBy(SorterModel.getId).ToArray();
                var evaluations = EvaluateModels(models, tests, request.Token);
                var byModel = models.Select((model, i) => (SorterModel.getId(model), evaluations[i])).ToDictionary(pair => pair.Item1, pair => pair.Item2);
                var rows = population.Pools.Select((pool, poolIndex) => pool.Members.Select((member, index) =>
                    new SnapshotMemberRow(index + 1, member, byModel[SorterModel.getId(member.Model)], poolIndex)).ToArray()).ToArray();
                return (population, tests, rows, allRows: rows.SelectMany(pool => pool).ToArray());
            }, request.Token);
            if (request.IsCancellationRequested || disposed) return;
            snapshot = loaded.population; evaluationTests = loaded.tests; poolMembers = loaded.rows; allMembers = loaded.allRows;
            Title = $"Snapshot · generation {snapshot.Generation:N0}";
            Pools = snapshot.Pools.Select((pool, index) => new SnapshotPoolChoice(index, pool)).ToArray();
            PoolChoices = [new SnapshotPoolChoice(-1, null, allMembers.Length), .. Pools];
            SelectedPool = PoolChoices.FirstOrDefault(pool => pool.Index == preferredPoolIndex) ?? Pools.FirstOrDefault();
            SelectedTab = preferredTab;
            Status = $"{snapshot.Pools.Sum(p => p.Members.Length):N0} members · {Pools.Count:N0} pools · Recomputed on {SortableTests.getSortableCount(evaluationTests):N0} saved inputs";
            OnPropertyChanged(nameof(HasSnapshot));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) { Error = e.GetBaseException().Message; Status = "Snapshot could not be loaded."; } }
        finally
        {
            if (ReferenceEquals(loadRequest, request))
            {
                loadRequest = null;
                IsRestoringSelection = false;
                NotifyCommands();
                if (!request.IsCancellationRequested) RestoreAncestorsIfNeeded();
            }
        }
    }

    public Task LoadAncestorsAsync() => LoadAncestorsAsync(false);
    public Task LoadAllAncestorsAsync() => LoadAncestorsAsync(true);

    private async Task LoadAncestorsAsync(bool allSnapshots)
    {
        if (!CanViewAncestors || snapshot is not { } current || evaluationTests is not { } tests || SelectedMemberPool is not { } pool || SelectedMember is not { } member) return;
        IncludeEarlierSnapshots = allSnapshots;
        ClearLineage();
        using var request = new CancellationTokenSource();
        lineageRequest = request;
        SelectedTab = 1; PendingPreview = ShowSelectedModelAsync();
        Error = ""; AncestryStatus = allSnapshots ? "Reconstructing and evaluating ancestors across all earlier snapshots…"
            : "Reconstructing and evaluating ancestors from the previous snapshot…"; NotifyCommands();
        try
        {
            var loaded = await Task.Run(() =>
            {
                var ancestors = allSnapshots ? FileInspection.loadAllPoolLineage(path, current, member.PoolIndex, member.Id, request.Token)
                    : FileInspection.loadPoolLineage(path, current, member.PoolIndex, member.Id, request.Token);
                return (ancestors, evaluations: EvaluateModels(ancestors.Select(row => row.Model).ToArray(), tests, request.Token));
            }, request.Token);
            if (request.IsCancellationRequested || disposed || !ReferenceEquals(SelectedMember, member)) return;
            var ancestors = loaded.ancestors;
            string Role(int index)
            {
                if (ancestors.Length == 1) return allSnapshots ? "Selected survivor" : "Present in both snapshots";
                if (index == 0) return allSnapshots ? "Initial ancestor" : "Previous snapshot";
                return index == ancestors.Length - 1 ? "Selected survivor" : "Ancestor";
            }
            var wasRestoring = IsRestoringSelection;
            IsRestoringSelection = true;
            try
            {
                // Auto-selection during reconstruction must not replace a saved ancestor
                // that is absent from this snapshot's lineage.
                Lineage = ancestors.Select((ancestor, i) => new SnapshotAncestorRow(i + 1, ancestor, Role(i),
                    ancestor.BirthMutationIndex?.Value, loaded.evaluations[i])).ToArray();
            }
            finally { IsRestoringSelection = wasRestoring; }
            AncestryStatus = allSnapshots
                ? $"{ancestors.Length - 1:N0} ancestors · all earlier snapshots. Oldest first; select a row to view its model."
                : ancestors.Length == 1
                ? $"This member was already present in generation {pool.Genealogy.Value.BaseGeneration:N0}; there are no new ancestors in this interval."
                : $"{ancestors.Length - 1:N0} ancestors · generation {pool.Genealogy.Value.BaseGeneration:N0} → {current.Generation:N0}. Oldest first; select a row to view its model.";
            await PendingPreview;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) { Error = $"Cannot reconstruct ancestors: {e.GetBaseException().Message}"; AncestryStatus = "Ancestry is unavailable for this selection."; } }
        finally { if (ReferenceEquals(lineageRequest, request)) { lineageRequest = null; NotifyCommands(); } }
    }

    // Keep only summaries for the population. Detailed usage is evaluated on demand
    // for one network, and batching bounds transient materialized-sorter memory.
    private static sorterEval[] EvaluateModels(sorterModel[] models, sortableTests tests, CancellationToken token)
    {
        var result = new List<sorterEval>(models.Length);
        foreach (var batch in models.Chunk(32))
        {
            token.ThrowIfCancellationRequested();
            result.AddRange(SorterSetEval.makeSorterModelEvalsWithOptions(EvaluationOptions(token), batch, null, tests, sorterEvalType.V1, false));
        }
        return result.ToArray();
    }
    private static ParallelOptions EvaluationOptions(CancellationToken token) => new()
    {
        CancellationToken = token, MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4)
    };
    private Task ShowSelectedModelAsync() => SelectedTab == 1
        ? ShowModelAsync(SelectedAncestor?.Ancestor.Model, SelectedAncestor?.Role ?? "", SelectedAncestor?.Id, SelectedAncestor?.Ancestor.ParentId?.Value, SelectedAncestor?.Ancestor.MutationMod)
        : ShowModelAsync(SelectedMember?.Member.Model, "Selected member", SelectedMember?.Id, SelectedMember?.Member.ParentId?.Value, SelectedMember?.Member.MutationMod);

    private async Task ShowModelAsync(sorterModel? model, string label, Guid? id, Guid? parentId, int? mutationMod)
    {
        previewRequest?.Cancel(); previewRequest = null; ClearPreview();
        if (model is null || disposed || evaluationTests is not { } tests)
        {
            NotifyCommands();
            return;
        }
        using var request = new CancellationTokenSource();
        previewRequest = request;
        PreviewTitle = label; PreviewStatus = "Evaluating comparator usage and drawing model network…";
        PreviewDetails = $"Member: {id:D}\nParent: {(parentId is null ? "Initial member" : parentId.Value.ToString())}\nModel: {SorterModel.getId(model):D} · Mutation mod: {mutationMod}";
        PreviewSummary = $"Member: {id?.ToString()[..8]} · Parent: {(parentId is null ? "Initial" : parentId.Value.ToString()[..8])} · Model: {SorterModel.getId(model).ToString()[..8]} · Mutation mod: {mutationMod}";
        NotifyCommands();
        try
        {
            var preview = await Task.Run(() =>
            {
                request.Token.ThrowIfCancellationRequested();
                var evaluation = SorterSetEval.makeSorterModelEvalsWithOptions(EvaluationOptions(request.Token), [model], null, tests, sorterEvalType.V2, false)[0];
                const int limit = 1024;
                var materialized = SorterModel.makeSorter(model, FSharpOption<int>.Some(limit + 1));
                var ces = materialized.Ces;
                var truncated = ces.Length > limit;
                if (truncated) materialized = sorter.create(materialized.SorterId, materialized.ChannelCount, ces.Take(limit).ToArray());
                var definition = NetworkDefinition.FromSorter(label, materialized, Math.Min(SorterModel.getPrefix(model).Length, materialized.ceLength));
                // Evaluations retain used CEs at their original indices, omitting zero-use
                // CEs. Expand to the displayed model, preserving -1 fixed-prefix markers.
                var uses = new int[definition.ComparatorCount];
                foreach (var ce in SorterEval.getCeUseArray(evaluation))
                    if (ce.CeIndex < uses.Length) uses[ce.CeIndex] = ce.UseCount;
                var usage = new NetworkCheckResult(SortableTests.getSortableCount(tests), false, null,
                    SorterEval.getUnsortedCount(evaluation), Array.AsReadOnly(uses));
                request.Token.ThrowIfCancellationRequested();
                return (definition, truncated, usage);
            }, request.Token);
            if (request.IsCancellationRequested || disposed) return;
            Network = preview.definition;
            Usage = preview.usage;
            PreviewStatus = preview.truncated ? "Preview limited to the first 1,024 comparators." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) PreviewStatus = $"Cannot draw this model: {e.GetBaseException().Message}"; }
        finally { if (ReferenceEquals(previewRequest, request)) { previewRequest = null; NotifyCommands(); } }
    }

    private void ClearPreview() { Network = null; Usage = null; PreviewTitle = ""; PreviewDetails = ""; PreviewSummary = ""; PreviewStatus = ""; }
    private void ClearLineage()
    {
        lineageRequest?.Cancel(); lineageRequest = null;
        selectedAncestor = null; OnPropertyChanged(nameof(SelectedAncestor)); Lineage = [];
        NotifyPlot();
    }
    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(HasAncestors)); OnPropertyChanged(nameof(CanViewAncestors));
        loadCommand?.RaiseCanExecuteChanged(); ancestorsCommand?.RaiseCanExecuteChanged(); allAncestorsCommand?.RaiseCanExecuteChanged(); cancelCommand?.RaiseCanExecuteChanged();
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
        IsRestoringSelection = false;
        lineageRequest?.Cancel(); lineageRequest = null;
        previewRequest?.Cancel(); previewRequest = null;
        if (!disposed) NotifyCommands();
    }
    public void Dispose()
    {
        disposed = true; Cancel(); snapshot = null; selectedPool = null; selectedMember = null;
        selectedAncestor = null; pools = []; poolChoices = []; members = []; lineage = []; network = null; usage = null;
        evaluationTests = null; poolMembers = []; allMembers = [];
        VisibleMembers = []; memberPositionFilter = null; showAllMembersCommand?.RaiseCanExecuteChanged();
        VisibleAncestors = []; ancestorPositionFilter = null; showAllAncestorsCommand?.RaiseCanExecuteChanged();
        MemberPlot = EvolutionVisits.Empty; selectMemberPointCommand?.RaiseCanExecuteChanged();
        AncestorPlot = EvolutionVisits.Empty; selectPlotPointCommand?.RaiseCanExecuteChanged();
    }
}
