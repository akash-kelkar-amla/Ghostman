using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Ghostman.Mvvm;

/// <summary>HTTP method name to a colour (GET green, POST orange, ...). Mid-tones that read on both light and dark.
/// Other methods get the second binding (the window's themed foreground): an unset value would fall back to black, unreadable in dark mode.</summary>
public class MethodBrushConverter : IMultiValueConverter
{
    static readonly Dictionary<string, Brush> Brushes = new()
    {
        ["GET"] = Frozen(0x2E, 0xA0, 0x43),
        ["POST"] = Frozen(0xE0, 0x8A, 0x00),
        ["PUT"] = Frozen(0x2F, 0x80, 0xED),
        ["PATCH"] = Frozen(0x8E, 0x5C, 0xF7),
        ["DELETE"] = Frozen(0xE5, 0x48, 0x4D),
    };

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values[0] is string method && Brushes.TryGetValue(method.ToUpperInvariant(), out var brush) ? brush : values[1];

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A response status line ("200 OK ...") to a colour by status class: 2xx green, 3xx blue, 4xx amber, 5xx red.
/// Other text gets the second binding (the window's themed foreground): an unset value would fall back to black, unreadable in dark mode.</summary>
public class StatusBrushConverter : IMultiValueConverter
{
    static readonly Brush Ok = Frozen(0x2E, 0xA0, 0x43), Redirect = Frozen(0x2F, 0x80, 0xED), ClientError = Frozen(0xE0, 0x8A, 0x00), ServerError = Frozen(0xE5, 0x48, 0x4D);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values[0] is string { Length: > 0 } text && text[0] switch { '2' => Ok, '3' => Redirect, '4' => ClientError, '5' => ServerError, _ => null } is { } brush
            ? brush : values[1];

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
