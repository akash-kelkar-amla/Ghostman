using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Ghostman.Mvvm;

/// <summary>Visible when the bound value is false (the counterpart of BooleanToVisibilityConverter).</summary>
public class InvertedBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
