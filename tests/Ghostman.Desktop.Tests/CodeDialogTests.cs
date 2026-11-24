using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>The </> code dialog in the shown window (step 5.3, RQ-5.3.6.1).</summary>
public class CodeDialogTests
{
    static T In<T>(Window dialog, string name) where T : Control =>
        dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaFact]
    public void Code_button_shows_the_request_with_variables_filled_in_per_language_and_copies_it()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Button>("CodeButton")!.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var dialog = window.OwnedWindows.OfType<CodeDialog>().Single();
        var picker = In<ComboBox>(dialog, "CodeLanguagePicker");
        var code = In<TextBox>(dialog, "CodeText");
        var model = (CodeViewModel)dialog.DataContext!;
        string? copied = null;
        model.CopyToClipboard = text => copied = text;

        Assert.Equal(CodeGenerator.Languages, picker.Items.Cast<string>());
        foreach (var language in CodeGenerator.Languages)
        {
            picker.SelectedItem = language;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(model.Code, code.Text);
            Assert.Contains("https://api.example.com/users/42", code.Text); // {{host}} and {{userId}} from the environment
        }

        picker.SelectedItem = CodeGenerator.Languages[0];
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("curl", code.Text);
        In<Button>(dialog, "CopyCodeButton").Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(code.Text, copied);
        Assert.Equal("Copied to clipboard.", In<TextBlock>(dialog, "CodeNotice").Text);

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }
}
