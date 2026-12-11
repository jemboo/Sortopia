using System.Windows;
using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.Workspace;

namespace Sortopia.WPF.Views.Pages.Workspace;

public partial class WorkspacePoolSnapshotEditor : UserControl
{
    public WorkspacePoolSnapshotEditor()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadSourceAsync();
        IsVisibleChanged += async (_, _) => await LoadSourceAsync();
        DataContextChanged += async (_, _) => await LoadSourceAsync();
    }
    private Task LoadSourceAsync() => IsVisible && DataContext is WorkspacePoolSnapshotSource source
        ? source.LoadAsync() : Task.CompletedTask;
}
