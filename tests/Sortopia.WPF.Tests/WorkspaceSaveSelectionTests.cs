using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

[Collection("Workspace editor rendering")]
public sealed class WorkspaceSaveSelectionTests
{
    [Theory]
    [InlineData(WorkspaceEntityKind.Workspace)]
    [InlineData(WorkspaceEntityKind.Module)]
    [InlineData(WorkspaceEntityKind.Project)]
    [InlineData(WorkspaceEntityKind.Run)]
    public void Saving_keeps_the_selected_tree_item_and_branch_expansion_after_a_rename(WorkspaceEntityKind kind)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                var folder = Directory.CreateTempSubdirectory("Sortopia-save-selection-");
                Window? window = null;
                try
                {
                    var model = WorkspaceRunExecutionTests.Create(folder.FullName, false);
                    var root = model.Roots[0];
                    var collapsed = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Collapsed") { IsExpanded = false };
                    collapsed.Children.Add(new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Nested"));
                    root.Children.Add(collapsed);
                    var selected = root.DescendantsAndSelf().First(node => node.Kind == kind);
                    model.Selected = selected;
                    model.SelectConfigurationItem("name");
                    var view = new WorkspacePage { DataContext = model };
                    window = new Window { Content = view, Width = 1100, Height = 750, Left = -20000, Top = -20000,
                        ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                    window.Show();
                    var tree = (TreeView)view.FindName("WorkspaceTree");
                    void Draw()
                    {
                        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        view.UpdateLayout();
                    }
                    Draw();
                    Assert.Same(selected, tree.SelectedItem);

                    // Exercise both creation and saving an existing workspace after a rename.
                    for (var save = 0; save < 2; save++)
                    {
                        var previous = model.Selected!;
                        if (save > 0) previous.Name = "Renamed";
                        var expansion = model.Roots[0].DescendantsAndSelf().ToDictionary(node => node.Id, node => node.IsExpanded);
                        await model.SaveWorkspaceAsync();
                        Draw();

                        Assert.Empty(model.OperationError);
                        Assert.False(model.HasUnsavedChanges);
                        Assert.NotSame(previous, model.Selected);
                        Assert.Equal(selected.Id, model.Selected!.Id);
                        Assert.Same(model.Selected, tree.SelectedItem);
                        Assert.True(model.Selected.IsSelected);
                        Assert.Equal("name", model.ActiveItemKey);
                        var nodes = model.Roots[0].DescendantsAndSelf().ToArray();
                        Assert.Same(model.Selected, Assert.Single(nodes, node => node.IsSelected));
                        Assert.All(nodes, node => Assert.Equal(expansion[node.Id], node.IsExpanded));
                        if (save > 0) Assert.Equal("Renamed", model.Selected.Name);
                    }
                }
                catch (Exception exception) { failure = exception; }
                finally { window?.Close(); dispatcher.InvokeShutdown(); folder.Delete(true); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
