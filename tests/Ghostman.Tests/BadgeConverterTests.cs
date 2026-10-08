using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Ghostman.Mvvm;

namespace Ghostman.Tests;

public class BadgeConverterTests
{
    static object Method(object? v) => new MethodBrushConverter().Convert(v, typeof(Brush), null!, CultureInfo.InvariantCulture);
    static object Status(object? v) => new StatusBrushConverter().Convert(v, typeof(Brush), null!, CultureInfo.InvariantCulture);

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
    public void Other_methods_keep_the_inherited_colour(string? method) => Assert.Same(DependencyProperty.UnsetValue, Method(method));

    [Fact]
    public void Status_is_coloured_by_class_and_other_text_is_left_alone()
    {
        var classes = new[] { "200 OK   3 ms", "302 Found", "404 Not Found", "503 Unavailable" }.Select(t => ((SolidColorBrush)Status(t)).Color).ToList();

        Assert.Equal(4, classes.Distinct().Count());
        Assert.Same(DependencyProperty.UnsetValue, Status("Sending..."));
        Assert.Same(DependencyProperty.UnsetValue, Status(""));
    }
}
