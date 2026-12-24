using System.Windows;
using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class ToroidalLatticeView : UserControl
{
    public static readonly DependencyProperty RegionActionProperty = DependencyProperty.Register(
        nameof(RegionAction), typeof(UIElement), typeof(ToroidalLatticeView));
    public UIElement? RegionAction { get => (UIElement?)GetValue(RegionActionProperty); set => SetValue(RegionActionProperty, value); }
    public static readonly DependencyProperty ShowDetailsProperty = DependencyProperty.Register(
        nameof(ShowDetails), typeof(bool), typeof(ToroidalLatticeView), new PropertyMetadata(true));
    public bool ShowDetails { get => (bool)GetValue(ShowDetailsProperty); set => SetValue(ShowDetailsProperty, value); }
    public static readonly DependencyProperty ShowPlaybackControlsProperty = DependencyProperty.Register(
        nameof(ShowPlaybackControls), typeof(bool), typeof(ToroidalLatticeView), new PropertyMetadata(true));
    public bool ShowPlaybackControls
    {
        get => (bool)GetValue(ShowPlaybackControlsProperty);
        set => SetValue(ShowPlaybackControlsProperty, value);
    }
    public ToroidalLatticeView()
    {
        InitializeComponent();
        Unloaded += (_, _) => (DataContext as ToroidalLatticeViewModel)?.Pause();
        IsVisibleChanged += (_, _) => { if (!IsVisible) (DataContext as ToroidalLatticeViewModel)?.Pause(); };
        DataContextChanged += (_, args) => (args.OldValue as ToroidalLatticeViewModel)?.Pause();
    }
}
