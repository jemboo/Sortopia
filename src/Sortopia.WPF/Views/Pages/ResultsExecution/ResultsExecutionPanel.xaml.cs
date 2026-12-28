using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.ResultsExecution;
using Sortopia.WPF.Views.Shared;
namespace Sortopia.WPF.Views.Pages.ResultsExecution;
public partial class ResultsExecutionPanel : UserControl
{
    private ResultsExecutionPageViewModel? model;
    private bool restoringSort, sortQueued;
    private readonly DataGridTextColumn runNameColumn;
    public ResultsExecutionPanel()
    {
        InitializeComponent();
        var runNameStyle = new Style(typeof(TextBlock));
        runNameStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        runNameStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(WorkItemStatusRow.RunName))));
        runNameColumn = new DataGridTextColumn
        {
            Header = "Run name", Binding = new Binding(nameof(WorkItemStatusRow.RunName)),
            ElementStyle = runNameStyle, Width = 130, MinWidth = 85
        };
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        ((INotifyCollectionChanged)RunParametersGrid.Items.SortDescriptions).CollectionChanged += RememberSort;
        // Setup columns can change independently of the results parameters.
        RunParametersGrid.Columns.CollectionChanged += (_, change) =>
        {
            if (change.NewItems is not null)
                foreach (DataGridColumn column in change.NewItems) ApplyVisibility(column);
        };
    }
    private void Detach()
    {
        ColumnMenu.IsOpen = false;
        if (model is null) return;
        model.PropertyChanged -= Changed;
        model.RowsInspected -= RefreshInspectedOrder;
        model.ColumnSettings.Changed -= RefreshVisibility;
        model.StopSnapshotMonitoring();
        model = null;
    }
    private void Attach()
    {
        Detach();
        model = DataContext as ResultsExecutionPageViewModel;
        if (model is not null)
        {
            model.PropertyChanged += Changed;
            model.RowsInspected += RefreshInspectedOrder;
            model.ColumnSettings.Changed += RefreshVisibility;
        }
        if (IsLoaded) model?.StartSnapshotMonitoring(action => Dispatcher.BeginInvoke(action));
        UpdateColumns();
        QueueSortRestore();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ResultsExecutionPageViewModel.ParameterColumns) or "" or null) UpdateColumns();
        if (e.PropertyName == nameof(ResultsExecutionPageViewModel.SelectedRun)) UpdateRunNameColumn();
        if (e.PropertyName == nameof(ResultsExecutionPageViewModel.ShowVaryingParametersOnly)
            || (e.PropertyName == nameof(ResultsExecutionPageViewModel.Rows) && model?.ShowVaryingParametersOnly == true))
            RefreshVisibility();
        if (e.PropertyName is nameof(ResultsExecutionPageViewModel.Rows) or nameof(ResultsExecutionPageViewModel.ParameterColumns) or "" or null)
            QueueSortRestore();
    }
    private void UpdateRunNameColumn()
    {
        var columns = RunParametersGrid.Columns;
        var show = model?.SelectedRun is { Id: null };
        if (show && !columns.Contains(runNameColumn)) columns.Insert(3, runNameColumn);
        else if (!show) columns.Remove(runNameColumn);
        // Setup query columns follow the file metadata, including the optional run name.
        SetupQueryColumns.SetInsertIndex(RunParametersGrid, show ? 7 : 6);
    }
    private void RememberSort(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // WPF clears the sort as it disconnects ItemsSource or rebuilds columns.
        if (restoringSort || e.NewItems is null || model is null || !ReferenceEquals(RunParametersGrid.ItemsSource, model.Rows)) return;
        var grid = RunParametersGrid;
        model.SortOrder = (from sort in grid.Items.SortDescriptions
                           join column in grid.Columns on sort.PropertyName equals column.SortMemberPath
                           select (Id(column), sort.Direction)).ToArray();
    }
    private void RefreshInspectedOrder()
    {
        // Rows first appear as "Checking". Re-sort once after the batch, not on every file.
        if (RunParametersGrid.Items.SortDescriptions.Any(sort => sort.PropertyName is
            nameof(WorkItemStatusRow.Status) or nameof(WorkItemStatusRow.CompletedGenerations) or nameof(WorkItemStatusRow.OutputSummary)))
            QueueSortRestore();
    }
    private void QueueSortRestore()
    {
        // Wait until both the setup bindings and the results cells have their new indices.
        if (sortQueued || model is null || model.SortOrder.Length == 0) return;
        sortQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            sortQueued = false;
            var grid = RunParametersGrid;
            if (model is null || model.Rows.Count == 0 || !ReferenceEquals(grid.ItemsSource, model.Rows)) return;
            restoringSort = true;
            try
            {
                using var refresh = grid.Items.DeferRefresh();
                grid.Items.SortDescriptions.Clear();
                foreach (var column in grid.Columns) column.SortDirection = null;
                foreach (var (id, direction) in model.SortOrder)
                {
                    var column = grid.Columns.FirstOrDefault(c => Id(c) == id);
                    if (column is null) continue;
                    grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, direction));
                    column.SortDirection = direction;
                }
            }
            finally { restoringSort = false; }
        });
    }
    private sealed class ParameterColumn : DataGridTextColumn { }
    private static ExecutionColumnId Id(DataGridColumn column) => column switch
    {
        SetupQueryColumns.QueryColumn setup => setup.Key.ColumnId,
        ParameterColumn => ExecutionColumnId.Parameter((string)column.Header),
        _ => ExecutionColumnId.File((string)column.Header)
    };
    private void ApplyVisibility(DataGridColumn column)
    {
        var id = Id(column);
        column.Visibility = model is null || (model.IncludesColumn(id) && model.ColumnSettings.IsVisible(id))
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshVisibility()
    {
        foreach (var column in RunParametersGrid.Columns) ApplyVisibility(column);
        foreach (var item in ColumnMenu.Items.OfType<MenuItem>())
            if (item.Tag is ExecutionColumnId id) item.IsChecked = model!.ColumnSettings.IsVisible(id);
    }
    private void OpenColumns(object sender, RoutedEventArgs e)
    {
        ColumnMenu.PlacementTarget = ColumnsButton;
        ColumnMenu.IsOpen = true;
    }
    private void PopulateColumns(object sender, RoutedEventArgs e)
    {
        ColumnMenu.Items.Clear();
        if (model is null) return;
        var settings = model.ColumnSettings;
        var columns = RunParametersGrid.Columns.Where(column => model.IncludesColumn(Id(column))).OrderBy(column => column.DisplayIndex).ToArray();
        var all = new MenuItem { Header = model.ShowVaryingParametersOnly ? "Show all matching columns" : "Show all columns", StaysOpenOnClick = true };
        all.Click += (_, _) => settings.SetVisible(columns.Select(Id), true);
        ColumnMenu.Items.Add(all);
        var parameters = columns.Where(c => c is ParameterColumn or SetupQueryColumns.QueryColumn).ToArray();
        var hide = new MenuItem { Header = model.ShowVaryingParametersOnly ? "Hide varying parameters" : "Hide setup and run parameters",
            IsEnabled = parameters.Length > 0, StaysOpenOnClick = true };
        hide.Click += (_, _) => settings.SetVisible(parameters.Select(Id), false);
        ColumnMenu.Items.Add(hide);
        foreach (var group in columns.GroupBy(column => Id(column).Group))
        {
            ColumnMenu.Items.Add(new Separator());
            foreach (var column in group)
            {
                var id = Id(column);
                var item = new MenuItem { Header = column.Header, Tag = id, IsCheckable = true,
                    IsChecked = settings.IsVisible(id), StaysOpenOnClick = true };
                item.Click += (_, _) => settings.SetVisible([id], item.IsChecked);
                ColumnMenu.Items.Add(item);
            }
        }
    }
    private void UpdateColumns()
    {
        RunParametersGrid.Columns.Clear();
        RunParametersGrid.Columns.Add(new DataGridTemplateColumn { Header = "Details", CellTemplate = (DataTemplate)FindResource("ExecutionExpander"), Width = 64,
            CanUserSort = false, CanUserResize = false, CanUserReorder = false });
        RunParametersGrid.Columns.Add(new DataGridTemplateColumn { Header = "Run", CellTemplate = (DataTemplate)FindResource("ExecutionCheck"), Width = 50,
            SortMemberPath = nameof(WorkItemStatusRow.IsSelected) });
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "File name", Binding = new Binding("FileName"), Width = 325, MinWidth = 180 });
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding("Status"), Width = 90 });
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "Generations", Binding = new Binding("GenerationsText"), SortMemberPath = "CompletedGenerations",
            Width = 135 });
        var elapsedStyle = new Style(typeof(TextBlock));
        elapsedStyle.Setters.Add(new Setter(ToolTipProperty, "Accumulated execution time (hours:minutes:seconds), including resumed runs. Excludes queueing and preparation. A dash means no timing was recorded."));
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "Time elapsed", Binding = new Binding(nameof(WorkItemStatusRow.ElapsedTimeText)),
            SortMemberPath = nameof(WorkItemStatusRow.ElapsedTime), Width = 115, ElementStyle = elapsedStyle });
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "Outputs", Binding = new Binding("OutputSummary"), Width = 100 });
        RunParametersGrid.Columns.Add(new DataGridTextColumn { Header = "Executor", Binding = new Binding("FunctionName"), Width = 230 });
        UpdateRunNameColumn();
        SetupQueryColumns.Refresh(RunParametersGrid);
        if (model is null) return;
        for (var i = 0; i < model.ParameterColumns.Length; i++)
        {
            var display = new Style(typeof(TextBlock));
            display.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            display.Setters.Add(new Setter(ToolTipProperty, new Binding($"Cells[{i}]")));
            RunParametersGrid.Columns.Add(new ParameterColumn {
                Header = model.ParameterColumns[i], Binding = new Binding($"Cells[{i}]") { Mode = BindingMode.OneWay },
                ElementStyle = display, Width = 150, MinWidth = 90
            });
        }
    }
}
