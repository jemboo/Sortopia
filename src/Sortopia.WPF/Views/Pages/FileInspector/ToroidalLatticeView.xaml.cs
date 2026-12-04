using System.Windows.Controls;
using System.Windows.Input;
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
    private void InspectTransfer(object sender, MouseButtonEventArgs args) => Inspect();
    private void TransferKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) { Inspect(); args.Handled = true; }
    }
    private void Inspect()
    {
        if (DataContext is ToroidalLatticeViewModel model && TransfersGrid.SelectedItem is LatticeTransfer transfer)
            model.InspectTransferCommand.Execute(transfer);
    }
}
