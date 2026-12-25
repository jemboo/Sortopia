using System.Globalization;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Pages.FileInspector;

internal static class ParentTableClipboard
{
    internal static DataObject Create(DataGrid table)
    {
        var columns = table.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToArray();
        var csv = new StringBuilder();
        var html = new StringBuilder("<table>");

        void AppendRow(ParentMutationRow? row)
        {
            var tag = row is null ? "th" : "td";
            html.Append("<tr>");
            for (var i = 0; i < columns.Length; i++)
            {
                var column = columns[i];
                var text = row is null
                    ? column.Header.ToString()!.ReplaceLineEndings(" ")
                    : Convert.ToString(column.OnCopyingCellClipboardContent(row), CultureInfo.InvariantCulture) ?? "";
                if (i > 0) csv.Append(',');
                if (text.AsSpan().ContainsAny(",\"\r\n"))
                    csv.Append('"').Append(text.Replace("\"", "\"\"")).Append('"');
                else
                    csv.Append(text);
                // Keep the stages of a multiline network together in one Excel cell.
                var encoded = WebUtility.HtmlEncode(text).ReplaceLineEndings("<br style='mso-data-placement:same-cell' />");
                html.Append('<').Append(tag).Append('>').Append(encoded).Append("</").Append(tag).Append('>');
            }
            csv.Append("\r\n");
            html.Append("</tr>");
        }

        AppendRow(null);
        // Items follows the current sort and includes rows outside the virtualized viewport.
        foreach (ParentMutationRow row in table.Items) AppendRow(row);

        // Excel can paste a table directly even when its regional list separator isn't a comma.
        var data = new DataObject();
        data.SetData(DataFormats.Html, HtmlClipboardFormat(html.Append("</table>").ToString()));
        var text = csv.ToString();
        data.SetData(DataFormats.CommaSeparatedValue, text);
        data.SetText(text);
        return data;
    }

    private static string HtmlClipboardFormat(string table)
    {
        // Windows CF_HTML offsets are UTF-8 byte positions from the start of the header.
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        static string Header(int start, int end, int first, int last) => FormattableString.Invariant(
            $"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{first:D10}\r\nEndFragment:{last:D10}\r\n");
        var start = Header(0, 0, 0, 0).Length;
        var first = start + prefix.Length;
        var last = first + Encoding.UTF8.GetByteCount(table);
        return Header(start, last + suffix.Length, first, last) + prefix + table + suffix;
    }
}
