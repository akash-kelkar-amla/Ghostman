using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class BeautifyTests
{
    [Fact]
    public void Json_is_indented_and_numbers_keys_and_order_are_kept()
    {
        var r = BodyBeautifier.Beautify("""{"b":1.50,"a":[1,2],"big":12345678901234567890,"s":"é \"q\""}""", RawLanguage.Json);

        Assert.Equal("Formatted as JSON.", r.Message);
        Assert.Equal("{\n  \"b\": 1.50,\n  \"a\": [\n    1,\n    2\n  ],\n  \"big\": 12345678901234567890,\n  \"s\": \"é \\\"q\\\"\"\n}", r.Text);
    }

    [Fact]
    public void Variables_inside_and_outside_strings_survive_formatting()
    {
        var r = BodyBeautifier.Beautify("""{"id":{{id}},"name":"{{first}} x","list":[{{a}},{{b}}]}""", RawLanguage.Json);

        Assert.Equal("Formatted as JSON.", r.Message);
        Assert.Equal("{\n  \"id\": {{id}},\n  \"name\": \"{{first}} x\",\n  \"list\": [\n    {{a}},\n    {{b}}\n  ]\n}", r.Text);
    }

    [Fact]
    public void Invalid_json_comes_back_unchanged_with_the_line_of_the_problem()
    {
        const string bad = "{\n  \"a\": 1,\n  \"b\": \n}";

        var r = BodyBeautifier.Beautify(bad, RawLanguage.Json);

        Assert.Equal(bad, r.Text);
        Assert.Equal("Not valid JSON (line 4).", r.Message);
    }

    [Fact]
    public void Xml_is_indented_keeping_the_declaration_namespaces_and_attributes()
    {
        var r = BodyBeautifier.Beautify("""<?xml version="1.0" encoding="UTF-8"?><a xmlns="urn:x" id="{{id}}"><b>t</b><c/></a>""", RawLanguage.Xml);

        Assert.Equal("Formatted as XML.", r.Message);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<a xmlns=\"urn:x\" id=\"{{id}}\">\n  <b>t</b>\n  <c />\n</a>", r.Text);
    }

    [Theory]
    [InlineData("<a><b></a>")]
    [InlineData("<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>")]   // DTDs are refused
    public void Invalid_or_dtd_xml_comes_back_unchanged(string bad)
    {
        var r = BodyBeautifier.Beautify(bad, RawLanguage.Xml);

        Assert.Equal(bad, r.Text);
        Assert.StartsWith("Not valid XML (line ", r.Message);
    }

    [Theory]
    [InlineData("{\"a\":1}", RawLanguage.Auto, "Formatted as JSON.")]
    [InlineData("  [1]", RawLanguage.Auto, "Formatted as JSON.")]
    [InlineData("<a><b/></a>", RawLanguage.Auto, "Formatted as XML.")]
    [InlineData("hello", RawLanguage.Auto, "Can't tell the language: pick JSON or XML.")]
    [InlineData("hello", RawLanguage.Text, "Beautify supports JSON and XML.")]
    [InlineData("<p>x</p>", RawLanguage.Html, "Beautify supports JSON and XML.")]
    [InlineData("  \n ", RawLanguage.Json, "Nothing to beautify.")]
    public void The_language_decides_what_is_formatted_and_unsupported_ones_say_so(string body, RawLanguage language, string message)
    {
        var r = BodyBeautifier.Beautify(body, language);

        Assert.Equal(message, r.Message);
        if (!message.StartsWith("Formatted")) Assert.Equal(body, r.Text);
    }

    [Fact]
    public void Pretty_still_returns_non_json_unchanged_and_TryPretty_reports_the_line()
    {
        Assert.Equal("plain", BodyFormatter.Pretty("plain"));
        Assert.False(BodyFormatter.TryPretty("{\n\"a\"", out _, out var line));
        Assert.True(line >= 1);
    }

    [Fact]
    public void The_command_rewrites_the_body_shows_the_message_and_typing_clears_it()
    {
        var vm = new RequestEditorViewModel { Body = "{\"a\":1}", RawLanguage = RawLanguage.Json };

        vm.BeautifyCommand.Execute(null);

        Assert.Equal("{\n  \"a\": 1\n}", vm.Body);
        Assert.Equal("Formatted as JSON.", vm.BeautifyMessage);
        Assert.Equal(vm.Body, vm.Request.Body);

        vm.Body += " ";
        Assert.Equal("", vm.BeautifyMessage);
    }

    [Fact]
    public void A_body_that_cannot_be_formatted_is_left_alone_and_the_reason_shown()
    {
        var vm = new RequestEditorViewModel { Body = "{oops", RawLanguage = RawLanguage.Json };

        vm.BeautifyCommand.Execute(null);

        Assert.Equal("{oops", vm.Body);
        Assert.StartsWith("Not valid JSON", vm.BeautifyMessage);
    }

    [Fact]
    public void The_button_and_message_are_in_the_window_and_only_for_raw_bodies() => UiHarness.InWindow((window, vm) =>
    {
        var button = (System.Windows.Controls.Button)window.FindName("BeautifyButton");
        vm.Editor.Body = "{\"a\":1}";
        vm.Editor.RawLanguage = RawLanguage.Json;

        button.Command.Execute(null);
        UiHarness.Pump(window);

        Assert.Equal("{\n  \"a\": 1\n}", vm.Editor.Body);
        Assert.Equal("Formatted as JSON.", ((System.Windows.Controls.TextBlock)window.FindName("BeautifyMessage")).Text);
        vm.Editor.BodyType = BodyType.UrlEncoded;
        Assert.Equal(System.Windows.Visibility.Collapsed, button.Visibility);
    });
}
