using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed record WorkspaceSnapshotRun(Guid Id, string Label, string Parameters, snapshotBranchChoice[] Snapshots);

/// <summary>Reads only headers while browsing; a selection pins the pool and matching tests together.</summary>
public sealed class WorkspacePoolSnapshotSource : ViewModelBase
{
    private readonly Func<IEnumerable<WorkspaceSourceProject>> projects;
    private readonly Func<setupDataTypeConfigDto?> current;
    private readonly Func<bool> editable;
    private readonly Action<snapshotBranchSource, bool> apply;
    private readonly Func<string?> generationSelection;
    private CancellationTokenSource? cancellation;
    private bool loaded, busy;
    private bool copyEvolutionParameters;
    private string context = "";
    private Task loading = Task.CompletedTask;
    private Guid selectedProjectId;
    private WorkspaceSnapshotRun? selectedRun;
    private snapshotBranchChoice? selectedSnapshot;
    private string generationText = "Source generation: not selected";
    private string error = "";
    private WorkspaceSnapshotRun[] runs = [];

    internal WorkspacePoolSnapshotSource(Func<IEnumerable<WorkspaceSourceProject>> projects, Func<setupDataTypeConfigDto?> current,
        Func<bool> editable, Action<snapshotBranchSource, bool> apply, Func<string?>? generationSelection = null)
    {
        this.projects = projects; this.current = current; this.editable = editable; this.apply = apply;
        this.generationSelection = generationSelection ?? (() => null);
        ReloadCommand = new RelayCommand(async () => await LoadAsync(true), () => !IsBusy);
        ApplyCommand = new RelayCommand(async () => await ApplyAsync(), () => CanApply);
    }
    public IEnumerable<WorkspaceSourceProject> Projects => projects().Where(project => WorkspaceSourceContracts.HasOutput(project, "SorterPoolSet", ""));
    public bool CanEdit => editable();
    public bool IsBusy => busy;
    public bool CanSelect => CanEdit && !IsBusy;
    public string GenerationText => generationSelection() ?? generationText;
    public string Error => error;
    public string Hint => generationSelection() is not null
        ? "SourceGeneration is a setup parameter: edit its default or use a run span. The selected snapshot fixes the source run and matching tests; new evolution starts at generation 0."
        : current()?.sourceData is not null
        ? "Fixed to this saved snapshot and its matching SortableTests. The new evolution starts at generation 0."
        : "Select a saved source run and generation, then use that snapshot. Only permanent snapshots are listed.";
    public Guid SelectedProjectId
    {
        get => selectedProjectId;
        set { if (CanSelect && SetProperty(ref selectedProjectId, value)) { selectedRun = null; selectedSnapshot = null; _ = LoadAsync(true); } }
    }
    public WorkspaceSnapshotRun[] Runs => runs;
    public WorkspaceSnapshotRun? SelectedRun
    {
        get => selectedRun;
        set
        {
            if (!CanSelect || Equals(selectedRun, value)) return;
            selectedRun = value;
            selectedSnapshot = value?.Snapshots.Length == 1 ? value.Snapshots[0] : null;
            Refresh();
        }
    }
    public snapshotBranchChoice[] Generations => selectedRun?.Snapshots ?? [];
    public snapshotBranchChoice? SelectedSnapshot
    {
        get => selectedSnapshot;
        set { if (CanSelect && SetProperty(ref selectedSnapshot, value)) Refresh(); }
    }
    public string ParameterSummary => selectedRun?.Parameters ?? "";
    public bool CopyEvolutionParameters
    {
        get => copyEvolutionParameters;
        set { if (CanSelect) SetProperty(ref copyEvolutionParameters, value); }
    }
    public bool CanApply => CanSelect && selectedSnapshot is not null && selectedRun?.Snapshots.Contains(selectedSnapshot) == true;
    public RelayCommand ReloadCommand { get; }
    public RelayCommand ApplyCommand { get; }
    internal void RefreshContext() { if (loaded) _ = LoadAsync(); }
    private void Refresh()
    {
        OnPropertyChanged("");
        ReloadCommand.RaiseCanExecuteChanged(); ApplyCommand.RaiseCanExecuteChanged();
    }

    public Task LoadAsync(bool force = false)
    {
        var input = current();
        var producer = Projects.FirstOrDefault(project => project.Id == input?.sourceProjectId);
        var key = $"{producer?.Folder}|{input?.sourceProjectId}|{input?.sourceData?.DataId}|{input?.sourceData?.QueryId}|{CanEdit}";
        if (loaded && context == key && !force) { Refresh(); return loading; }
        if (!loaded) copyEvolutionParameters = input?.sourceData is null;
        if (!loaded || context != key) selectedProjectId = input?.sourceProjectId ?? Guid.Empty;
        loaded = true; context = key;
        cancellation?.Cancel(); cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        loading = ReadAsync(input, producer, Projects.FirstOrDefault(project => project.Id == selectedProjectId), cancellation.Token);
        return loading;
    }

    private async Task ReadAsync(setupDataTypeConfigDto? input, WorkspaceSourceProject? producer, WorkspaceSourceProject? choice, CancellationToken token)
    {
        busy = true; error = ""; generationText = input?.sourceData is null ? "Source generation: not selected" : "Source generation: loading…";
        runs = []; selectedRun = null; selectedSnapshot = null; Refresh();
        try
        {
            if (input?.sourceData is { } pinned)
            {
                try
                {
                    if (string.IsNullOrEmpty(producer?.Folder)) throw new InvalidOperationException("The source project's saved folder is unavailable.");
                    var reference = new storedDataReference(producer.Id, pinned.DataId, pinned.QueryId,
                        RunExecutionPhase.fromIsSetup(pinned.IsSetup), SortopiaDataTypeDto.toDomain(input.dataType));
                    var generation = await Task.Run(() => SnapshotBranch.generation(producer.Folder, reference, token), token);
                    token.ThrowIfCancellationRequested();
                    generationText = $"Source generation: {generation}";
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    generationText = "Source generation: unavailable";
                    error = $"Current source: {exception.GetBaseException().Message}";
                }
            }
            if (CanEdit && choice is not null && choice.Folder.Length > 0)
            {
                var choices = await Task.Run(() => SnapshotBranch.choices(choice.Folder, token), token);
                token.ThrowIfCancellationRequested();
                runs = choices.GroupBy(snapshot => snapshot.Invocation.Id).Select(group =>
                {
                    var item = group.First().Invocation;
                    var name = choice.RunNames.TryGetValue(item.RunId, out var runName) ? runName : $"Run {item.RunId}";
                    var label = $"{name} · parameter set {item.SetNumber}" + (item.SetupSetNumber is { } setup ? $" · setup set {setup.Value}" : "");
                    var parameters = string.Join(", ", item.Parameters.ParamMap.Values.Select(binding => $"{binding.KeyName}={binding.FormattedValue}"));
                    return new WorkspaceSnapshotRun(item.Id, label, parameters, group.OrderBy(snapshot => snapshot.Generation).ToArray());
                }).ToArray();
                selectedRun = runs.FirstOrDefault(run => run.Snapshots.Any(snapshot => snapshot.Snapshot.Id == input?.sourceData?.DataId))
                    ?? (runs.Length == 1 ? runs[0] : null);
                selectedSnapshot = selectedRun?.Snapshots.FirstOrDefault(snapshot => snapshot.Snapshot.Id == input?.sourceData?.DataId)
                    ?? (selectedRun?.Snapshots.Length == 1 ? selectedRun.Snapshots[0] : null);
                if (runs.Length == 0) error = "This project has no saved permanent snapshots with available run parameters.";
            }
            else if (CanEdit && choice is not null) error = "Save and execute the source project before choosing a snapshot.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested) { error = exception.GetBaseException().Message; if (generationText.EndsWith("loading…")) generationText = "Source generation: unavailable"; }
        }
        finally { if (!token.IsCancellationRequested) { busy = false; Refresh(); } }
    }

    public async Task ApplyAsync()
    {
        if (!CanApply) return;
        var selected = selectedSnapshot!;
        var copyParameters = CopyEvolutionParameters;
        var token = cancellation!.Token;
        busy = true; error = ""; Refresh();
        try
        {
            var source = await Task.Run(() => SnapshotBranch.readWorkItem(selected.Path, selected.Invocation.Id, token), token);
            token.ThrowIfCancellationRequested();
            if (!CanEdit) throw new InvalidOperationException("This project's sources are now locked.");
            if (!Equals(source.Snapshot, selected.Snapshot) || source.Generation != selected.Generation)
                throw new InvalidOperationException("The selected source snapshot changed. Refresh the available generations.");
            apply(source, copyParameters);
            copyEvolutionParameters = false;
            await LoadAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { error = exception.GetBaseException().Message; }
        finally { busy = false; Refresh(); }
    }
}

public sealed partial class WorkspaceConfigurationViewModel
{
    private WorkspacePoolSnapshotSource? poolSnapshotSource;
    public bool ShowPoolSnapshotSource => IsBranch && SetupFunctionName == SetupFunctionNames.poolSource;
    public WorkspacePoolSnapshotSource PoolSnapshotSource => poolSnapshotSource ??= new(
        sources, () => EffectiveSetupDataTypes.FirstOrDefault(row => row.dataType.kind == "SorterPoolSet" && row.dataType.value == ""),
        () => CanEditDefaults && ShowPoolSnapshotSource, ApplyPoolSnapshot, SourceGenerationSelection);

    private string? SourceGenerationSelection()
    {
        if (!ShowPoolSnapshotSource || !UsesSourceGeneration) return null;
        if (IsRun && SetupParameters.FirstOrDefault(row => row.Key == "SourceGeneration") is { } span)
            return $"Source generations: [{string.Join("; ", span.Values.Select(value => value.Text))}]";
        var value = EffectiveSetupDefaults.FirstOrDefault(value => value.keyName == "SourceGeneration");
        return value is not null ? $"Source generation: {value.value}" : "Source generation: configured by each run's SourceGeneration span";
    }

    private void ApplyPoolSnapshot(snapshotBranchSource source, bool copyEvolutionParameters)
    {
        if (!CanEditDefaults || !ShowPoolSnapshotSource) throw new InvalidOperationException("This project's source settings are locked.");
        // Resolve and validate before changing either inputs or defaults. Keep deliberately configured sweeps.
        var defaults = copyEvolutionParameters
            ? WorkspaceSnapshotDefaults.FromInvocation(source.Invocation, ResultsFunctionName)
                .Where(value => !EffectiveOutputKeys.Contains(value.keyName, StringComparer.Ordinal)).ToArray()
            : [];
        Quietly(() =>
        {
            foreach (var reference in new[] { source.Snapshot, source.Tests })
            {
                var value = SetupSourceConfigDto.fromDomain(SnapshotBranch.source(reference));
                SetupSourceOverride(value.dataType).Load(value.sourceProjectId, value.sourceData);
            }
            var generationSweep = EffectiveSetupKeys.Contains("SourceGeneration", StringComparer.Ordinal);
            setupQueries = generationSweep
                ? [new() { dataType = SortopiaDataTypeDto.fromDomain(source.Snapshot.DataType), queryParameterKeys = ["SourceGeneration"] }]
                : [];
            if (!generationSweep)
            {
                var retained = SetupParameterDefaults.Where(row => row.Key != "SourceGeneration").Select(row => row.ToDto()).ToArray();
                LoadDefaults(SetupParameterDefaults, [..retained, ParameterBindingDto.fromDomain(ParameterBinding.create(ParamKeys.sourceGenerationKey, source.Generation))]);
                excludedSetupDefaults.Remove("SourceGeneration");
                SetupParameterDefaultsOverride.Load(true);
            }
            if (copyEvolutionParameters)
            {
                var keys = defaults.Select(value => value.keyName).ToHashSet(StringComparer.Ordinal);
                var retained = ResultsParameterDefaults.Where(row => !keys.Contains(row.Key)).Select(row => row.ToDto()).ToArray();
                LoadDefaults(ResultsParameterDefaults, [..retained, ..defaults]);
                excludedResultsDefaults.ExceptWith(keys);
                ResultsParameterDefaultsOverride.Load(true);
            }
        });
        NotifyChanged();
    }
}
