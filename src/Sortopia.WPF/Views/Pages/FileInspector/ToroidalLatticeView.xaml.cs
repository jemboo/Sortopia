using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class ToroidalLatticeView : UserControl
{
    public ToroidalLatticeView()
    {
        InitializeComponent();
        Unloaded += (_, _) => (DataContext as ToroidalLatticeViewModel)?.Pause();
        IsVisibleChanged += (_, _) => { if (!IsVisible) (DataContext as ToroidalLatticeViewModel)?.Pause(); };
        DataContextChanged += (_, args) => (args.OldValue as ToroidalLatticeViewModel)?.Pause();
    }
}
