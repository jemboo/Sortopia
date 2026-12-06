using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Models.Sorting;
using Sortopia.Sorting.Inputs;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.Commands;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed class GridNetworkPaneViewModel(string title) : ViewModelBase, IDisposable
{
    private GridSnapshotData? source;
    private IReadOnlyList<GridNetworkMember> members = [];
    private GridNetworkMember? selectedMember;
    private CancellationTokenSource? previewRequest;
    private NetworkDefinition? network;
    private NetworkCheckResult? usage;
    private string status = "Select a red generation to inspect saved models.", previewStatus = "";
    private bool changingMembers, disposed;
    private int displayMode;
    private double zoom = .75;
    private RelayCommand? previousCommand, nextCommand;

    public string Title { get; } = title;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string PreviewStatus { get => previewStatus; private set => SetProperty(ref previewStatus, value); }
    public IReadOnlyList<GridNetworkMember> Members => members;
    public bool HasMembers => Members.Count > 0;
    public NetworkDefinition? Network { get => network; private set => SetProperty(ref network, value); }
    public NetworkCheckResult? Usage
    {
        get => usage;
        private set { if (SetProperty(ref usage, value)) OnPropertyChanged(nameof(HasTestResults)); }
    }
    public bool HasTestResults => Usage is not null;
    public int DisplayMode { get => displayMode; set { if (value is >= 0 and <= 3) SetProperty(ref displayMode, value); } }
    public IReadOnlyList<double> ZoomLevels { get; } = [.25, .5, .75, 1, 1.25, 1.5];
    public double Zoom { get => zoom; set => SetProperty(ref zoom, Math.Clamp(value, .25, 1.5)); }
    public GridNetworkMember? SelectedMember
    {
        get => selectedMember;
        set
        {
            if (changingMembers || disposed || value is not null && !Members.Contains(value)) return;
            if (SetProperty(ref selectedMember, value)) PendingPreview = LoadPreviewAsync();
            NotifyNavigation();
        }
    }
    public RelayCommand PreviousCommand => previousCommand ??= new(() => Step(-1), () => !disposed && SelectedIndex > 0);
    public RelayCommand NextCommand => nextCommand ??= new(() => Step(1), () => !disposed && SelectedIndex >= 0 && SelectedIndex + 1 < Members.Count);
    private int SelectedIndex
    {
        get { for (var index = 0; index < Members.Count; index++) if (ReferenceEquals(Members[index], selectedMember)) return index; return -1; }
    }
    private void Step(int offset) => SelectedMember = Members[SelectedIndex + offset];
    private void NotifyNavigation() { previousCommand?.RaiseCanExecuteChanged(); nextCommand?.RaiseCanExecuteChanged(); }
    internal Task PendingPreview { get; private set; } = Task.CompletedTask;

    internal void Show(GridSnapshotData? data, IReadOnlyList<GridNetworkMember> rows, string message)
    {
        if (disposed) return;
        var previous = selectedMember;
        var sameSource = ReferenceEquals(source, data);
        source = data;
        Status = message;
        changingMembers = true;
        try
        {
            if (!members.SequenceEqual(rows)) { members = rows; OnPropertyChanged(nameof(Members)); OnPropertyChanged(nameof(HasMembers)); }
        }
        finally { changingMembers = false; }
        SelectedMember = previous is null ? rows.FirstOrDefault()
            : rows.FirstOrDefault(row => row.PoolId == previous.PoolId && row.Member.Id == previous.Member.Id) ?? rows.FirstOrDefault();
        if (ReferenceEquals(previous, selectedMember) && (!sameSource || network is null && previewRequest is null))
            PendingPreview = LoadPreviewAsync();
    }

    private async Task LoadPreviewAsync()
    {
        Cancel(); Network = null; Usage = null; PreviewStatus = "";
        if (SelectedMember is not { } row || source is not { } data || disposed) return;
        using var request = new CancellationTokenSource();
        previewRequest = request;
        PreviewStatus = "Loading network…";
        try
        {
            var preview = await Task.Run(() =>
            {
                var token = request.Token;
                token.ThrowIfCancellationRequested();
                const int limit = 1024;
                var materialized = SorterModel.makeSorter(row.Member.Model, FSharpOption<int>.Some(limit + 1));
                var truncated = materialized.Ces.Length > limit;
                if (truncated) materialized = sorter.create(materialized.SorterId, materialized.ChannelCount, materialized.Ces.Take(limit).ToArray());
                var definition = NetworkDefinition.FromSorter(row.Label, materialized, Math.Min(SorterModel.getPrefix(row.Member.Model).Length, materialized.ceLength));
                NetworkCheckResult? result = null;
                if (data.Tests is { } tests)
                {
                    // The pool cutoff can change after this member was evaluated. Replay only
                    // through its saved last used CE, including the fixed prefix's offset.
                    var suffixLength = (int)Math.Max(0L, (long)SorterEval.getLastCeIndex(row.Member.Evaluation) + 1 - SorterModel.getPrefix(row.Member.Model).Length);
                    var evaluation = SorterSetEval.makeSorterModelEvalsWithOptions(new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 1 },
                        [row.Member.Model], FSharpOption<int>.Some(suffixLength), tests, sorterEvalType.V2, false)[0];
                    if (SorterEval.getCeLength(evaluation) != row.CeLength || SorterEval.getStageLength(evaluation) != row.StageLength
                        || SorterEval.getUnsortedCount(evaluation) != SorterEval.getUnsortedCount(row.Member.Evaluation))
                        throw new InvalidOperationException("Comparator usage does not match this member’s saved evaluation.");
                    var uses = new int[definition.ComparatorCount];
                    foreach (var ce in SorterEval.getCeUseArray(evaluation))
                        if (ce.CeIndex < uses.Length) uses[ce.CeIndex] = ce.UseCount;
                    result = new(SortableTests.getSortableCount(tests), false, null, SorterEval.getUnsortedCount(evaluation), Array.AsReadOnly(uses));
                }
                token.ThrowIfCancellationRequested();
                return (definition, result, truncated);
            }, request.Token);
            if (request.IsCancellationRequested || disposed) return;
            Network = preview.definition; Usage = preview.result;
            if (Usage is null) DisplayMode = 0;
            PreviewStatus = string.Join(" ", new[] { data.TestsError, preview.truncated ? "Preview limited to the first 1,024 comparators." : "" }.Where(text => text.Length > 0));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!request.IsCancellationRequested && !disposed) PreviewStatus = $"Cannot draw this model: {error.GetBaseException().Message}"; }
        finally { if (ReferenceEquals(previewRequest, request)) previewRequest = null; }
    }
    internal void Cancel() { previewRequest?.Cancel(); previewRequest = null; }
    public void Dispose() { disposed = true; Cancel(); source = null; members = []; selectedMember = null; network = null; usage = null; }
}
