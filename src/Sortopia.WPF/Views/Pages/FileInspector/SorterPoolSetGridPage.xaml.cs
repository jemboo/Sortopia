using System.Windows.Controls;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SorterPoolSetGridPage : UserControl
{
    private FileInspectorPageViewModel? model;
    private Key? generationSeekKey;
    public SorterPoolSetGridPage()
    {
        InitializeComponent();
        SharedGenerationSlider.IsMouseCaptureWithinChanged += (_, _) => UpdateGenerationSeek();
        SharedGenerationSlider.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            {
                generationSeekKey = args.Key;
                UpdateGenerationSeek();
            }
        };
        SharedGenerationSlider.PreviewKeyUp += (_, args) =>
        {
            if (args.Key == generationSeekKey) EndKeyboardSeek();
        };
        SharedGenerationSlider.LostKeyboardFocus += (_, _) => EndKeyboardSeek();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { Detach(); if (IsLoaded) Attach(); };
    }
    private void UpdateGenerationSeek() =>
        model?.SetGridGenerationSeeking(SharedGenerationSlider.IsMouseCaptureWithin || generationSeekKey.HasValue);

    private void EndKeyboardSeek()
    {
        generationSeekKey = null;
        UpdateGenerationSeek();
    }
    private void Attach()
    {
        model = DataContext as FileInspectorPageViewModel;
        UpdateGenerationSeek();
        model?.StartHistoryMonitoring(action => Dispatcher.BeginInvoke(action));
    }
    private void Detach()
    {
        model?.StopHistoryMonitoring();
        model = null;
        generationSeekKey = null;
    }
}
