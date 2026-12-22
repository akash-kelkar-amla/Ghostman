using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace Ghostman.Desktop.Views;

/// <summary>
/// An outline icon: a stroked geometry on a 24×24 grid (the *Icon resources in Themes/Styles.axaml), drawn at 16 px in the
/// surrounding text colour, so it follows hover, disabled and the theme. Geometry instead of an icon font, which macOS and
/// Linux do not have. The button around it keeps its AutomationProperties.Name and tooltip.
/// </summary>
public class Icon : Viewbox
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    /// <summary>The icon of a *Icon resource, for menus built in code. Every menu and submenu item has one.</summary>
    public static Icon Named(string key) => new()
    {
        Data = Application.Current?.FindResource(key) as Geometry ?? throw new ArgumentException($"No icon resource '{key}'.", nameof(key)),
    };

    public Icon()
    {
        Width = Height = 16;
        var path = new Path
        {
            Width = 24, Height = 24, StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        };
        path[!Path.DataProperty] = this[!DataProperty];
        path[!Shape.StrokeProperty] = path[!TextElement.ForegroundProperty];
        Child = path;
    }
}
