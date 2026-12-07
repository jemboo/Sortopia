using System.Windows;
using System.Windows.Controls;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class GridNetworkPane : UserControl
{
    public static readonly DependencyProperty ShowEmptyStatusProperty = DependencyProperty.Register(
        nameof(ShowEmptyStatus), typeof(bool), typeof(GridNetworkPane), new PropertyMetadata(false));
    public bool ShowEmptyStatus { get => (bool)GetValue(ShowEmptyStatusProperty); set => SetValue(ShowEmptyStatusProperty, value); }
    public GridNetworkPane() => InitializeComponent();
}
