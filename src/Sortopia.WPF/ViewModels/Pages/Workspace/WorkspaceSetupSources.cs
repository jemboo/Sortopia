using Sortopia.Workspaces.Serialization;
using Sortopia.Runs;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

/// <summary>A single source choice, including an explicit unassigned override.</summary>
public sealed class WorkspaceSetupSourceOverride : WorkspaceOverrideState
{
    private readonly Func<Guid> inherited;
    private Guid value;
    private sourceDataIdentity? sourceData;
    internal Func<sourceDataIdentity?> InheritedData { get; set; } = () => null;
    internal sourceDataIdentity? SourceData => IsOverridden ? sourceData : InheritedData();
    internal WorkspaceSetupSourceOverride(string title, string owner, Func<Guid> inherited,
        Func<WorkspaceConfigurationViewModel?> source, bool canOverride)
        : base(title, owner, source, canOverride) => this.inherited = inherited;
    protected override string OverrideAction => inherited() == Guid.Empty ? "Define" : "Override";
    public Guid Value
    {
        get => IsOverridden ? value : inherited();
        set { if (CanEditValue && this.value != value) { this.value = value; sourceData = null; RefreshInherited(); NotifyChanged(); } }
    }
    protected override void SeedOverride() { value = inherited(); sourceData = CopyData(InheritedData()); }
    internal static sourceDataIdentity? CopyData(sourceDataIdentity? data) => data is null ? null : new(data.DataId, data.QueryId, data.IsSetup);
    internal void Load(Guid value, sourceDataIdentity? data = null) { this.value = value; sourceData = CopyData(data); LoadState(true); }
}

public sealed partial class WorkspaceConfigurationViewModel
{
    // Browsing snapshots does not change the source. Only an applied pair replaces the two selectors.
    public bool ShowSetupSourceSettings
    {
        get
        {
            if (!ShowPoolSnapshotSource) return true;
            var inputs = EffectiveSetupDataTypes;
            return !inputs.Any(row => row.dataType.kind == "SorterPoolSet" && row.sourceData is not null)
                || !inputs.Any(row => row.dataType.kind == "SortableTests" && row.sourceData is not null);
        }
    }

    public bool ShowSetupSourcePreview => !CanEditDefaults;
    private readonly Dictionary<(string Kind, string Text), WorkspaceSetupSourceOverride> setupSourceOverrides = [];
    private Guid InheritedSetupSource(sortopiaDataTypeDto type) =>
        Parent?.EffectiveSetupDataTypes.FirstOrDefault(row => SameType(row.dataType, type))?.sourceProjectId ?? Guid.Empty;
    private WorkspaceSetupSourceOverride? LocalSetupSource(sortopiaDataTypeDto type) =>
        setupSourceOverrides.TryGetValue((type.kind, type.value), out var state) && state.IsOverridden ? state : null;
    private WorkspaceConfigurationViewModel? DefinedSetupSourceOwner(sortopiaDataTypeDto type) =>
        IsRun ? Parent?.DefinedSetupSourceOwner(type) : frozenSettings is not null ? this
        : LocalSetupSource(type) is not null ? this
        : Parent?.DefinedSetupSourceOwner(type);
    private WorkspaceConfigurationViewModel SetupSourceOwner(sortopiaDataTypeDto type) =>
        DefinedSetupSourceOwner(type) ?? (IsRun ? Parent : null) ?? this;

    private WorkspaceSetupSourceOverride SetupSourceOverride(sortopiaDataTypeDto type)
    {
        var key = (type.kind, type.value);
        if (setupSourceOverrides.TryGetValue(key, out var existing)) return existing;
        var state = new WorkspaceSetupSourceOverride(type.kind, IsModule ? "module" : IsProject ? "project" : "run",
            () => InheritedSetupSource(type), () => Parent?.DefinedSetupSourceOwner(type), IsDefaults);
        state.FixedByFunction = () => !NeedsSource(type);
        state.InheritedData = () => Parent?.EffectiveSetupDataTypes.FirstOrDefault(row => SameType(row.dataType, type))?.sourceData;
        state.IsReadOnly = IsReadOnly;
        state.Changed += NotifyChanged;
        setupSourceOverrides.Add(key, state);
        return state;
    }
    private void LoadSetupSources(setupSourceConfigDto[]? sources)
    {
        initialPoolSettings = null;
        foreach (var state in setupSourceOverrides.Values) state.Changed -= NotifyChanged;
        setupSourceOverrides.Clear();
        foreach (var source in sources ?? []) SetupSourceOverride(source.dataType).Load(source.sourceProjectId, source.sourceData);
        SetupDataTypes.Clear();
    }
    private setupSourceConfigDto[] LocalSetupSources => (DeclaredSetup ?? [])
        .Select(row => (row.dataType, source: LocalSetupSource(row.dataType)))
        .Where(row => row.source is not null && NeedsSource(row.dataType))
        .Select(row => new setupSourceConfigDto { dataType = row.dataType, sourceProjectId = row.source!.Value,
            sourceData = WorkspaceSetupSourceOverride.CopyData(row.source.SourceData) }).ToArray();
    internal void PrepareSetupSource(string kind, string text)
    {
        if (!ShowSetupSourceSettings) return;
        var type = new sortopiaDataTypeDto { kind = kind, value = text };
        if (CanEditDefaults && (DeclaredSetup ?? []).Any(row => SameType(row.dataType, type)) && NeedsSource(type))
            SetupSourceOverride(type).IsOverridden = true;
    }
}
