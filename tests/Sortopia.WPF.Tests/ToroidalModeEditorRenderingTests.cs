using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sortopia.Core.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed class ToroidalModeEditorRenderingTests
{
    [Theory]
    [InlineData("Standard(migrationInterval=0, migrationCount=3)", "Standard", "MigrationIntervalInput", "0")]
    [InlineData("Standard(migrationInterval=37, migrationCount=3)", "Standard", "MigrationIntervalInput", "37")]
    [InlineData("Scan(dwellTime=17)", "Scan", "DwellTimeInput", "17")]
    [InlineData("Diffuse(gridDiffusionSeed=29)", "Diffuse", "GridDiffusionSeedInput", "29")]
    public void Saved_case_fields_open_inside_one_parameter_and_switches_keep_every_value(string text, string mode, string inputName, string expected)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Window? window = null;
            try
            {
                var model = ToroidalModeTests.Project(text).Editor!;
                var before = MessagePackSetup.serialize(model.ToLocalSettings());
                var view = new WorkspaceConfigurationEditor { DataContext = model, ActiveItemKey = "resultsDefaults" };
                window = new Window { Content = view, Width = 900, Height = 700, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                void Layout() { view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); view.UpdateLayout(); }
                Layout();
                var rows = (ItemsControl)view.FindName("ResultsParameterDefaultsList");
                Assert.Single(rows.Items.Cast<WorkspaceParameterBinding>());
                var nested = Descendants(view).OfType<WorkspaceToroidalModeValueEditor>().Single();
                var selector = (ComboBox)nested.FindName("ModeInput");
                Assert.Equal(mode, selector.SelectedItem);
                var savedInput = (TextBox)nested.FindName(inputName);
                Assert.True(savedInput.IsVisible); Assert.True(savedInput.IsEnabled); Assert.Equal(expected, savedInput.Text);
                Assert.Equal(before, MessagePackSetup.serialize(model.ToLocalSettings()));
                if (mode == "Standard")
                {
                    var count = (TextBox)nested.FindName("MigrationCountInput");
                    Assert.Equal(expected != "0", count.IsEnabled);
                    savedInput.Text = "0"; Layout();
                    Assert.False(count.IsEnabled);
                    Assert.Equal("3", count.Text);
                    savedInput.Text = "5"; Layout();
                    Assert.True(count.IsEnabled);
                    Assert.Equal("3", count.Text);
                }
                foreach (var (choice, name) in new[] { ("Standard", "MigrationIntervalInput"), ("Scan", "DwellTimeInput"), ("Diffuse", "GridDiffusionSeedInput") })
                {
                    selector.SelectedItem = choice; Layout();
                    var input = (TextBox)nested.FindName(name);
                    Assert.True(input.IsVisible); input.Text = "31"; Layout();
                    Assert.Single(rows.Items.Cast<WorkspaceParameterBinding>());
                }
                foreach (var (choice, name) in new[] { ("Standard", "MigrationIntervalInput"), ("Scan", "DwellTimeInput"), ("Diffuse", "GridDiffusionSeedInput") })
                {
                    selector.SelectedItem = choice; Layout();
                    Assert.Equal("31", ((TextBox)nested.FindName(name)).Text);
                }
                Assert.All(rows.Items.Cast<WorkspaceParameterBinding>(), row => Assert.Equal("ToroidalMode", row.Key));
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
