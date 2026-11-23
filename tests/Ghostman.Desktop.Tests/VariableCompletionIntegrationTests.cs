using System;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using AvaloniaEdit.Document;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Unit & contract tests for Avalonia variable completion integration (ADR 0042, ADR 0058):
/// Verifies variable completion across multi-line CodeEditor and single-line VariableTextBox.
/// </summary>
public class VariableCompletionIntegrationTests
{
    static VariablesViewModel CreateTestVariables()
    {
        var env = new EnvironmentSet
        {
            Name = "staging",
            Vars = new ObservableCollection<Variable>
            {
                new() { Key = "apiHost", Value = "staging.api.ghostman.dev", Enabled = true },
                new() { Key = "apiKey", Value = "sec-key-12345", Enabled = true },
                new() { Key = "port", Value = "8080", Enabled = true }
            }
        };

        var globals = new ObservableCollection<Variable>
        {
            new() { Key = "globalTimeout", Value = "5000", Enabled = true },
            new() { Key = "apiVersion", Value = "v1", Enabled = true }
        };

        var envs = new EnvironmentsViewModel([env], env.Id);
        return new VariablesViewModel(envs, globals);
    }

    [AvaloniaFact]
    public void CodeEditor_suggests_variables_from_active_environment_and_globals()
    {
        var vm = CreateTestVariables();
        var editor = new CodeEditor { EnableVariableCompletion = true };
        VariableTextBox.SetSource(editor, vm);

        editor.Text = "{\n  \"url\": \"https://{{api";
        editor.CaretOffset = editor.Text.Length;

        var completing = VariableScanner.Completing(editor.Text, editor.CaretOffset);
        Assert.NotNull(completing);
        Assert.Equal("api", completing.Value.Prefix);

        var names = vm.Names(completing.Value.Prefix);
        Assert.Contains("apiHost", names);
        Assert.Contains("apiKey", names);
        Assert.Contains("apiVersion", names);
        Assert.DoesNotContain("port", names);
        Assert.DoesNotContain("globalTimeout", names);
    }

    [AvaloniaFact]
    public void CodeEditor_completing_inserts_variable_and_positions_caret_after_closing_braces()
    {
        var editor = new CodeEditor { EnableVariableCompletion = true };
        editor.Text = "GET /api/v1/users/{{use";
        editor.CaretOffset = editor.Text.Length;

        var completing = VariableScanner.Completing(editor.Text, editor.CaretOffset);
        Assert.NotNull(completing);

        var completionItem = new CodeEditor.VariableCompletionData("userId");
        completionItem.Complete(editor.TextArea, new TextSegment
        {
            StartOffset = completing.Value.Start,
            Length = editor.CaretOffset - completing.Value.Start
        }, EventArgs.Empty);

        Assert.Equal("GET /api/v1/users/{{userId}}", editor.Text);
        Assert.Equal("GET /api/v1/users/{{userId}}".Length, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void CodeEditor_completing_in_middle_of_text_preserves_surrounding_content()
    {
        var editor = new CodeEditor { EnableVariableCompletion = true };
        editor.Text = "{\"endpoint\": \"{{api/test\", \"timeout\": 100}";
        // Place caret right after {{api
        var caret = editor.Text.IndexOf("{{api") + "{{api".Length;
        editor.CaretOffset = caret;

        var completing = VariableScanner.Completing(editor.Text, editor.CaretOffset);
        Assert.NotNull(completing);

        var completionItem = new CodeEditor.VariableCompletionData("apiHost");
        completionItem.Complete(editor.TextArea, new TextSegment
        {
            StartOffset = completing.Value.Start,
            Length = editor.CaretOffset - completing.Value.Start
        }, EventArgs.Empty);

        Assert.Equal("{\"endpoint\": \"{{apiHost}}/test\", \"timeout\": 100}", editor.Text);
        Assert.Equal(editor.Text.IndexOf("{{apiHost}}") + "{{apiHost}}".Length, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void CodeEditor_closed_variable_does_not_trigger_completion()
    {
        var editor = new CodeEditor { EnableVariableCompletion = true };
        editor.Text = "https://{{apiHost}}";
        editor.CaretOffset = editor.Text.Length;

        var completing = VariableScanner.Completing(editor.Text, editor.CaretOffset);
        Assert.Null(completing);
    }

    [AvaloniaFact]
    public void VariableTextBox_commit_replaces_prefix_and_preserves_case()
    {
        var box = new VariableTextBox { Text = "Bearer {{tok" };
        box.CaretIndex = box.Text.Length;

        box.Commit("authToken");

        Assert.Equal("Bearer {{authToken}}", box.Text);
        Assert.Equal("Bearer {{authToken}}".Length, box.CaretIndex);
    }

    [AvaloniaFact]
    public void VariableTextBox_identifies_known_and_missing_variables()
    {
        var vm = CreateTestVariables();
        var box = new VariableTextBox { Text = "https://{{apiHost}}:{{port}}/{{unknownVar}}" };
        VariableTextBox.SetSource(box, vm);

        // {{apiHost}} is known
        var apiHostIdx = box.Text.IndexOf("apiHost");
        Assert.Equal("apiHost", box.VariableAt(apiHostIdx));
        Assert.Null(box.MissingAt(apiHostIdx));

        // {{port}} is known
        var portIdx = box.Text.IndexOf("port");
        Assert.Equal("port", box.VariableAt(portIdx));
        Assert.Null(box.MissingAt(portIdx));

        // {{unknownVar}} is missing
        var unknownIdx = box.Text.IndexOf("unknownVar");
        Assert.Equal("unknownVar", box.VariableAt(unknownIdx));
        Assert.NotNull(box.MissingAt(unknownIdx));
        Assert.Contains("unknownVar", box.MissingAt(unknownIdx));
    }

    [AvaloniaFact]
    public void MainWindow_binds_variables_source_across_url_and_body_editors()
    {
        var window = new MainWindow();
        var vm = window.Variables;
        Assert.NotNull(vm);

        var urlBox = window.FindControl<VariableTextBox>("UrlBox");
        Assert.NotNull(urlBox);
        Assert.Same(vm, VariableTextBox.GetSource(urlBox));

        var rawBody = window.FindControl<CodeEditor>("RawBodyBox");
        Assert.NotNull(rawBody);
        Assert.Same(vm, VariableTextBox.GetSource(rawBody));

        var preScript = window.FindControl<CodeEditor>("PreRequestScriptBox");
        Assert.NotNull(preScript);
        Assert.Same(vm, VariableTextBox.GetSource(preScript));

        var postScript = window.FindControl<CodeEditor>("PostResponseScriptBox");
        Assert.NotNull(postScript);
        Assert.Same(vm, VariableTextBox.GetSource(postScript));
    }
}
