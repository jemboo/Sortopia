using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SorterPoolSetGridPage : UserControl
{
    private FileInspectorPageViewModel? model;
    public SorterPoolSetGridPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { Detach(); if (IsLoaded) Attach(); };
    }
    private void Attach()
    {
        model = DataContext as FileInspectorPageViewModel;
        model?.StartHistoryMonitoring(action => Dispatcher.BeginInvoke(action));
    }
    private void Detach()
    {
        model?.StopHistoryMonitoring();
        model = null;
    }
}
