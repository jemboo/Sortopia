using Sortopia.Functions;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Microsoft.FSharp.Collections;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class ToroidalModeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mode_controls_follow_selection_and_keep_inactive_values_in_saved_settings(bool msrs)
    {
        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Toroidal", family: hierarchyKind.Branch);
        var editor = module.Editor!;
        editor.ResultsFunctionName = msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        editor.AddRequiredResultsDefaultsCommand.Execute(null);
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Project", family: hierarchyKind.Branch);
        module.Children.Add(project);
        var mode = editor.ResultsParameterDefaults.Single(row => row.Key == "ToroidalMode");
        Assert.Equal(parameterValueType.ToroidalMode, mode.Value.ValueType);
        Assert.True(mode.Value.HasChoices);
        Assert.Equal(new[] { "Standard", "Scan", "Diffuse" }, mode.Value.Choices);
        var dwell = editor.ResultsParameterDefaults.Single(row => row.Key == "DwellTime");
        dwell.Value.Text = "17";
        foreach (var choice in new[] { "Standard", "Scan", "Diffuse", "Standard", "Scan" })
        {
            mode.Value.Text = choice;
            var visible = editor.EditableResultsParameterDefaults.Select(row => row.Key).ToHashSet();
            var inherited = project.Editor!.InheritedOutputDefaults.Select(row => row.Key).ToHashSet();
            foreach (var keys in new[] { visible, inherited })
            {
                Assert.Equal(choice == "Standard", keys.Contains("MigrationInterval"));
                Assert.Equal(choice == "Standard", keys.Contains("MigrationCount"));
                Assert.Equal(choice == "Scan", keys.Contains("DwellTime"));
                Assert.Equal(choice == "Diffuse", keys.Contains("GridDiffusionSeed"));
                Assert.Contains("ToroidalMode", keys);
            }
            var saved = editor.ToProjectSettings().resultsParameterDefaults;
            Assert.Equal("17", saved.Single(row => row.keyName == "DwellTime").value);
            Assert.Equal(choice, saved.Single(row => row.keyName == "ToroidalMode").value);
            Assert.Contains(saved, row => row.keyName == "MigrationInterval");
            Assert.Contains(saved, row => row.keyName == "GridDiffusionSeed");
            Assert.Equal("ToroidalMode", editor.EditableResultsParameterDefaults.First().Key);
            foreach (var field in editor.EditableResultsParameterDefaults.Where(row => row.ToroidalCaseLabel.Length > 0))
                Assert.Equal(choice + " settings", field.ToroidalCaseLabel);
        }
        mode.Value.Text = "Standard";
        dwell.Value.Text = "0";
        Assert.Empty(dwell.Error);
        mode.Value.Text = "Scan";
        Assert.NotEmpty(dwell.Error);
        mode.Value.Text = "Standard";
        dwell.Value.Text = "invalid";
        Assert.Contains(dwell, editor.EditableResultsParameterDefaults); // Hidden values must remain repairable.
        Assert.NotEmpty(dwell.Error);
    }

    [Fact]
    public void Sealed_diffuse_defaults_and_inspector_hide_other_cases_without_changing_saved_settings()
    {
        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Toroidal", family: hierarchyKind.Branch);
        module.Editor!.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        module.Editor.AddRequiredResultsDefaultsCommand.Execute(null);
        module.Editor.ResultsParameterDefaults.Single(row => row.Key == "ToroidalMode").Value.Text = "Diffuse";
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Project", family: hierarchyKind.Branch);
        module.Children.Add(project);
        var before = MessagePackSetup.serialize(project.Editor!.ToProjectSettings());
        project.Editor.Freeze();
        Assert.True(project.Editor.HasToroidalModeControls);
        var fields = project.Editor.InheritedOutputDefaults.ToArray();
        Assert.Equal("ToroidalMode", fields[0].Key);
        Assert.Equal("Diffuse settings", fields.Single(row => row.Key == "GridDiffusionSeed").ToroidalCaseLabel);
        Assert.DoesNotContain(fields, row => row.Key is "DwellTime" or "MigrationInterval" or "MigrationCount");
        var summary = project.Editor.InspectorSnapshots().Single(row => row.Key == "resultsDefaults").Value;
        Assert.Contains("ToroidalMode = Diffuse", summary);
        Assert.DoesNotContain("DwellTime", summary);
        Assert.DoesNotContain("Migration", summary);
        Assert.DoesNotContain("DwellTime", project.Editor.ResultsRequirementsHint);
        Assert.DoesNotContain("MigrationInterval", project.Editor.ResultsRequirementsHint);
        Assert.Equal(before, MessagePackSetup.serialize(project.Editor.ToProjectSettings()));
    }

    [Fact]
    public void Mode_and_case_span_controls_preserve_saved_values_and_every_combination()
    {
        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Toroidal", family: hierarchyKind.Branch);
        module.Editor!.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        module.Editor.AddRequiredResultsDefaultsCommand.Execute(null);
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Project", family: hierarchyKind.Branch);
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch);
        module.Children.Add(project); project.Children.Add(run);
        var mode = WorkspaceParameterSetsPreviewTests.AddSpan(run, "ToroidalMode", false, "Scan", "Diffuse");
        var dwell = WorkspaceParameterSetsPreviewTests.AddSpan(run, "DwellTime", false, "5", "20");
        WorkspaceParameterSetsPreviewTests.AddSpan(run, "GridDiffusionSeed", false, "7", "9");
        Assert.Equal("Scan settings", dwell.ToroidalCaseLabel);
        Assert.Equal(new[] { "ToroidalMode", "DwellTime", "GridDiffusionSeed" }, run.Editor!.DeclaredResultsParameters.Select(row => row.Key));
        Assert.DoesNotContain(run.Editor.ResultsFunctionParameters, row => row.Name is "MigrationInterval" or "MigrationCount");
        var saved = run.Editor.ToRunInputs(run.Id, run.Name, project.Id);
        var bytes = MessagePackSetup.serialize(saved);
        run.Editor.LoadRun(saved);
        Assert.Equal(bytes, MessagePackSetup.serialize(run.Editor.ToRunInputs(run.Id, run.Name, project.Id)));
        var defaults = ListModule.OfSeq(project.Editor!.ToProjectSettings().resultsParameterDefaults.Select(ParameterBindingDto.toDomain));
        var spans = ListModule.OfSeq(saved.resultsParameterSpans.Select(span => ParameterSpan.fromTexts(span.keyName, (parameterValueType)(span.valueType ?? throw new InvalidOperationException("Missing span type")), ListModule.OfArray(span.values))));
        var sets = ParameterSets.create(defaults, spans);
        Assert.Equal(8, sets.Length);
        Assert.Equal(4, sets.Select(ToroidalModeParameters.read).Distinct().Count());
        Assert.All(run.Editor.DeclaredResultsParameters, span => Assert.Empty(span.Error));
    }
}
