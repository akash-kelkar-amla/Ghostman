using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Ghostman.Desktop.Views;

/// <summary>
/// An HTTP method to its colour, as in the WPF app (Ghostman.App MethodBrushConverter): GET green, POST amber, PUT blue,
/// PATCH violet, DELETE red. Any other method, and "e.g." of an example tab, keeps the colour of the text around it.
/// </summary>
public sealed class MethodBrush : IValueConverter
{
    public static readonly MethodBrush Instance = new();

    static readonly Dictionary<string, IBrush> Brushes = new()
    {
        ["GET"] = new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43)),
        ["POST"] = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00)),
        ["PUT"] = new ImmutableSolidColorBrush(Color.FromRgb(0x2F, 0x80, 0xED)),
        ["PATCH"] = new ImmutableSolidColorBrush(Color.FromRgb(0x8E, 0x5C, 0xF7)),
        ["DELETE"] = new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
        ["GRPC"] = new ImmutableSolidColorBrush(Color.FromRgb(0x24, 0x9E, 0x9A)),   // gRPC requests (ADR 0080)
        ["GQL"] = new ImmutableSolidColorBrush(Color.FromRgb(0xE1, 0x00, 0x98)),   // GraphQL requests (ADR 0094)
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string method && Brushes.TryGetValue(method.ToUpperInvariant(), out var brush) ? brush : AvaloniaProperty.UnsetValue;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
