using Sortopia.Workspaces.Serialization;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed partial class WorkspaceConfigurationViewModel
{
    internal WorkspaceItemSnapshot DescriptionSnapshot()
    {
        var field = DescriptionOverride;
        return new("description", "General", field.Title, field.IsOverridden && field.EffectiveValue.Length == 0 ? "(empty)" : field.EffectiveValue,
            field.HasInheritedSource ? "" : field.IsOverridden ? "Local" : "Default", field.Error,
            field.InheritedSource ?? (field.IsOverridden ? this : null), IsReadOnly || field.InheritedSource?.IsReadOnly == true);
    }
    internal bool HasParameterDefaults(bool setup) => (setup ? EffectiveSetupDefaults : EffectiveOutputDefaults).Length > 0;
    internal IEnumerable<WorkspaceItemSnapshot> InspectorSnapshots()
    {
        static string State(WorkspaceOverrideState state) => state.HasInheritedSource ? ""
            : state.FixedByFunction?.Invoke() == true ? "Defined by function" : state.IsOverridden ? "Local" : "Default";
        bool Locked(WorkspaceConfigurationViewModel? source = null) => IsReadOnly || source?.IsReadOnly == true;
        WorkspaceItemSnapshot Field(string key, string group, WorkspaceOverrideField field) =>
            new(key, group, field.Title, field.IsOverridden && field.EffectiveValue.Length == 0 ? "(empty)" : field.EffectiveValue,
                State(field), field.Error, field.InheritedSource ?? (field.IsOverridden ? this : null), Locked(field.InheritedSource));
        WorkspaceItemSnapshot ProjectField(string key, string group, WorkspaceProjectField field) =>
            new(key, group, field.Title, field.EffectiveValue.Length == 0 ? "(empty)" : field.EffectiveValue,
                "", field.Error, field.InheritedSource ?? this, Locked(field.InheritedSource));
        WorkspaceItemSnapshot List(string key, string group, WorkspaceListOverride state, string value, string error) =>
            new(key, group, state.Title, value, State(state), error, state.InheritedSource, Locked(state.InheritedSource));
        WorkspaceItemSnapshot Defaults(bool setup)
        {
            var values = (setup ? EffectiveSetupDefaults : EffectiveOutputDefaults)
                .Where(value => ShowParameterDefault(setup, value.keyName, (Sortopia.Runs.parameterValueType)value.valueType, value.value))
                .OrderBy(value => ParameterEditorOrder(setup, value.keyName)).ThenBy(value => value.keyName, StringComparer.OrdinalIgnoreCase).ToArray();
            return new(setup ? "setupDefaults" : "resultsDefaults", setup ? "Setup" : "Results", "Parameter defaults",
                values.Length == 0 ? "None" : string.Join("; ", values.Select(value => $"{value.keyName} = {WorkspaceTypedValue.Display((Sortopia.Runs.parameterValueType)value.valueType, value.value)}")), "",
                setup ? SetupParameterDefaultsError : ResultsParameterDefaultsError, IsRun ? Parent : null, Locked(IsRun ? Parent : null));
        }
        static string Types(IEnumerable<sortopiaDataTypeDto> values) => Summary(values.Select(value => value.value.Length == 0 ? value.kind : $"{value.kind}: {value.value}"));
        static string Spans(IEnumerable<WorkspaceParameterSpan> values) => Summary(values.Select(span => $"{span.Key}: {string.Join(", ", span.Values.Select(value => value.DisplayText))}"));
        if (IsBranch) yield return Field("setupFunction", "Setup", SetupFunctionOverride) with { Error = SetupFunctionError };
        yield return Field("resultsFunction", IsBranch ? "Results" : "Functions", ResultsFunctionOverride) with { Error = ResultsFunctionError };
        yield return DescriptionSnapshot();
        if (!IsModule) yield return ProjectField("resultsDatabase", "Results", ResultsDatabaseField);
        if (!IsModule && IsBranch) yield return ProjectField("setupDatabase", "Setup", SetupDatabaseField);
        if (ShowReportingConfiguration)
            yield return new("evolutionReporting", "Reporting", "Evolution reporting",
                UsesSnapshotControls ? $"SnapshotInterval: {SnapshotInterval}; SnapshotCount: {SnapshotCount}; Temp snapshot: {TempSnapshotInterval}; {SnapshotTargetText} Pool summaries: {SummaryReporting.Schedule}"
                    : ReportingEnabled ? $"Full snapshots: {SnapshotReporting.Schedule}; Pool summaries: {SummaryReporting.Schedule}" : "Disabled",
                "Run settings", ReportingError, IsLocked: !CanEditReporting || UsesSnapshotControls && !CanEditSnapshotInterval,
                LockHint: PreserveSavedReporting ? "Saved reporting belongs to an older function version. Create a new project version to edit it."
                    : UsesSnapshotControls && !CanEditSnapshotInterval ? "Snapshot interval is locked; snapshot count may increase" : "");
        if (ShowResultsConfiguration)
        {
            yield return List("resultsTypes", "Results", OutputTypesOverride, IsModule ? Types(EffectiveOutputs)
                : Summary(ResultsQueryOutputs.Select(output => output.InspectorSummary)), FirstError(OutputTypesError, ResultsQueryKeysError))
                with { Title = IsModule ? "Results data types" : "Outputs and query keys", Status = IsModule ? "Defined by function" : IsRun ? "" : "Project query choices",
                    Source = IsRun ? Parent : IsProject ? this : OutputTypesOverride.InheritedSource, IsLocked = Locked(IsRun ? Parent : null) };
            yield return Defaults(false);
            if (IsRun)
                yield return new("resultsSpans", "Results", "Required parameters and spans", Spans(ResultsParameters), ResultsRequiredInputs.Summary, ResultsParametersError, this, IsReadOnly);
        }
        else if (HasParameterDefaults(false)) yield return Defaults(false);
        if (ShowSetupConfiguration)
        {
            yield return new("setupOutputs", "Setup", "Setup outputs and source projects",
                Summary(InheritedSetupDataTypes.Select(row => $"{row.DataType.Kind}: {row.DataType.Text} · {(row.RequiresSource ? row.Source?.Name ?? "Source not assigned" : "Generated from parameters")} · keys: {row.QueryKeysSummary}")),
                "", FirstError(SetupDataTypesError, SetupQueryKeysError), IsRun ? Parent : null, Locked(IsRun ? Parent : null));
            yield return Defaults(true);
            if (IsRun)
                yield return new("setupSpans", "Setup", "Required parameters and spans", Spans(SetupParameters), SetupRequiredInputs.Summary, SetupParametersError, this, IsReadOnly);
        }
        else if (IsBranch && HasParameterDefaults(true)) yield return Defaults(true);
    }
}
