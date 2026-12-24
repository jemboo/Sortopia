using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class PoolAnalysisPage : UserControl
{
    public PoolAnalysisPage() => InitializeComponent();

    internal Action<DataObject> WriteClipboard { get; set; } = data => Clipboard.SetDataObject(data, true);

    private void CopyParentsClicked(object sender, RoutedEventArgs e)
    {
        if (ParentTable.Items.Count == 0) return;
        var data = ParentTableClipboard.Create(ParentTable);
        try
        {
            WriteClipboard(data);
            CopyParentsStatus.Text = $"Copied {ParentTable.Items.Count:N0} rows";
        }
        catch (ExternalException)
        {
            CopyParentsStatus.Text = "Clipboard unavailable. Try again.";
        }
    }

    private void OnParentRowsUpdated(object sender, DataTransferEventArgs e)
    {
        if (e.Property != ItemsControl.ItemsSourceProperty || DataContext is not PoolAnalysisPageViewModel model) return;
        CopyParentsStatus.Text = "";
        // With the filter on these two counts duplicate the successful columns.
        AllDistinctColumn.Visibility = AllNovelColumn.Visibility = model.SuccessfulOnly ? Visibility.Collapsed : Visibility.Visible;
        if (ParentTable.Items.SortDescriptions.Count == 0)
            DistinctSuccessfulColumn.SortDirection = ListSortDirection.Descending;
    }
}
