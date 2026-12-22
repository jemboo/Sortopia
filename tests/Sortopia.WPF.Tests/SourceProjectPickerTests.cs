using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed class SourceProjectPickerTests
{
    [Fact]
    public void Incompatible_projects_stay_visible_with_reasons_and_become_selectable_when_the_function_supports_them()
        => RunSta(CheckPicker);

    private static void RunSta(Action check)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { check(); } catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Applied_snapshot_hides_source_cards_but_keeps_generation_controls_and_initial_pool_choices() => RunSta(() =>
    {
        var initial = SourceEvaluationInputsTests.Source("SorterPoolSet", "InitialSorterCount");
        initial.Settings.resultsFunctionName = ResultsFunctionNames.toroidalSorterPools;
        var tests = SourceEvaluationInputsTests.Source("SortableTests", "PrefixLibId");
        var evolution = SourceEvaluationInputsTests.Source("SorterPoolSet");
        evolution.Settings.resultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        IEnumerable<WorkspaceSourceProject> Sources() => [initial, tests, evolution];
        var module = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Module, true, () => null, () => "Module", Sources);
        module.SetupFunctionName = SetupFunctionNames.poolSource;
        module.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var project = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Project, true, () => module, () => "Project", Sources);
        var ordinary = new projectLocalSettingsDto { setupSources = [
            new() { dataType = new() { kind = "SorterPoolSet", value = "" }, sourceProjectId = initial.Id },
            new() { dataType = new() { kind = "SortableTests", value = "" }, sourceProjectId = tests.Id }
        ] };
        module.LoadModuleOverrides(new() { setupFunctionName = SetupFunctionNames.poolSource,
            resultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd, setupSources = ordinary.setupSources });
        project.LoadLocalSettings(ordinary);
        var editor = new WorkspaceConfigurationEditor { DataContext = project, ActiveItemKey = "setupOutputs" };
        var window = new Window { Content = editor, Width = 700, Height = 900, Left = -20000, Top = -20000,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        try
        {
            window.Show();
            var clear = editor.PoolSnapshotEditor.ClearSnapshotButton;
            void ClickClear() => ((IInvokeProvider)new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke)!).Invoke();
            void Check(bool showSources)
            {
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                window.UpdateLayout();
                Assert.True(editor.PoolSnapshotEditor.IsVisible);
                Assert.Equal(showSources && project.CanEditDefaults, editor.SetupDataTypesList.IsVisible);
                Assert.Equal(showSources && !project.CanEditDefaults, editor.InheritedSetupDataTypesList.IsVisible);
                Assert.True(editor.SetupQueryOutputsList.IsVisible);
                Assert.Same(editor.FindResource(showSources ? "OutputQuery" : "QueryChoices"), editor.SetupQueryOutputsList.ItemTemplate);
            }
            Check(true);
            Assert.False(clear.IsVisible);
            project.PoolSnapshotSource.SelectedProjectId = evolution.Id;
            Check(true); // Browsing an evolution project does not commit its snapshot.
            Assert.True(clear.IsEnabled);
            ClickClear();
            Check(true);
            Assert.Null(project.PoolSnapshotSource.SelectedProjectId);
            Assert.Equal(new[] { initial.Id, tests.Id }, project.SetupDataTypes.Select(row => row.SourceProjectId));
            var pinned = new projectLocalSettingsDto {
                setupSources = ordinary.setupSources.Select(row => new setupSourceConfigDto {
                    dataType = row.dataType, sourceProjectId = evolution.Id,
                    sourceData = new(Guid.NewGuid(), Guid.NewGuid(), row.dataType.kind == "SortableTests")
                }).ToArray(),
                setupParameterDefaults = [ParameterBindingDto.fromDomain(ParameterBinding.create(ParamKeys.sourceGenerationKey, 2500))]
            };
            project.LoadLocalSettings(pinned);
            Check(false);
            Assert.True(clear.IsVisible);
            Assert.True(clear.IsEnabled); // The saved source folder is unavailable in this fixture.
            var generation = project.SetupQueryOutputs.SelectMany(row => row.FixedParameters).Single();
            Assert.Equal("SourceGeneration", generation.Key);
            generation.UseAsQueryKeyCommand.Execute(null);
            Check(false);
            Assert.True(project.SetupQueryOutputs.SelectMany(row => row.Keys).Single().Selected);
            ClickClear();
            Check(true);
            Assert.False(clear.IsVisible);
            Assert.Empty(project.PoolSnapshotSource.Error);
            Assert.DoesNotContain(project.SetupQueryOutputs.SelectMany(row => row.Keys), key => key.Selected);
            Assert.All(project.ToProjectSettings().setupDataTypes, input => Assert.Null(input.sourceData));
            Assert.Equal(new[] { initial.Id, tests.Id }, project.SetupDataTypes.Select(row => row.SourceProjectId));
            project.LoadLocalSettings(pinned);
            project.Freeze();
            Check(false);
            Assert.True(clear.IsVisible);
            Assert.False(clear.IsEnabled);
            project.PoolSnapshotSource.ClearCommand.Execute(null);
            Assert.All(project.ToProjectSettings().setupDataTypes, input => Assert.NotNull(input.sourceData));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Editing_setup_or_results_queries_preserves_both_source_selections(bool inherited) => RunSta(() =>
    {
        var models = SourceEvaluationInputsTests.Source("SorterModelSet", "StageWeights");
        var tests = SourceEvaluationInputsTests.Source("SortableTests", "PrefixLibId");
        // The workspace rebuilds project choices, including their run lists, on refresh.
        IEnumerable<WorkspaceSourceProject> Sources() =>
            [models with { RunNames = new Dictionary<Guid, string>() }, tests with { RunNames = new Dictionary<Guid, string>() }];
        var module = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Module, true, () => null, () => "Module", Sources);
        module.SetupFunctionName = SetupFunctionNames.evaluationSource;
        module.ResultsFunctionName = ResultsFunctionNames.toroidalSorterPools;
        var project = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Project, true, () => module, () => "Project", Sources);
        project.RefreshInherited();
        foreach (var row in (inherited ? module : project).SetupDataTypes)
        {
            row.SourceOverride!.IsOverridden = true;
            row.SourceProjectId = row.DataType.Kind == "SorterModelSet" ? models.Id : tests.Id;
        }
        project.RefreshInherited();
        var editor = new WorkspaceConfigurationEditor { DataContext = project, ActiveItemKey = "setupOutputs" };
        void CheckSelections()
        {
            editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            editor.Measure(new Size(840, 3200));
            editor.Arrange(new Rect(0, 0, 840, 3200));
            editor.UpdateLayout();
            var rows = (ItemsControl)editor.FindName("SetupDataTypesList");
            Assert.Equal(2, rows.Items.Count);
            foreach (var row in project.SetupDataTypes)
            {
                var container = (ContentPresenter)rows.ItemContainerGenerator.ContainerFromItem(row);
                var picker = (ComboBox)rows.ItemTemplate.FindName("SetupSourceProjectInput", container);
                Assert.Empty(Validation.GetErrors(picker));
                Assert.Equal(row.DataType.Kind == "SorterModelSet" ? models.Id : tests.Id, row.SourceProjectId);
                Assert.Equal(row.SourceProjectId, picker.SelectedValue);
                Assert.Equal(!inherited, row.SourceOverride!.IsOverridden);
            }
        }
        CheckSelections();
        foreach (var setup in new[] { true, false })
        {
            editor.ActiveItemKey = setup ? "setupOutputs" : "resultsTypes";
            var keyName = setup ? "StageWeights" : "InitialSorterCount";
            WorkspaceQueryKeyChoice Key() => (setup ? project.SetupQueryOutputs : project.ResultsQueryOutputs)
                .SelectMany(output => output.Keys).Single(key => key.Key == keyName);
            var initial = Key().Selected;
            Key().Selected = !initial;
            Assert.Equal(!initial, Key().Selected);
            editor.ActiveItemKey = "setupOutputs";
            CheckSelections();
        }
    });

    private static void CheckPicker()
    {
        WorkspaceSourceProject Source(string name, string kind, string key, string location)
        {
            var settings = new projectSettingsDto {
                resultsDataTypes = [new() { dataType = new() { kind = kind, value = "" }, queryParameterKeys = [key] }]
            };
            return new(Guid.NewGuid(), name, true, settings, new WorkspaceTreeNode(WorkspaceEntityKind.Project, name).Editor!, Location: location);
        }
        var matching = Source("Standard tests", "SortableTests", "ChannelCount", "SortableTests / Standard");
        var prefix = Source("smallCC", "SortableTests", "PrefixLibId", "SortableTests / Prefix");
        var models = Source("smallCC", "SorterModelSet", "ChannelCount", "SorterModelSets / Standard / Msce");
        var model = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Module, true, () => null, () => "Msce", () => [matching, prefix, models]);
        model.SetupFunctionName = SetupFunctionNames.evaluationSource; model.ResultsFunctionName = ResultsFunctionNames.sorterEval;
        foreach (var sourceRow in model.SetupDataTypes) sourceRow.SourceOverride!.IsOverridden = true;
        var view = new WorkspaceConfigurationEditor { DataContext = model, ActiveItemKey = "setupOutputs" };
        var window = new Window { Content = view, Width = 620, Height = 900, Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            void Update() { view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); window.UpdateLayout(); }
            ComboBox Picker()
            {
                Update(); var entries = (ItemsControl)view.FindName("SetupDataTypesList");
                var row = model.SetupDataTypes.Single(output => output.DataType.Kind == "SortableTests");
                var presenter = (ContentPresenter)entries.ItemContainerGenerator.ContainerFromItem(row);
                return (ComboBox)entries.ItemTemplate.FindName("SetupSourceProjectInput", presenter);
            }
            var picker = Picker(); picker.IsDropDownOpen = true; Update();
            var popup = (Popup)picker.Template.FindName("PART_Popup", picker); ((FrameworkElement)popup.Child).UpdateLayout();
            Assert.Equal(3, picker.Items.Count);
            var choice = picker.Items.Cast<WorkspaceSourceProjectChoice>().Single(item => item.Id == models.Id);
            var item = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromItem(choice);
            Assert.False(item.IsEnabled); Assert.Contains("exact data type", choice.CompatibilityText);
            Assert.Equal(choice.CompatibilityText, AutomationProperties.GetHelpText(item));
            Assert.Equal(choice.CompatibilityText, item.ToolTip); Assert.True(ToolTipService.GetShowOnDisabled(item));
            Assert.True(((ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(0)).IsEnabled);
            if (Environment.GetEnvironmentVariable("SORTOPIA_SOURCE_PICKER_SNAPSHOT") is { Length: > 0 } path)
            {
                var content = (FrameworkElement)popup.Child;
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen()) dc.DrawRectangle(new VisualBrush(content), null, new Rect(content.RenderSize));
                bitmap.Render(drawing);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(path); encoder.Save(output);
            }
            picker.IsDropDownOpen = false;
            picker.SetCurrentValue(ComboBox.SelectedValueProperty, matching.Id); Update();
            Assert.Equal(matching.Id, model.SetupDataTypes.Single(output => output.DataType.Kind == "SortableTests").SourceProjectId);
            model.SetupFunctionName = SetupFunctionNames.evaluationSource;
            picker = Picker(); picker.IsDropDownOpen = true; Update();
            choice = picker.Items.Cast<WorkspaceSourceProjectChoice>().Single(item => item.Id == prefix.Id);
            item = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromItem(choice);
            Assert.True(item.IsEnabled);
            picker.SetCurrentValue(ComboBox.SelectedValueProperty, prefix.Id); picker.IsDropDownOpen = false; Update();
            Assert.Equal(prefix.Id, model.SetupDataTypes.Single(output => output.DataType.Kind == "SortableTests").SourceProjectId);
            // Both standard and prefixed sources are accepted by the same generic function.
            var selected = model.SetupDataTypes.Single(output => output.DataType.Kind == "SortableTests");
            Assert.Equal(prefix.Id, selected.SourceProjectId); Assert.Empty(selected.Error);
            Assert.Equal(prefix.Id, Picker().SelectedValue);
        }
        finally { window.Close(); }
    }
}
