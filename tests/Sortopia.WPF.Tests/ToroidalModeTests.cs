using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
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
}
