using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sortopia.Workspaces;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed class ModelParameterEditorVisibilityTests
{
    private static (WorkspaceTreeNode Module, WorkspaceTreeNode Project, WorkspaceTreeNode Run) Hierarchy()
    {
        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Module", family: hierarchyKind.Branch);
        Family(module.Editor!, true, "Simple"); Family(module.Editor!, false, "Simple");
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Project", family: hierarchyKind.Branch); module.Children.Add(project);
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch); project.Children.Add(run);
        return (module, project, run);
    }
    private static IEnumerable<WorkspaceParameterBinding> Local(WorkspaceConfigurationViewModel editor, bool setup) =>
        setup ? editor.SetupParameterDefaults : editor.ResultsParameterDefaults;
    private static IEnumerable<WorkspaceParameterBinding> Visible(WorkspaceConfigurationViewModel editor, bool setup) =>
        setup ? editor.LocalSetupParameterDefaults : editor.LocalResultsParameterDefaults;
    private static IEnumerable<WorkspaceParameterBindingPreview> Inherited(WorkspaceConfigurationViewModel editor, bool setup) =>
        setup ? editor.InheritedSetupDefaults : editor.InheritedOutputDefaults;
    private static void Family(WorkspaceConfigurationViewModel editor, bool setup, string family)
    {
        var name = "sorter-model-set.uniform.mssi" + ModelFamilyResultsTests.Suffix(family);
        if (setup) editor.SetupFunctionName = name; else editor.ResultsFunctionName = name;
        (setup ? editor.AddRequiredSetupDefaultsCommand : editor.AddRequiredResultsDefaultsCommand).Execute(null);
    }
    private static void Fields(IEnumerable<string> keys, string family)
    {
        var set = keys.ToHashSet();
        Assert.DoesNotContain("SorterModelType", set);
        Assert.Equal(family == "SimpleR", set.Contains("AMax"));
        Assert.Equal(family == "SimpleR", set.Contains("AInitial"));
        Assert.Equal(family == "SimpleS", set.Contains("ActivationProbability"));
        Assert.Equal(family == "SimpleS MaxPaths", set.Contains("MinPathCount"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changing_functions_updates_inherited_inputs_and_saves_only_the_selected_family(bool setup)
    {
        var (module, project, run) = Hierarchy(); var editor = module.Editor!;
        Family(editor, setup, "SimpleR");
        Local(editor, setup).Single(row => row.Key == "AMax").Value.Text = "7";
        Local(editor, setup).Single(row => row.Key == "AInitial").Value.Text = "-3";
        Family(editor, setup, "SimpleS");
        Local(editor, setup).Single(row => row.Key == "ActivationProbability").Value.Text = "0.8";
        foreach (var family in new[] { "SimpleS MaxPaths", "SimpleS", "Simple", "SimpleR", "SimpleS", "SimpleR", "Simple" })
        {
            Family(editor, setup, family);
            Fields(Visible(editor, setup).Select(row => row.Key), family);
            if (family == "SimpleS")
                Assert.Equal("0.8", Visible(editor, setup).Single(row => row.Key == "ActivationProbability").Value.Text);
            Fields(Visible(editor, setup).First().KeyChoices, family);
            Fields(Inherited(project.Editor!, setup).Select(row => row.Key), family);
            Fields(Inherited(run.Editor!, setup).Select(row => row.Key), family);
            Fields(Visible(editor, !setup).Select(row => row.Key), "Simple");
            var saved = editor.ToProjectSettings();
            Fields((setup ? saved.setupParameterDefaults : saved.resultsParameterDefaults).Select(row => row.keyName), family);
        }
        Family(editor, setup, "SimpleR");
        Assert.Equal("7", Visible(editor, setup).Single(row => row.Key == "AMax").Value.Text);
        Assert.Equal("-3", Visible(editor, setup).Single(row => row.Key == "AInitial").Value.Text);
        Inherited(project.Editor!, setup).Single(row => row.Key == "AMax").OverrideCommand!.Execute(null);
        var rows = Visible(project.Editor!, setup);
        Local(project.Editor!, setup).Single(row => row.Key == "AMax").Value.Text = "10";
        Assert.Same(rows, Visible(project.Editor!, setup));
        Assert.Equal("10", Inherited(run.Editor!, setup).Single(row => row.Key == "AMax").Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaxPaths_sweeps_check_the_threshold_against_every_width(bool setup)
    {
        var (module, _, run) = Hierarchy();
        Family(module.Editor!, setup, "SimpleS MaxPaths");
        var width = Visible(module.Editor!, setup).Single(row => row.Key == "ChannelCount");
        width.Value.Text = "20";
        var count = Visible(module.Editor!, setup).Single(row => row.Key == "MinPathCount");
        count.RemoveCommand.Execute(null);
        Family(module.Editor!, setup, "SimpleS MaxPaths");
        count = Visible(module.Editor!, setup).Single(row => row.Key == "MinPathCount");
        Assert.Equal("80", count.Value.Text);
        count.RemoveCommand.Execute(null);
        width.RemoveCommand.Execute(null);
        WorkspaceParameterSetsPreviewTests.AddSpan(run, "ChannelCount", setup, "16", "20");
        var limits = WorkspaceParameterSetsPreviewTests.AddSpan(run, "MinPathCount", setup, "60", "76");
        var editor = run.Editor!;
        Assert.Contains("64", setup ? editor.SetupParametersError : editor.ResultsParametersError);
        limits.Values[1].Text = "64";
        Assert.Empty(setup ? editor.SetupParametersError : editor.ResultsParametersError);
        Assert.Equal(4, (setup ? editor.SetupParameterSetsPreview : editor.ResultsParameterSetsPreview).Rows.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SimpleR_spans_offer_only_relevant_keys_and_validate_every_start(bool setup)
    {
        var (module, _, run) = Hierarchy(); Family(module.Editor!, setup, "SimpleR");
        var initial = WorkspaceParameterSetsPreviewTests.AddSpan(run, "AInitial", setup, "-1", "1");
        Assert.Contains("AInitial", run.Editor!.PhaseContract(setup).SpanKeys);
        Assert.DoesNotContain("ActivationProbability", run.Editor.PhaseContract(setup).SpanKeys);
        Assert.DoesNotContain("SorterModelType", run.Editor.PhaseContract(setup).SpanKeys);
        Assert.Empty(setup ? run.Editor!.SetupParametersError : run.Editor!.ResultsParametersError);
        Assert.Equal(2, (setup ? run.Editor.SetupParameterSetsPreview : run.Editor.ResultsParameterSetsPreview).Rows.Count());
        initial.Values[1].Text = "2";
        Assert.Contains("[-AMax, AMax]", setup ? run.Editor.SetupParametersError : run.Editor.ResultsParametersError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changing_functions_refreshes_rules_on_retained_default_rows(bool setup)
    {
        var (module, _, run) = Hierarchy();
        Family(module.Editor!, setup, "SimpleR");
        var maximum = Local(module.Editor!, setup).Single(row => row.Key == "AMax");
        maximum.Value.Text = "-1";
        Assert.Contains("0 or greater", maximum.Value.Hint); Assert.NotEmpty(maximum.Value.Error);
        Family(module.Editor!, setup, "SimpleS");
        Assert.Empty(maximum.Value.Error);
        Assert.Equal(Sortopia.Runs.ParameterValue.hint(Sortopia.Runs.parameterValueType.Integer), maximum.Value.Hint);
        Family(module.Editor!, setup, "SimpleR");
        Assert.Same(maximum, Visible(module.Editor!, setup).Single(row => row.Key == "AMax"));
        Assert.Equal("-1", maximum.Value.Text); Assert.NotEmpty(maximum.Value.Error);
        Assert.True((setup ? run.Editor!.SetupRequiredInputs : run.Editor!.ResultsRequiredInputs).Rows.Single(row => row.Key == "AMax").HasIssue);
        maximum.Value.Text = "1";
        Assert.False((setup ? run.Editor.SetupRequiredInputs : run.Editor.ResultsRequiredInputs).Rows.Single(row => row.Key == "AMax").HasIssue);
    }

    [Fact]
    public void Boolean_parameters_with_explicit_choices_show_only_one_selector()
    {
        Exception? failure = null;
        var thread = new Thread(() => {
            try {
                var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Sgd", family: hierarchyKind.Branch);
                module.Editor!.ResultsFunctionName = Sortopia.Functions.ResultsFunctionNames.standardMsuf4SimpleSgd;
                module.Editor.AddRequiredResultsDefaultsCommand.Execute(null);
                var tracking = module.Editor.ResultsParameterDefaults.Single(row => row.Key == "TrackGenealogy").Value;
                var selection = module.Editor.ResultsParameterDefaults.Single(row => row.Key == "InitialSorterSelection").Value;
                var view = new Sortopia.WPF.Views.Pages.Workspace.WorkspaceParameterValueEditor();
                var booleanInput = (ComboBox)view.FindName("BooleanValueInput");
                var choiceInput = (ComboBox)view.FindName("ChoiceValueInput");
                void Show(WorkspaceTypedValue value)
                {
                    view.DataContext = value;
                    view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    view.Measure(new Size(240, double.PositiveInfinity));
                    view.Arrange(new Rect(0, 0, 240, view.DesiredSize.Height)); view.UpdateLayout();
                }
                Show(tracking);
                Assert.Equal(Visibility.Visible, booleanInput.Visibility);
                Assert.Equal(Visibility.Collapsed, choiceInput.Visibility);
                booleanInput.SetCurrentValue(ComboBox.SelectedItemProperty, false);
                Assert.Equal("False", tracking.Text); Assert.Empty(tracking.Error);
                Show(selection);
                Assert.Equal(Visibility.Collapsed, booleanInput.Visibility);
                Assert.Equal(Visibility.Collapsed, choiceInput.Visibility);
                Assert.Equal(Visibility.Visible, ((ContentControl)view.FindName("InitialSelectionEditor")).Visibility);
                selection.Selection.Mode = "Best";
                Assert.StartsWith("Best(", selection.Text); Assert.Empty(selection.Error);
                Show(tracking);
                Assert.Equal(Visibility.Visible, booleanInput.Visibility);
                Assert.Equal(Visibility.Collapsed, choiceInput.Visibility);
                Assert.Equal(false, booleanInput.SelectedItem);
            } catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Wpf_default_lists_update_when_the_function_family_changes()
    {
        WpfTestThread.Run(() =>
        {
            var (module, _, _) = Hierarchy();
            var view = new Sortopia.WPF.Views.Pages.Workspace.WorkspaceConfigurationEditor { DataContext = module.Editor };
            void Layout()
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                view.Measure(new Size(620, double.PositiveInfinity)); view.Arrange(new Rect(0, 0, 620, view.DesiredSize.Height)); view.UpdateLayout();
            }
            foreach (var setup in new[] { false, true })
            {
                view.ActiveItemKey = setup ? "setupDefaults" : "resultsDefaults";
                var list = (ItemsControl)view.FindName(setup ? "SetupParameterDefaultsList" : "ResultsParameterDefaultsList");
                foreach (var family in new[] { "Simple", "SimpleR", "SimpleS", "SimpleS MaxPaths", "SimpleS" })
                {
                    Family(module.Editor!, setup, family); Layout();
                    Fields(list.Items.Cast<WorkspaceParameterBinding>().Select(row => row.Key), family);
                }
            }
        });
    }
}
