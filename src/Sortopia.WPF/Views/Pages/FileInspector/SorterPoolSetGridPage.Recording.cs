using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SorterPoolSetGridPage
{
    private Border selectedPane;
    private GridMovie? recording;
    private bool finishing;
    private Task movieSave = Task.CompletedTask;
    private bool starting, capturing;
    internal string? MovieDirectory { get; private set; }

    private void OnPaneFocused(object sender, KeyboardFocusChangedEventArgs args)
    {
        if (sender == selectedPane) return;
        selectedPane.ClearValue(Border.BorderBrushProperty);
        selectedPane = (Border)sender;
        if (recording is not null && !finishing)
            selectedPane.SetResourceReference(Border.BorderBrushProperty, "Workspace.Focus");
    }

    private void OnMovieSourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(FileInspectorPageViewModel.GridPlayback)) UpdateMovieButtons();
    }

    private void UpdateMovieButtons()
    {
        bool ready = model?.GridGeneration is not null && model.GridFile is not null;
        RecordMovieButton.IsEnabled = !starting && !finishing && (recording is not null || ready);
        RecordMovieButton.Content = finishing ? "Saving…" : recording is null ? "Record…" : "Stop";
        RecordMovieButton.ToolTip = recording is null
            ? "Choose a destination, then use Play to record generations or Snapshot to add one frame."
            : "Finish the movie from the saved snapshots.";
        TakeSnapshotButton.IsEnabled = ready && recording is not null && !capturing && !finishing;
    }

    private async void OnRecordMovie(object sender, RoutedEventArgs args)
    {
        if (recording is not null)
        {
            await StopRecordingAsync();
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Choose the parent folder for this run’s movie and snapshots" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { await StartRecordingAsync(dialog.FolderName); }
        catch (Exception error) { ShowMovieStatus($"Cannot start recording. {error.GetBaseException().Message}"); }
    }

    internal async Task StartRecordingAsync(string folder)
    {
        if (model?.GridFile is not { } file || model.GridGeneration is null || recording is not null || starting || finishing)
            throw new InvalidOperationException("Open a saved generation before starting a recording.");
        starting = true;
        UpdateMovieButtons();
        try
        {
            var name = await Task.Run(file.MovieFolderName);
            if (model?.GridFile?.FullPath != file.FullPath) return;
            recording = new GridMovie(folder, name);
            MovieDirectory = recording.Folder;
            MovieFolder.Inlines.Clear();
            MovieFolder.Inlines.Add("Open folder");
            selectedPane.SetResourceReference(Border.BorderBrushProperty, "Workspace.Focus");
            ShowMovieStatus("Ready · Play to record generations or Snapshot for one frame");
        }
        finally { starting = false; UpdateMovieButtons(); }
    }

    private void OnTakeSnapshot(object sender, RoutedEventArgs args) => CaptureSelectedPane();

    private void CaptureSelectedPane()
    {
        if (recording is null || capturing || finishing || model?.GridGeneration is not int generation) return;
        var (name, network) = selectedPane == HeatMapPane ? ("grid", null)
            : selectedPane == HistogramPane ? ("histogram", null)
            : selectedPane == HeatMapLowerPane ? ("pool", model.GridPoolNetworks)
            : ("bin", model.GridBinNetworks);
        model.PendingGridCapture = CaptureMovieFrameAsync(recording, model, selectedPane, generation, name, network);
    }

    private async Task CaptureMovieFrameAsync(GridMovie movie, FileInspectorPageViewModel source, Border pane, int generation,
        string name, GridNetworkPaneViewModel? network)
    {
        capturing = true;
        UpdateMovieButtons();
        try
        {
            var summary = source.GridHeader;
            var duration = source.Lattice?.PlaybackInterval ?? SorterBinMovieViewModel.PlaybackInterval;
            if (network is not null)
            {
                await source.PendingGridSnapshot;
                await network.PendingPreview;
            }
            // Let WPF apply both adjusted legends and render the new colors before
            // capturing. PendingGridCapture holds the playback clock until the PNG is saved.
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (movie != recording || model != source) return;
            if (source.GridGeneration != generation)
            {
                ShowMovieStatus("Generation changed while loading. Click Snapshot again.");
                return;
            }
            pane.UpdateLayout();
            await movie.CaptureAsync(pane, name, generation, summary, duration);
            ShowMovieStatus($"Saved {movie.Count:N0} · Generation {generation:N0}");
        }
        catch (Exception error)
        {
            if (recording != movie) return;
            recording = null;
            selectedPane.ClearValue(Border.BorderBrushProperty);
            ShowMovieStatus($"Recording stopped. {error.GetBaseException().Message}");
        }
        finally { capturing = false; UpdateMovieButtons(); }
    }

    internal Task StopRecordingAsync() =>
        recording is null || finishing ? movieSave : movieSave = FinishRecordingAsync(recording);

    private async Task FinishRecordingAsync(GridMovie movie)
    {
        finishing = true;
        UpdateMovieButtons();
        ShowMovieStatus("Saving MP4…");
        try
        {
            if (model is not null) await model.PendingGridCapture;
            if (recording != movie) return;
            if (movie.Count == 0)
            {
                ShowMovieStatus("No snapshots taken. No movie saved.");
                return;
            }
            selectedPane.ClearValue(Border.BorderBrushProperty);
            await movie.EncodeAsync();
            ShowMovieStatus($"Saved MP4 · {movie.Count:N0} PNGs");
        }
        catch (Exception error)
        {
            ShowMovieStatus($"MP4 unavailable. Saved PNGs retained. {error.GetBaseException().Message}");
        }
        finally
        {
            recording = null;
            finishing = false;
            selectedPane.ClearValue(Border.BorderBrushProperty);
            UpdateMovieButtons();
        }
    }

    private void ShowMovieStatus(string message)
    {
        MovieMessage.Text = MovieDirectory is null ? message : message + "  ·  ";
        MovieStatus.ToolTip = MovieDirectory is null ? message : $"{message}\n{MovieDirectory}";
    }

    private void OnOpenMovieFolder(object sender, RoutedEventArgs args)
    {
        if (MovieDirectory is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { MovieDirectory } }); }
        catch (Exception error) { ShowMovieStatus($"Cannot open folder. {error.GetBaseException().Message}"); }
    }
}
