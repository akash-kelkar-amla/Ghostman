using System.Windows;
using Ghostman.Core.Models;
using Ghostman.Views;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

/// <summary>#52: Beautify is one undoable edit; #57: a line longer than WPF's 9,600-character limit is wrapped, not cut.</summary>
public class BodyEditorUndoAndLongLineTests
{
    const string Minified = "{\"name\":\"x\",\"n\":1.50,\"id\":{{id}},\"t\":[1,2]}";

    [Fact]
    public void Undo_after_Beautify_brings_back_the_typed_body_and_redo_formats_it_again() => InWindow((w, vm) =>
    {
        var box = (CodeEditor)w.FindName("RawBodyBox");
        vm.Editor.RawLanguage = RawLanguage.Json;
        box.Document.Insert(0, Minified); // typed by the user
        Pump(w);

        vm.Editor.BeautifyCommand.Execute(null);
        Pump(w);
        var pretty = vm.Editor.Body;
        Assert.NotEqual(Minified, pretty);
        Assert.Equal(pretty, box.Text);

        Assert.True(box.Undo());
        Pump(w);
        Assert.Equal(Minified, box.Text);
        Assert.Equal(Minified, vm.Editor.Body);

        Assert.True(box.Redo());
        Assert.Equal(pretty, vm.Editor.Body);
    });

    [Fact]
    public void Switching_tabs_starts_a_fresh_undo_history() => InWindow((w, vm) =>
    {
        var box = (CodeEditor)w.FindName("RawBodyBox");
        box.Document.Insert(0, Minified);
        Pump(w);

        vm.Tabs.NewCommand.Execute(null);
        Pump(w);
        Assert.Equal(vm.Editor.Body, box.Text);
        Assert.NotEqual(Minified, box.Text);
        Assert.False(box.CanUndo); // Ctrl+Z must not bring the first tab's body into this one
    });

    [Theory]
    [InlineData(9600, false)]
    [InlineData(41187, true)]
    public void A_line_longer_than_the_formatter_limit_is_wrapped_even_with_word_wrap_off(int length, bool wrapped) => OnSta(() =>
    {
        var editor = new CodeEditor { WordWrap = false };
        var w = new Window { Content = editor, Width = 600, Height = 300, Left = -30000, ShowInTaskbar = false };
        w.Show();
        try
        {
            editor.Text = new string('a', length);
            Pump(w);
            Assert.Equal(wrapped, editor.WordWrap);

            editor.Text = "short";
            Pump(w);
            Assert.False(editor.WordWrap); // the setting comes back once the long line is gone
        }
        finally { w.Close(); }
    });
}
