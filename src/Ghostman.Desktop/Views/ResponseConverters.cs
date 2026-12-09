using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Converts an HTTP response status string ("200 OK ...", "404 Not Found", "Error: ...")
/// to an appropriate status class brush (2xx green, 3xx blue, 4xx amber, 5xx red, error red).
/// Anything else ("No response yet", "Request cancelled.") keeps the inherited text colour: UnsetValue, not null,
/// which would paint the text with no brush at all.
/// </summary>
public class StatusBrushConverter : IValueConverter
{
    static readonly IBrush Ok = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    static readonly IBrush Redirect = new SolidColorBrush(Color.FromRgb(0x2F, 0x80, 0xED));
    static readonly IBrush ClientError = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00));
    static readonly IBrush ServerError = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string { Length: > 0 } text)
        {
            if (text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
                return ServerError;

            return text[0] switch
            {
                '2' => Ok,
                '3' => Redirect,
                '4' => ClientError,
                '5' => ServerError,
                _ => AvaloniaProperty.UnsetValue,
            };
        }
        return AvaloniaProperty.UnsetValue;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Converts a console log level ("warn", "error") to an amber or red foreground brush.
/// </summary>
public class ConsoleLevelBrushConverter : IValueConverter
{
    static readonly IBrush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00));
    static readonly IBrush Error = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string level ? level.ToLowerInvariant() switch
        {
            "warn" => Warn,
            "error" => Error,
            _ => AvaloniaProperty.UnsetValue,   // log/info keep the inherited text colour
        } : AvaloniaProperty.UnsetValue;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Converts script test Passed boolean to green (PassBrush) or red (FailBrush).
/// </summary>
public class PassFailBrushConverter : IValueConverter
{
    static readonly IBrush Pass = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    static readonly IBrush Fail = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Pass : Fail;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Converts script test Passed boolean to "PASS" or "FAIL".
/// </summary>
public class PassFailTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "PASS" : "FAIL";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
