using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>#122: the stand-in for an unquoted {{variable}} never collides with a number in the body.</summary>
public class BodyBeautifierTests
{
    [Theory]
    [InlineData("{\"n\":31415926000000,\"v\":{{x}}}", "{\n  \"n\": 31415926000000,\n  \"v\": {{x}}\n}")]
    [InlineData("{\"n\":31415926000000,\"m\":31415927000001,\"v\":{{x}},\"w\":{{y}}}",
        "{\n  \"n\": 31415926000000,\n  \"m\": 31415927000001,\n  \"v\": {{x}},\n  \"w\": {{y}}\n}")]
    [InlineData("{\"s\":\"31415926000000\",\"v\":{{x}}}", "{\n  \"s\": \"31415926000000\",\n  \"v\": {{x}}\n}")]
    public void Beautify_keeps_numbers_that_look_like_the_variable_stand_in(string body, string expected)
    {
        var result = BodyBeautifier.Beautify(body, RawLanguage.Json);

        Assert.Equal(expected, result.Text);
        Assert.Equal("Formatted as JSON.", result.Message);
    }
}
