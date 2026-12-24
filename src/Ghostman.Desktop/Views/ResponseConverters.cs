using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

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
