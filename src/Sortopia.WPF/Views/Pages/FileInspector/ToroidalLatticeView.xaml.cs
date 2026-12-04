using System.Windows.Controls;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class ToroidalLatticeView : UserControl
{
    public ToroidalLatticeView() => InitializeComponent();
    private void InspectArrival(object sender, MouseButtonEventArgs args) => Inspect();
    private void ArrivalKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) { Inspect(); args.Handled = true; }
    }
    private void Inspect()
    {
        if (DataContext is ToroidalLatticeViewModel model && ArrivalsGrid.SelectedItem is LatticeArrival arrival)
            model.InspectArrivalCommand.Execute(arrival);
    }
}
