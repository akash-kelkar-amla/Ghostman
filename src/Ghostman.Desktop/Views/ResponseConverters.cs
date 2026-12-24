using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>One-expression converters of the response viewer and the trees.</summary>
public static class ResponseConverters
{
    static readonly IBrush Green = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    static readonly IBrush Amber = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00));
    static readonly IBrush Red = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

    /// <summary>A console level's colour; log and info keep the inherited text colour (UnsetValue, not null, which would paint nothing).</summary>
    public static readonly FuncValueConverter<string?, object?> ConsoleLevelBrush = new(level => level?.ToLowerInvariant() switch
    {
        "warn" => Amber,
        "error" => Red,
        _ => AvaloniaProperty.UnsetValue,
    });

    public static readonly FuncValueConverter<bool, IBrush> PassFailBrush = new(passed => passed ? Green : Red);

    public static readonly FuncValueConverter<bool, string> PassFailText = new(passed => passed ? "PASS" : "FAIL");

    /// <summary>Indents a tree line by its node's depth.</summary>
    public static readonly FuncValueConverter<int, Thickness> TreeIndent = new(depth => new Thickness(depth * 16, 0, 0, 0));
}
