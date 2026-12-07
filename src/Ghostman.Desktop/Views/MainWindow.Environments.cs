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
