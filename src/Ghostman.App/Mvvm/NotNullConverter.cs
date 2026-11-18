using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Ghostman.Mvvm;

/// <summary>
/// Whether the bound value is not null: true/false (e.g. to enable buttons that act on a selection), or
/// Visible/Collapsed when bound to Visibility (a plain bool there fails the binding and leaves the element visible).
/// </summary>
public class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        targetType == typeof(Visibility) ? (value != null ? Visibility.Visible : Visibility.Collapsed) : value != null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
