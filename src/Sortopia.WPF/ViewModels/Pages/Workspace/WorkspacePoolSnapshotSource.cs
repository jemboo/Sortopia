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
    private readonly Action clear;
    private readonly Func<string?> generationSelection;
    private CancellationTokenSource? cancellation;
    private bool loaded, busy;
    private bool copyEvolutionParameters;
    private string context = "";
    private Task loading = Task.CompletedTask;
    private Guid? selectedProjectId;
    private WorkspaceSnapshotRun? selectedRun;
    private snapshotBranchChoice? selectedSnapshot;
    private string generationText = "Source generation: not selected";
    private string error = "";
    private WorkspaceSnapshotRun[] runs = [];

    internal WorkspacePoolSnapshotSource(Func<IEnumerable<WorkspaceSourceProject>> projects, Func<setupDataTypeConfigDto?> current,
        Func<bool> editable, Action<snapshotBranchSource, bool> apply, Action clear, Func<string?>? generationSelection = null)
    {
        this.projects = projects; this.current = current; this.editable = editable; this.apply = apply; this.clear = clear;
        this.generationSelection = generationSelection ?? (() => null);
        ReloadCommand = new RelayCommand(async () => await LoadAsync(true), () => !IsBusy);
        ApplyCommand = new RelayCommand(async () => await ApplyAsync(), () => CanApply);
        ClearCommand = new RelayCommand(ClearSelection, () => CanSelect && ShowClear);
    }
    private static bool ProducesSnapshots(WorkspaceSourceProject project) =>
        ResultsFunctionCatalog.functions.TryGetValue(project.Settings.resultsFunctionName, out var definition)
        && definition.SupportsEvolutionReporting;

    public WorkspaceSourceProject[] Projects { get; private set; } = [];
    public bool HasSnapshotProject => selectedProjectId.HasValue;
    public bool ShowClear => HasSnapshotProject || current()?.sourceData is not null;
    public string ClearHint => !CanEdit
        ? "Change sources on an editable project. For a locked project, choose Create new version to keep existing results."
        : current()?.sourceData is null ? "Stop browsing snapshots and keep the current sources."
        : "Return to initial pools and remove SourceGeneration defaults and spans. Saved snapshots and results are unchanged.";
    public bool CanEdit => editable();
    public bool IsBusy => busy;
    public bool CanSelect => CanEdit && !IsBusy;
    public string GenerationText => generationSelection() ?? generationText;
    public string Error => error;
    public string Hint
    {
        get
        {
            var input = current();
            if (!CanEdit && input?.sourceData is not null
                && Projects.FirstOrDefault(project => project.Id == input.sourceProjectId) is { } source)
            {
                var path = source.Location.Length == 0 ? source.Name : $"{source.Location} / {source.Name}";
                return $"Source project · {path}\nThe branch uses the matching tests and starts at generation 0.";
            }
            if (generationSelection() is not null)
                return "Set SourceGeneration in setup defaults or a run span. The snapshot fixes the source run and matching tests. New evolution starts at generation 0.";
            if (input?.sourceData is not null)
                return "Fixed to this saved snapshot and its matching SortableTests. The new evolution starts at generation 0.";
            if (!CanEdit) return "";
            return HasSnapshotProject
                ? "Select a saved source run and generation, then use that snapshot. Only permanent snapshots are listed."
                : "Choose initial pools and SortableTests below, or select an evolution project here to branch from a saved snapshot.";
        }
    }
    public Guid? SelectedProjectId
    {
        get => selectedProjectId;
        // WPF briefly clears SelectedValue when the project list is refreshed.
        set { if (value.HasValue && CanSelect && SetProperty(ref selectedProjectId, value)) _ = LoadAsync(true); }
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
    public RelayCommand ClearCommand { get; }
    private void ClearSelection()
    {
        selectedProjectId = null;
        if (current()?.sourceData is not null) clear();
        else _ = LoadAsync(true);
    }
    internal void RefreshContext() { if (loaded) _ = LoadAsync(); }
    private void Refresh()
    {
        OnPropertyChanged("");
        OnPropertyChanged(nameof(SelectedProjectId));
        ReloadCommand.RaiseCanExecuteChanged(); ApplyCommand.RaiseCanExecuteChanged(); ClearCommand.RaiseCanExecuteChanged();
    }

    public Task LoadAsync(bool force = false)
    {
        var input = current();
        var pools = projects().Where(project => WorkspaceSourceContracts.HasOutput(project, "SorterPoolSet", "")).ToArray();
        var producer = pools.FirstOrDefault(project => project.Id == input?.sourceProjectId);
        Projects = pools.Where(ProducesSnapshots).ToArray();
        var key = $"{producer?.Folder}|{producer?.Settings.resultsFunctionName}|{input?.sourceProjectId}|{input?.sourceData?.DataId}|{input?.sourceData?.QueryId}|{CanEdit}";
        if (loaded && context == key && !force) { Refresh(); return loading; }
        if (!loaded) copyEvolutionParameters = input?.sourceData is null;
        if (!loaded || context != key) selectedProjectId = Projects.FirstOrDefault(project => project.Id == input?.sourceProjectId)?.Id;
        loaded = true; context = key;
        cancellation?.Cancel(); cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        loading = ReadAsync(input, producer, Projects.FirstOrDefault(project => project.Id == selectedProjectId), cancellation.Token);
        return loading;
    }

    private async Task ReadAsync(setupDataTypeConfigDto? input, WorkspaceSourceProject? producer, WorkspaceSourceProject? choice, CancellationToken token)
    {
        busy = true; error = "";
        generationText = input?.sourceData is not null ? "Source generation: loading…"
            : producer is not null && !ProducesSnapshots(producer) ? "Initial pools selected. No source generation is required."
            : "Source generation: not selected";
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
    private (setupSourceConfigDto[] Sources, resultsDataTypeConfigDto[] Queries)? initialPoolSettings;
    public bool ShowPoolSnapshotSource => IsBranch && SetupFunctionName == SetupFunctionNames.poolSource;
    public WorkspacePoolSnapshotSource PoolSnapshotSource => poolSnapshotSource ??= new(
        sources, () => EffectiveSetupDataTypes.FirstOrDefault(row => row.dataType.kind == "SorterPoolSet" && row.dataType.value == ""),
        () => CanEditDefaults && ShowPoolSnapshotSource, ApplyPoolSnapshot, ClearPoolSnapshot, SourceGenerationSelection);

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
            ? WorkspaceSnapshotDefaults.FromInvocation(source.Invocation, ResultsFunctionName, source.Model?.Value, ResultsFunctionVersion)
                .Where(value => !EffectiveOutputKeys.Contains(value.keyName, StringComparer.Ordinal)).ToArray()
            : [];
        Quietly(() =>
        {
            // Returning to initial pools in the same editor should restore local choices, including query keys.
            if (ShowSetupSourceSettings && !UsesSourceGeneration)
                initialPoolSettings = (LocalSetupSources, setupQueries);
            foreach (var reference in new[] { source.Snapshot, source.Tests })
            {
                var value = SetupSourceConfigDto.fromDomain(SnapshotBranch.source(reference));
                SetupSourceOverride(value.dataType).Load(value.sourceProjectId, value.sourceData);
            }
            RememberPoolModel(source.Snapshot.ProjectId, source.Snapshot.Id, source.Model?.Value);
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

    private void ClearPoolSnapshot()
    {
        if (!CanEditDefaults || !ShowPoolSnapshotSource) return;
        Quietly(() =>
        {
            var previous = initialPoolSettings;
            LoadSetupSources(previous?.Sources ?? LocalSetupSources.Where(source => source.sourceData is null).ToArray());
            if (previous is { } settings) setupQueries = settings.Queries;
            // Keep ordinary inherited choices. Block inherited pins and enable empty pickers immediately.
            foreach (var row in EffectiveSetupDataTypes.Where(row => row.sourceData is not null || row.sourceProjectId == Guid.Empty))
                SetupSourceOverride(row.dataType).Load(Guid.Empty);
            RemoveSourceGeneration();
        });
        NotifyChanged();
    }

    private void RemoveSourceGeneration()
    {
        const string key = "SourceGeneration";
        foreach (var row in SetupParameterDefaults.Where(row => row.Key == key).ToArray())
            SetupParameterDefaults.Remove(row);
        if (SetupParameterDefaults.Count == 0) SetupParameterDefaultsOverride.Load(false);
        if (Parent?.HasSourceGenerationDefault == true) excludedSetupDefaults.Add(key);
        else excludedSetupDefaults.Remove(key);
        foreach (var query in setupQueries.Where(row => row.queryParameterKeys.Contains(key)).ToArray())
            UpdateQueryKey(query.dataType, true, key, false);

        // A removed query key would otherwise leave an invalid retained span on each run.
        foreach (var child in childEditors().Where(child => child.IsEditable))
        {
            if (child.IsRun)
                child.Quietly(() =>
                {
                    foreach (var span in child.SetupParameters.Where(span => span.Key == key).ToArray())
                        child.SetupParameters.Remove(span);
                    child.linkedParameterKeys = child.linkedParameterKeys.Where(name => name != key).ToArray();
                });
            else if (child.ShowPoolSnapshotSource && !child.LocalSetupSources.Any(source => source.dataType.kind == "SorterPoolSet"))
                child.Quietly(child.RemoveSourceGeneration);
        }
    }
}
