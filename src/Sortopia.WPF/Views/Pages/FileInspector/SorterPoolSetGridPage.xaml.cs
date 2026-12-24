using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SorterPoolSetGridPage : UserControl
{
    private readonly Border[] panes;
    private FileInspectorPageViewModel? model;
    private Key? generationSeekKey;
    public SorterPoolSetGridPage()
    {
        InitializeComponent();
        panes = [HeatMapPane, HistogramPane, HeatMapLowerPane, HistogramLowerPane];
        selectedPane = HeatMapPane;
        foreach (var pane in panes)
        {
            pane.AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnPaneMouseDown), handledEventsToo: true);
            pane.AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnPaneFocused), handledEventsToo: true);
        }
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
        Loaded += (_, _) =>
        {
            Attach();
            if (!IsKeyboardFocusWithin && Window.GetWindow(this)?.IsActive == true) HeatMapPane.Focus();
        };
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { Detach(); if (IsLoaded) Attach(); };
    }
    private static void OnPaneMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // Keep focus on child controls when possible and prevent the outer ScrollViewer taking it.
        var pane = (Border)sender;
        if (!pane.IsKeyboardFocusWithin) pane.Focus();
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key != Key.F6 || e.KeyboardDevice.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift))
            return;

        int current = Array.FindIndex(panes, pane => pane.IsKeyboardFocusWithin);
        bool reverse = e.KeyboardDevice.Modifiers == ModifierKeys.Shift;
        if (current < 0 && reverse) current = 0;
        int next = (current + (reverse ? -1 : 1) + panes.Length) % panes.Length;
        e.Handled = panes[next].Focus();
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
        if (model is not null)
        {
            model.PropertyChanged += OnMovieSourceChanged;
            model.GridPlaybackFrameReady += CaptureSelectedPane;
        }
        UpdateMovieButtons();
        if (model?.PaneLayout is { } layout)
        {
            static GridLength Star(double weight) => new(weight, GridUnitType.Star);
            HeatMapColumn.Width = Star(layout.Columns.Left);
            HistogramColumn.Width = Star(layout.Columns.Right);
            HeatMapRow.Height = Star(layout.HeatMap.Top);
            PoolNetworksRow.Height = Star(layout.HeatMap.Bottom);
            HistogramRow.Height = Star(layout.Histogram.Top);
            BinNetworksRow.Height = Star(layout.Histogram.Bottom);
        }
        UpdateGenerationSeek();
        model?.StartHistoryMonitoring(action => Dispatcher.BeginInvoke(action));
    }
    private void Detach()
    {
        generationSeekKey = null;
        if (model is null) return;
        model.PropertyChanged -= OnMovieSourceChanged;
        model.GridPlaybackFrameReady -= CaptureSelectedPane;
        if (recording is not null) _ = StopRecordingAsync();
        model.PendingGridCapture = Task.CompletedTask;
        // Keep the splitter's star weights even when a small window temporarily clamps a pane.
        model.PaneLayout = new(
            (HeatMapColumn.Width.Value, HistogramColumn.Width.Value),
            (HeatMapRow.Height.Value, PoolNetworksRow.Height.Value),
            (HistogramRow.Height.Value, BinNetworksRow.Height.Value));
        model.StopHistoryMonitoring(stopGridLoading: !model.IsPoolAnalysis);
        model = null;
    }
}
