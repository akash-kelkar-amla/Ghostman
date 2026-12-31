using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

public class VariableTextBoxTests
{
    static VariablesViewModel CreateVariables(params string[] knownVars)
    {
        var env = new EnvironmentSet
        {
            Name = "dev",
            Vars = new ObservableCollection<Variable>(knownVars.Select(k => new Variable { Key = k, Value = "val-" + k, Enabled = true }))
        };
        var envs = new EnvironmentsViewModel([env], env.Id);
        return new VariablesViewModel(envs, new ObservableCollection<Variable>());
    }

    [AvaloniaFact]
    public void VariableTextBox_identifies_variables_at_indices()
    {
        var box = new VariableTextBox { Text = "{{host}}/api/{{userId}}" };

        Assert.Equal("host", box.VariableAt(2));
        Assert.Null(box.VariableAt(8));
        Assert.Equal("userId", box.VariableAt(16));
    }

    [AvaloniaFact]
    public void TipFor_an_undefined_variable_says_it_is_missing()
    {
        var vm = CreateVariables("host");
        var box = new VariableTextBox { Text = "{{host}}/api/{{missing}}" };
        VariableTextBox.SetSource(box, vm);

        Assert.IsNotType<string>(VariableTextBox.TipFor(box, "host"));
        Assert.StartsWith("\"missing\" is not defined in", Assert.IsType<string>(VariableTextBox.TipFor(box, "missing")));
    }

    [AvaloniaFact]
    public void Commit_inserts_variable_into_text()
    {
        var box = new VariableTextBox { Text = "http://{{ho" };
        box.CaretIndex = box.Text.Length;

        box.Commit("host");

        Assert.Equal("http://{{host}}", box.Text);
        Assert.Equal("http://{{host}}".Length, box.CaretIndex);
    }

    [AvaloniaFact]
    public void TipFor_returns_value_and_scope_for_defined_variable()
    {
        var vm = CreateVariables("apiKey");
        var box = new VariableTextBox();
        VariableTextBox.SetSource(box, vm);

        var tip = VariableTextBox.TipFor(box, "apiKey");
        Assert.NotNull(tip);
    }
}
