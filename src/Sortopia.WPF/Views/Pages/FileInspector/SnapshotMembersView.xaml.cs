using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SnapshotMembersView : UserControl
{
    public SnapshotMembersView()
    {
        InitializeComponent();
        Unloaded += (_, _) => (DataContext as SnapshotMembersViewModel)?.Cancel();
    }
}
