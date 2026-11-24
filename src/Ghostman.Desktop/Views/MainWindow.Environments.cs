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
        envs.EditRequested = () => _ = new EnvironmentDialog(envs).ShowDialog(TopWindow());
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

        // The view model asks synchronously; each question is answered "not now", asked in a dialog, and the command is
        // run again with the answer ready (ADR 0059, amendment 1).
        string? newName = null, renamed = null, importPath = null, exportPath = null;
        EnvironmentSet? confirmed = null;
        envs.AskEnvironmentName = () => Take(ref newName) ?? AskThen(
            () => TextPromptDialog.Ask(TopWindow(), "New environment", "Name", "New environment"),
            name => { newName = name; envs.NewEnvironmentCommand.Execute(null); });
        envs.AskRename = current => Take(ref renamed) ?? AskThen(
            () => TextPromptDialog.Ask(TopWindow(), "Rename environment", "Name", current),
            name => { renamed = name; envs.RenameCommand.Execute(envs.Items.FirstOrDefault(e => e.Name == current)); });
        envs.ConfirmDelete = env =>
        {
            if (confirmed == env) { confirmed = null; return true; }
            AskThen(async () => await MessageDialog.Show(TopWindow(), $"Delete the environment \"{env.Name}\"? This cannot be undone.", yesNo: true) ? env : null,
                yes => { confirmed = yes; envs.DeleteCommand.Execute(yes); });
            return false;
        };
        envs.AskImportPath = () => Take(ref importPath) ?? AskThen(
            () => PickOpenPath("Import an environment"),
            path => { importPath = path; envs.ImportCommand.Execute(null); });
        envs.AskExportPath = suggested =>
        {
            var target = envs.Editing ?? envs.Selected;
            return Take(ref exportPath) ?? AskThen(
                () => PickSavePath("Export environment", suggested),
                path => { exportPath = path; envs.ExportCommand.Execute(target); });
        };
    }

    /// <summary>The window a new dialog belongs to: the innermost open dialog, or this window.</summary>
    Window TopWindow()
    {
        Window top = this;
        while (top.OwnedWindows.LastOrDefault() is { } owned) top = owned;
        return top;
    }

    static T? Take<T>(ref T? slot) where T : class
    {
        var value = slot;
        slot = null;
        return value;
    }

    /// <summary>Asks after the questions already queued, runs <paramref name="then"/> on an answer; returns null ("not now").</summary>
    T? AskThen<T>(Func<Task<T?>> ask, Action<T> then) where T : class
    {
        var before = treeQuestions;
        var done = new TaskCompletionSource();
        treeQuestions = done.Task;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await before;
                if (await ask() is { } answer) then(answer);
            }
            finally { done.SetResult(); }
        });
        return null;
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
