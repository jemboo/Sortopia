using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sortopia.Functions;
using Sortopia.Workspaces;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed class ToroidalModeEditorRenderingTests
{
    [Fact]
    public void Mode_picker_switches_case_controls_and_numeric_edits_keep_their_values()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Window? window = null;
            try
            {
                var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Toroidal", family: hierarchyKind.Branch);
                var model = module.Editor!;
                model.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
                model.AddRequiredResultsDefaultsCommand.Execute(null);
                var view = new WorkspaceConfigurationEditor { DataContext = model, ActiveItemKey = "resultsDefaults" };
                window = new Window { Content = view, Width = 900, Height = 700, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                void Layout() { view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); view.UpdateLayout(); }
                Layout();
                var rows = (ItemsControl)view.FindName("ResultsParameterDefaultsList");
                WorkspaceParameterValueEditor Input(string key)
                {
                    var row = rows.Items.Cast<WorkspaceParameterBinding>().Single(row => row.Key == key);
                    var container = (ContentPresenter)rows.ItemContainerGenerator.ContainerFromItem(row);
                    return (WorkspaceParameterValueEditor)rows.ItemTemplate.FindName("DefaultValueEditor", container);
                }
                foreach (var (mode, key) in new[] { ("Scan", "DwellTime"), ("Diffuse", "GridDiffusionSeed"), ("Standard", "MigrationInterval"), ("Scan", "DwellTime") })
                {
                    ((ComboBox)Input("ToroidalMode").FindName("ChoiceValueInput")).SelectedItem = mode;
                    Layout();
                    Assert.Equal(mode, model.ResultsParameterDefaults.Single(row => row.Key == "ToroidalMode").Value.Text);
                    Assert.Equal("ToroidalMode", ((WorkspaceParameterBinding)rows.Items[0]).Key);
                    Assert.All(rows.Items.Cast<WorkspaceParameterBinding>().Where(row => row.ToroidalCaseLabel.Length > 0),
                        row => Assert.Equal(mode + " settings", row.ToroidalCaseLabel));
                    var input = (TextBox)Input(key).FindName("TypedValueInput");
                    Assert.True(input.IsVisible); Assert.True(input.IsEnabled);
                    input.Text = "7";
                    Layout();
                    Assert.Equal("7", model.ResultsParameterDefaults.Single(row => row.Key == key).Value.Text);
                    Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.IsVisible && text.Text == mode + " settings");
                }
                Assert.Equal("7", model.ResultsParameterDefaults.Single(row => row.Key == "GridDiffusionSeed").Value.Text);
            }
            catch (Exception error) { failure = error; }
            finally { window?.Close(); Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
