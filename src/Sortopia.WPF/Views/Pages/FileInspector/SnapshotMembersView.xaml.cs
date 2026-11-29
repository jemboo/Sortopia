using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class SnapshotMembersView : UserControl
{
    private SnapshotViewerSettings dividerSettings = null!;
    private SnapshotViewerLayout layout = SnapshotViewerLayout.Default;
    private SnapshotMembersViewModel? model;

    internal SnapshotViewerSettings DividerSettings
    {
        get => dividerSettings;
        set
        {
            DetachSnapshot();
            dividerSettings = value;
            layout = dividerSettings.Load();
            OverviewRow.Height = new GridLength(layout.OverviewHeight);
            MemberListColumn.Width = new GridLength(layout.MemberWidthFraction, GridUnitType.Star);
            MemberPlotColumn.Width = new GridLength(1 - layout.MemberWidthFraction, GridUnitType.Star);
            AttachSnapshot();
        }
    }

    public SnapshotMembersView()
    {
        InitializeComponent();
        DividerSettings = new SnapshotViewerSettings();
        SizeChanged += SnapshotLayout_SizeChanged;
        DataContextChanged += (_, _) => AttachSnapshot();
        Loaded += (_, _) => AttachSnapshot();
        Unloaded += (_, _) => { model?.Cancel(); DetachSnapshot(); };
    }

    private void DetachSnapshot()
    {
        if (model is not null) model.PropertyChanged -= OnSnapshotChanged;
        model = null;
    }

    private void AttachSnapshot()
    {
        var current = DataContext as SnapshotMembersViewModel;
        if (ReferenceEquals(model, current)) return;
        DetachSnapshot();
        model = current;
        if (model is null) return;
        model.Zoom = layout.NetworkZoom;
        model.PropertyChanged += OnSnapshotChanged;
    }

    private void OnSnapshotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SnapshotMembersViewModel.Zoom) || model is null) return;
        layout = layout with { NetworkZoom = model.Zoom };
        SaveLayout();
    }

    private void SnapshotLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep a remembered height usable in a smaller window without changing the preference.
        var availableHeight = ActualHeight - SnapshotLayout.TranslatePoint(new Point(), this).Y;
        OverviewRow.MaxHeight = Math.Max(OverviewRow.MinHeight,
            availableHeight - SnapshotLayout.RowDefinitions[1].ActualHeight - NetworkRow.MinHeight);
    }

    private void Divider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!e.Canceled) SaveDividerPositions();
    }

    private void Divider_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) SaveDividerPositions();
    }

    private void SaveDividerPositions()
    {
        // Use the star weights, so resizing the window preserves the chosen width ratio.
        var fraction = MemberListColumn.Width.Value / (MemberListColumn.Width.Value + MemberPlotColumn.Width.Value);
        layout = layout with { OverviewHeight = OverviewRow.Height.Value, MemberWidthFraction = fraction };
        SaveLayout();
    }

    private void SaveLayout()
    {
        try { dividerSettings.Save(layout); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save snapshot viewer layout: {error.Message}");
        }
    }
}
