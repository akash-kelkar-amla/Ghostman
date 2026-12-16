using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

/// <summary>#52: Beautify is one undoable edit, and a tab switch starts a fresh undo history. (#57 does not affect
/// Avalonia: its text formatter keeps a 41,000-character line as one line.)</summary>
public class BodyEditorUndoAndLongLineTests
{
    const string Minified = "{\"name\":\"x\",\"n\":1.50,\"id\":{{id}},\"t\":[1,2]}";

    static CodeEditor ShownBodyBox(out MainWindow window, out Ghostman.ViewModels.MainViewModel vm)
    {
        window = TestShell.NewWindow(out vm);
        window.Show();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 3; // Body
        Dispatcher.UIThread.RunJobs();
        return window.FindControl<CodeEditor>("RawBodyBox")!;
    }

    [AvaloniaFact]
    public void Undo_after_Beautify_brings_back_the_typed_body_and_redo_formats_it_again()
    {
        var box = ShownBodyBox(out var window, out var vm);
        vm.Editor.RawLanguage = RawLanguage.Json;
        box.Document.Replace(0, box.Document.TextLength, Minified); // typed by the user
        Assert.Equal(Minified, vm.Editor.Body);

        vm.Editor.BeautifyCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var pretty = vm.Editor.Body;
        Assert.NotEqual(Minified, pretty);
        Assert.Equal(pretty, box.Text);

        Assert.True(box.Undo());
        Assert.Equal(Minified, box.Text);
        Assert.Equal(Minified, vm.Editor.Body);

        Assert.True(box.Redo());
        Assert.Equal(pretty, vm.Editor.Body);
        window.Close();
    }

    [AvaloniaFact]
    public void Switching_tabs_starts_a_fresh_undo_history()
    {
        var box = ShownBodyBox(out var window, out var vm);
        box.Document.Replace(0, box.Document.TextLength, Minified);

        vm.Tabs.NewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(vm.Editor.Body, box.Text);
        Assert.NotEqual(Minified, box.Text);
        Assert.False(box.CanUndo); // Ctrl+Z must not bring the first tab's body into this one
        window.Close();
    }

    [AvaloniaFact]
    public void A_line_of_41000_characters_stays_one_line_without_word_wrap()
    {
        var editor = new CodeEditor { WordWrap = false, Text = new string('a', 41187) };
        var window = new Window { Content = editor, Width = 600, Height = 300 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var line = editor.TextArea.TextView.GetOrConstructVisualLine(editor.Document.GetLineByNumber(1));
        Assert.Single(line.TextLines);
        window.Close();
    }

    [AvaloniaFact]   // QA-069: "{{" offers the stored names, "$" then the dynamic ones, each keystroke narrowing the list
    public void Typing_in_the_body_offers_dynamic_names_after_the_dollar()
    {
        var box = ShownBodyBox(out var window, out _);
        box.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();

        foreach (var key in "{\"id\":\"{{") window.KeyTextInput(key.ToString());
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("host", box.OfferedVariables);
        Assert.DoesNotContain("$guid", box.OfferedVariables);

        foreach (var key in "$") window.KeyTextInput(key.ToString());
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("$guid", box.OfferedVariables);

        foreach (var key in "ti") window.KeyTextInput(key.ToString());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["$timestamp"], box.OfferedVariables);
        window.Close();
    }
}
