using System;
using System.Collections.ObjectModel;
using Avalonia.Headless.XUnit;
using AvaloniaEdit.Document;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

public class CodeEditorTests
{
    [AvaloniaFact]
    public void CodeEditor_initializes_with_line_numbers_and_colorizer()
    {
        var editor = new CodeEditor();

        Assert.True(editor.ShowLineNumbers);
        Assert.NotNull(editor.Colorizer);
        Assert.Contains(editor.Colorizer, editor.TextArea.TextView.LineTransformers);
    }

    [AvaloniaFact]
    public void Two_way_text_binding_propagates_edits_both_ways_and_preserves_caret()
    {
        var editor = new CodeEditor();

        // Typing / text edit in editor updates TextBinding
        editor.Text = "{\"title\": \"hello\"}";
        Assert.Equal("{\"title\": \"hello\"}", editor.TextBinding);

        // Updating TextBinding updates Text and preserves caret
        editor.CaretOffset = 5;
        editor.TextBinding = "{\"title\": \"world!\"}";

        Assert.Equal("{\"title\": \"world!\"}", editor.Text);
        Assert.Equal(5, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void Variable_completion_inserts_selected_variable()
    {
        var env = new EnvironmentSet
        {
            Name = "env",
            Vars = new ObservableCollection<Variable> { new() { Key = "apiHost", Value = "example.com" } }
        };
        var vm = new VariablesViewModel(new EnvironmentsViewModel([env], env.Id), new ObservableCollection<Variable>());

        var editor = new CodeEditor { EnableVariableCompletion = true };
        VariableTextBox.SetSource(editor, vm);

        editor.Text = "{\"host\": \"{{";
        editor.CaretOffset = editor.Text.Length;

        var completing = VariableScanner.Completing(editor.Text, editor.CaretOffset);
        Assert.NotNull(completing);

        var names = vm.Names(completing.Value.Prefix);
        Assert.Contains("apiHost", names);

        var item = new CodeEditor.VariableCompletionData("apiHost");
        item.Complete(editor.TextArea, new TextSegment { StartOffset = completing.Value.Start, Length = editor.CaretOffset - completing.Value.Start }, EventArgs.Empty);

        Assert.Equal("{\"host\": \"{{apiHost}}", editor.Text);
    }

    [AvaloniaFact]
    public void VariableAt_identifies_variables_at_offset()
    {
        var editor = new CodeEditor { Text = "url/{{host}}/users/{{userId}}" };

        Assert.Null(editor.VariableAt(0));
        Assert.Equal("host", editor.VariableAt(6));
        Assert.Null(editor.VariableAt(12));
        Assert.Equal("userId", editor.VariableAt(22));
    }
}
