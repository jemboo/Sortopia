using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public partial class PoolAnalysisPage : UserControl
{
    public PoolAnalysisPage()
    {
        InitializeComponent();
        _ = new HistogramBinToolTip(MutantHistogram, MutantViewport);
    }

    internal Action<DataObject> WriteClipboard { get; set; } = data => Clipboard.SetDataObject(data, true);

    private void CopyParentsClicked(object sender, RoutedEventArgs e)
    {
        if (ParentTable.Items.Count == 0) return;
        CopyToClipboard(ParentTableClipboard.Create(ParentTable), $"Copied {ParentTable.Items.Count:N0} rows");
    }

    private void CopyBestMutantClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridCell { DataContext: ParentMutationRow row } ||
            row.BestMutant is not { Length: > 0 } sequence) return;
        var data = new DataObject();
        data.SetText(sequence);
        CopyToClipboard(data, $"Copied best mutant for {row.ShortId}");
    }

    private void CopyToClipboard(DataObject data, string confirmation)
    {
        try
        {
            WriteClipboard(data);
            CopyParentsStatus.Text = confirmation;
        }
        catch (ExternalException)
        {
            CopyParentsStatus.Text = "Clipboard unavailable. Try again.";
        }
    }

    private void OnParentRowsUpdated(object sender, DataTransferEventArgs e)
    {
        if (e.Property != ItemsControl.ItemsSourceProperty) return;
        CopyParentsStatus.Text = "";
        if (ParentTable.Items.SortDescriptions.Count == 0)
            DistinctSuccessfulColumn.SortDirection = ListSortDirection.Descending;
    }
}
