using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

public partial class MainWindow : Window
{
    public RequestEditorViewModel Editor { get; }
    public VariablesViewModel Variables { get; }

    public MainWindow()
    {
        var env = new EnvironmentSet
        {
            Name = "Development",
            Vars = new ObservableCollection<Variable>
            {
                new() { Key = "host", Value = "https://api.example.com", Enabled = true },
                new() { Key = "userId", Value = "42", Enabled = true },
                new() { Key = "token", Value = "secret-token-12345", Enabled = true },
            }
        };
        var envsVm = new EnvironmentsViewModel([env], env.Id);
        var globals = new ObservableCollection<Variable>
        {
            new() { Key = "apiVersion", Value = "v1", Enabled = true }
        };

        Variables = new VariablesViewModel(envsVm, globals);
        Editor = new RequestEditorViewModel
        {
            Url = "{{host}}/{{apiVersion}}/users/{{userId}}/posts/{{missingId}}",
            Body = "{\n  \"userId\": {{userId}},\n  \"title\": \"Spike Title\",\n  \"active\": true\n}",
            PreRequestScript = "// Pre-request script\npm.environment.set(\"timestamp\", Date.now());",
            PostResponseScript = "// Post-response tests\npm.test(\"Status code is 200\", function () {\n    pm.response.to.have.status(200);\n});",
            IsKnownVariable = Variables.IsKnown
        };
        Editor.Auth.Type = AuthType.Bearer;
        Editor.Auth.Token = "{{token}}";
        Variables.VariablesChanged += Editor.RefreshVariables;

        DataContext = this;
        InitializeComponent();

        VariableTextBox.SetSource(this, Variables);
    }

    public void OnThemeToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant =
                Application.Current.RequestedThemeVariant == ThemeVariant.Dark
                    ? ThemeVariant.Light
                    : ThemeVariant.Dark;
        }
    }
}
