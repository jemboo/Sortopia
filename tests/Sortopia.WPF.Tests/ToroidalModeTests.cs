using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class ToroidalModeTests
{
    internal static WorkspaceTreeNode Project(string value)
    {
        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Toroidal", family: hierarchyKind.Branch);
        module.Editor!.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Project", family: hierarchyKind.Branch);
        module.Children.Add(project);
        project.Editor!.LoadLocalSettings(new() { resultsParameterDefaults = [new() { keyName = "ToroidalMode", valueType = (int)parameterValueType.ToroidalMode, value = value }] });
        return project;
    }

    [Theory]
    [InlineData("Standard(migrationInterval=37, migrationCount=3)", "Standard")]
    [InlineData("Scan(dwellTime=17)", "Scan")]
    [InlineData("Diffuse(gridDiffusionSeed=29)", "Diffuse")]
    public void Opening_saved_value_exposes_case_fields_without_creating_other_parameters(string text, string kind)
    {
        var editor = Project(text).Editor!;
        var before = MessagePackSetup.serialize(editor.ToLocalSettings());
        var row = Assert.Single(editor.ResultsParameterDefaults);
        Assert.True(row.Value.IsToroidalMode);
        Assert.Equal(kind, row.Value.Toroidal.Mode);
        Assert.Equal(ToroidalMode.fromString(text), ParameterValue.tryGet<toroidalMode>(ParameterValue.parse(row.ValueType, row.Value.Text)).Value);
        Assert.Equal(before, MessagePackSetup.serialize(editor.ToLocalSettings()));
        Assert.DoesNotContain(row.KeyChoices, key => key is "MigrationInterval" or "MigrationCount" or "DwellTime" or "GridDiffusionSeed");
        Assert.DoesNotContain(editor.ResultsFunctionParameters, parameter => parameter.Name is "MigrationInterval" or "MigrationCount" or "DwellTime" or "GridDiffusionSeed");
    }

    [Fact]
    public void Zero_interval_disables_migration_and_preserves_the_count_on_reload()
    {
        var editor = Project("Standard(migrationInterval=10, migrationCount=3)").Editor!;
        var value = Assert.Single(editor.ResultsParameterDefaults).Value;
        value.Toroidal.MigrationInterval = "-1";
        Assert.NotEmpty(value.EditorError);
        value.Toroidal.MigrationInterval = "0";
        Assert.Empty(value.EditorError);
        Assert.Empty(value.Error);
        Assert.False(value.Toroidal.CanEditMigrationCount);
        value.Toroidal.MigrationCount = "9";
        editor.LoadLocalSettings(editor.ToLocalSettings());
        var saved = Assert.Single(editor.ResultsParameterDefaults).Value;
        Assert.False(saved.Toroidal.CanEditMigrationCount);
        Assert.Equal("0", saved.Toroidal.MigrationInterval);
        Assert.Equal("3", saved.Toroidal.MigrationCount);
        Assert.Equal(toroidalMode.NewStandard(new(0, 3)), ToroidalMode.fromString(saved.Text));
        saved.Toroidal.MigrationInterval = "5";
        Assert.True(saved.Toroidal.CanEditMigrationCount);
        Assert.Equal("3", saved.Toroidal.MigrationCount);
        saved.Toroidal.MigrationCount = "2";
        Assert.Equal(toroidalMode.NewStandard(new(5, 2)), ToroidalMode.fromString(saved.Text));
    }

    [Fact]
    public void All_case_drafts_survive_switches_save_and_reload_inside_one_parameter()
    {
        var editor = Project("Diffuse(gridDiffusionSeed=29)").Editor!;
        var value = Assert.Single(editor.ResultsParameterDefaults).Value;
        var fields = value.Toroidal;
        fields.Mode = "Scan"; fields.DwellTime = "17";
        fields.Mode = "Standard"; fields.MigrationInterval = "23"; fields.MigrationCount = "3";
        fields.Mode = "Diffuse";
        Assert.Equal("29", fields.GridDiffusionSeed);
        Assert.Empty(value.Error);
        var saved = MessagePackSetup.deserialize<projectLocalSettingsDto>(MessagePackSetup.serialize(editor.ToLocalSettings()));
        Assert.Single(saved.resultsParameterDefaults);
        Assert.Equal("Diffuse(gridDiffusionSeed=29)", editor.ResultsFunctionParameters.Single(row => row.Name == "ToroidalMode").Value);
        editor.LoadLocalSettings(saved);
        fields = Assert.Single(editor.ResultsParameterDefaults).Value.Toroidal;
        fields.Mode = "Scan"; Assert.Equal("17", fields.DwellTime);
        fields.Mode = "Standard"; Assert.Equal("23", fields.MigrationInterval); Assert.Equal("3", fields.MigrationCount);
        fields.Mode = "Diffuse"; Assert.Equal("29", fields.GridDiffusionSeed);
    }

    [Fact]
    public void Unfinished_case_drafts_are_retained_without_invalidating_another_selected_case()
    {
        var editor = Project("Scan(dwellTime=17)").Editor!;
        var value = Assert.Single(editor.ResultsParameterDefaults).Value;
        value.Toroidal.DwellTime = "";
        Assert.NotEmpty(value.EditorError); Assert.NotEmpty(value.Error);
        value.Toroidal.Mode = "Diffuse";
        Assert.Empty(value.Error);
        var saved = editor.ToLocalSettings();
        editor.LoadLocalSettings(saved);
        value = Assert.Single(editor.ResultsParameterDefaults).Value;
        value.Toroidal.Mode = "Scan";
        Assert.Equal("", value.Toroidal.DwellTime); Assert.NotEmpty(value.EditorError);
        value.Toroidal.DwellTime = "5";
        Assert.Empty(value.Error);
    }

    [Fact]
    public void Sweep_preview_uses_the_effective_count_but_keeps_the_draft_and_flags_duplicates()
    {
        var project = Project("Scan(dwellTime=10)");
        project.Parent!.Editor!.AddRequiredResultsDefaultsCommand.Execute(null);
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch);
        project.Children.Add(run);
        var span = WorkspaceParameterSetsPreviewTests.AddSpan(run, "ToroidalMode", false,
            "Standard(migrationInterval=0, migrationCount=3)", "Standard(migrationInterval=10, migrationCount=7)");
        var editor = run.Editor!;
        Assert.Empty(editor.ResultsParametersError);
        var first = editor.ResultsParameterSetsPreview.Rows[0].ParameterSet;
        Assert.Equal(toroidalMode.NewStandard(new(0, 0)), ToroidalModeParameters.read(first));
        Assert.Equal("3", span.Values[0].Toroidal.MigrationCount);
        span.Values[1].Toroidal.MigrationInterval = "0";
        Assert.Contains("MigrationCount is ignored", editor.ResultsParametersError);
        Assert.Empty(editor.ResultsParameterSetsPreview.Rows);
        span.Values[1].Toroidal.MigrationInterval = "10";
        Assert.Empty(editor.ResultsParametersError);
        Assert.Equal("7", span.Values[1].Toroidal.MigrationCount);
        Assert.Equal(2, editor.ResultsParameterSetsPreview.Rows.Length);
    }

    [Fact]
    public void Complete_mode_spans_preserve_each_entry_and_other_parameter_combinations()
    {
        var project = Project("Scan(dwellTime=10)");
        project.Parent!.Editor!.AddRequiredResultsDefaultsCommand.Execute(null);
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch);
        project.Children.Add(run);
        var mode = WorkspaceParameterSetsPreviewTests.AddSpan(run, "ToroidalMode", false,
            "Scan(dwellTime=5)", "Scan(dwellTime=20)", "Diffuse(gridDiffusionSeed=7)", "Diffuse(gridDiffusionSeed=9)");
        WorkspaceParameterSetsPreviewTests.AddSpan(run, "MutationMod", false, "0", "1");
        Assert.Equal(4, mode.Values.Count);
        mode.Values[0].Toroidal.DwellTime = "6";
        Assert.Equal("20", mode.Values[1].Toroidal.DwellTime);
        var saved = run.Editor!.ToRunInputs(run.Id, run.Name, project.Id);
        run.Editor.LoadRun(saved);
        Assert.Equal(MessagePackSetup.serialize(saved), MessagePackSetup.serialize(run.Editor.ToRunInputs(run.Id, run.Name, project.Id)));
        Assert.Equal(new[] { "MutationMod", "ToroidalMode" }, run.Editor.ResultsParameters.Select(row => row.Key).Order().ToArray());
        Assert.Equal(8, run.Editor.ResultsParameterSetsPreview.Rows.Count());
        Assert.Empty(run.Editor.ResultsParametersError);
    }

    [Fact]
    public void Inherited_mode_is_overridden_as_one_value_and_locked_values_cannot_change()
    {
        var project = Project("Scan(dwellTime=17)");
        var editor = project.Editor!;
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch);
        project.Children.Add(run);
        Assert.Empty(run.Editor!.ResultsParameterDefaults);
        Assert.Equal("Scan(dwellTime=17)", run.Editor.InheritedOutputDefaults.Single(row => row.Key == "ToroidalMode").Value);
        var value = Assert.Single(editor.ResultsParameterDefaults).Value;
        editor.Freeze();
        var before = MessagePackSetup.serialize(editor.ToProjectSettings());
        value.Toroidal.Mode = "Diffuse"; value.Toroidal.DwellTime = "99";
        Assert.Equal(before, MessagePackSetup.serialize(editor.ToProjectSettings()));
    }
}
