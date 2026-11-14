using System.Globalization;
using System.Windows.Data;
using Ghostman.Core.Models;

namespace Ghostman.Mvvm;

/// <summary>Converts between code/storage layout names ("Stacked", "SideBySide") and picker display names ("Stacked", "Side-by-side").</summary>
public class PaneLayoutConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && (s == PaneLayout.SideBySide || s.Equals("Side-by-side", StringComparison.OrdinalIgnoreCase))
            ? "Side-by-side"
            : "Stacked";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && s.Equals("Side-by-side", StringComparison.OrdinalIgnoreCase)
            ? PaneLayout.SideBySide
            : PaneLayout.Stacked;
}
