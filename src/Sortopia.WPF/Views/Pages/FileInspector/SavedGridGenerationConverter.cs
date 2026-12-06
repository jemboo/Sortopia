using System.Globalization;
using System.Windows.Data;

namespace Sortopia.WPF.Views.Pages.FileInspector;

public sealed class SavedGridGenerationConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is int generation && values[1] is IReadOnlySet<int> saved && saved.Contains(generation);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
