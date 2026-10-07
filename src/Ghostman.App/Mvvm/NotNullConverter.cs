using System.Globalization;
using System.Windows.Data;

namespace Ghostman.Mvvm;

/// <summary>True when the bound value is not null; used to enable buttons that act on a selection.</summary>
public class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value != null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
