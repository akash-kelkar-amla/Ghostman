using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Views;

/// <summary>Environments and variables (step 5.3, charter area 8): picker, Quick Look, Environments and Variables dialogs.</summary>
public partial class MainWindow
{
    void WireEnvironments()
    {
        var envs = vm.Environments;
        envs.EditRequested = () => vm.Tabs.OpenEnvironments();
        vm.Variables.EditRequested = (title, list) => _ = new VariablesDialog(title, list).ShowDialog(TopWindow());

        NoEnvironmentButton.Click += (_, _) => envs.Selected = null;
        QuickLookEditEnvironmentButton.Click += (_, _) => { QuickLookButton.Flyout!.Hide(); envs.EditCommand.Execute(envs.Selected); };
        QuickLookEditCollectionButton.Click += (_, _) =>
        {
            QuickLookButton.Flyout!.Hide();
            if (vm.Variables.Collection is { } c) vm.Variables.EditRequested?.Invoke($"{c.Name} variables", c.Variables);
        };
        QuickLookEditGlobalsButton.Click += (_, _) => { QuickLookButton.Flyout!.Hide(); envs.GlobalsCommand.Execute(null); };
        QuickLookPanel.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "CopyVariableButton", DataContext: Variable v } button)
            {
                vm.SetClipboardText?.Invoke(v.Value ?? "");
                ToolTip.SetTip(button, "Copied!");
            }
        });

        envs.AskEnvironmentName = () => TextPromptDialog.Ask(TopWindow(), "New environment", "Name", "New environment");
        envs.AskRename = current => TextPromptDialog.Ask(TopWindow(), "Rename environment", "Name", current);
        envs.ConfirmDelete = env => MessageDialog.Show(TopWindow(), $"Delete the environment \"{env.Name}\"? This cannot be undone.", yesNo: true);
        envs.AskImportPath = () => PickOpenPath("Import an environment");
        envs.AskExportPath = suggested => PickSavePath("Export environment", suggested);
    }

    /// <summary>The window a new dialog belongs to: the innermost open dialog, or this window.</summary>
    Window TopWindow()
    {
        Window top = this;
        while (top.OwnedWindows.LastOrDefault() is { } owned) top = owned;
        return top;
    }

    static readonly FilePickerFileType[] EnvironmentFiles =
        [new("Postman environment (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All];

    async Task<string?> PickOpenPath(string title)
    {
        var storage = TopWindow().StorageProvider;
        if (!storage.CanOpen) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = EnvironmentFiles });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    async Task<string?> PickSavePath(string title, string suggested)
    {
        var storage = TopWindow().StorageProvider;
        if (!storage.CanSave) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = suggested, DefaultExtension = "json", FileTypeChoices = EnvironmentFiles,
        });
        return file?.Path.LocalPath;
    }
}
