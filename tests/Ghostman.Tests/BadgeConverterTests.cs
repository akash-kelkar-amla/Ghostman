using System.Globalization;
using System.Windows.Media;
using Ghostman.Mvvm;

namespace Ghostman.Tests;

public class BadgeConverterTests
{
    static readonly Brush Themed = Brushes.Gainsboro;
    static object Method(object? v) => new MethodBrushConverter().Convert([v!, Themed], typeof(Brush), null!, CultureInfo.InvariantCulture);
    static object Status(object? v) => new StatusBrushConverter().Convert([v!, Themed], typeof(Brush), null!, CultureInfo.InvariantCulture);

    [Fact]
    public void Each_common_method_gets_its_own_colour_regardless_of_case()
    {
        var colours = new[] { "GET", "POST", "PUT", "PATCH", "DELETE" }.Select(m => ((SolidColorBrush)Method(m)).Color).ToList();

        Assert.Equal(5, colours.Distinct().Count());
        Assert.Equal(colours[0], ((SolidColorBrush)Method("get")).Color);
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_methods_get_the_themed_text_colour_not_black(string? method) => Assert.Same(Themed, Method(method));

    [Fact]
    public void Status_is_coloured_by_class_and_other_text_gets_the_themed_text_colour()
    {
        var classes = new[] { "200 OK   3 ms", "302 Found", "404 Not Found", "503 Unavailable" }.Select(t => ((SolidColorBrush)Status(t)).Color).ToList();

        Assert.Equal(4, classes.Distinct().Count());
        Assert.Same(Themed, Status("Sending..."));
        Assert.Same(Themed, Status(""));
    }
}
