using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>The prompts, file pickers and clipboard of <see cref="MainWindow"/>, set on the view models' delegates.</summary>
internal sealed class AvaloniaWorkspacePrompts(MainWindow window)
{
    static readonly FilePickerFileType EnvironmentFile = Type("Postman environment (*.json)", "*.json");

    internal static FilePickerFileType Type(string name, params string[] patterns) => new(name) { Patterns = patterns };

    /// <summary>Asks for a file on this computer; null when cancelled.</summary>
    internal static async Task<string?> PickFile(Window owner, string title, FilePickerFileType? type = null)
    {
        if (!owner.StorageProvider.CanOpen) return null;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = type == null ? null : [type, FilePickerFileTypes.All] });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>Asks where to save a file on this computer; null when cancelled. <paramref name="json"/> also makes .json the default extension.</summary>
    internal static async Task<string?> PickSave(Window owner, string title, string suggestedName, FilePickerFileType? json = null)
    {
        if (!owner.StorageProvider.CanSave) return null;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = json == null ? null : "json",
            FileTypeChoices = json == null ? null : [json, FilePickerFileTypes.All],
        });
        return file?.TryGetLocalPath();
    }

    Window Top => window.TopWindow();

    public void Attach(MainViewModel vm)
    {
        vm.AskSaveTarget = AskSaveTargetAsync;
        vm.AskDataFilePathAsync = AskDataFilePathAsync;
        vm.AskBinaryFilePathAsync = AskBinaryFilePathAsync;
        vm.AskDescriptorSetPathAsync = AskDescriptorSetPathAsync;
        vm.AskGraphQLSchemaPathAsync = AskGraphQLSchemaPathAsync;
        vm.Network.AskCertificateFile = AskCertificateFilePathAsync;
        vm.SetClipboardText = SetClipboardText;
        vm.AskExportPath = AskExportResponsePathAsync;
        vm.ConfirmOverwriteNewer = ConfirmOverwriteNewerAsync;
        vm.AskRename = AskRenameResponseAsync;
        vm.ShowSaveError = ShowSaveError;
        vm.Tabs.ConfirmClose = ConfirmCloseTabAsync;
        vm.Environments.AskEnvironmentName = AskEnvironmentNameAsync;
        vm.Environments.AskRename = AskRenameEnvironmentAsync;
        vm.Environments.ConfirmDelete = ConfirmDeleteEnvironmentAsync;
        vm.Environments.AskImportPath = AskImportEnvironmentPathAsync;
        vm.Environments.AskExportPath = AskExportEnvironmentPathAsync;
        vm.Sharing.AskFirstSyncAction = AskFirstSyncActionAsync;
        vm.Sharing.AskTokenLeakWarning = AskTokenLeakWarningAsync;
        if (vm.Account is { } account)
        {
            account.AskCopyLocal = AskCopyLocalOnSignInAsync;
            account.AskKeep = () => AskKeepAccountDataOnSignOutAsync(account.Current);
            account.ConfirmRemove = ConfirmRemoveUnsyncedAccountAsync;
            account.ConfirmRemoveAccount = ConfirmRemoveAccountAsync;
            account.ShowMessage = ShowAccountMessage;
        }
    }

    Task<bool> AskSaveTargetAsync(SaveRequestViewModel dialog) => SaveRequestDialog.Show(window, dialog);

    Task<string?> AskDataFilePathAsync() => PickFile(window, "Select iteration data file", Type("Data files (CSV, JSON)", "*.csv", "*.json"));

    Task<string?> AskBinaryFilePathAsync() => PickFile(window, "Select binary file to upload");

    Task<string?> AskDescriptorSetPathAsync() =>
        PickFile(window, "Select a gRPC descriptor set (protoc --descriptor_set_out)", Type("Descriptor sets", "*.protoset", "*.pb", "*.desc", "*.bin"));

    Task<string?> AskGraphQLSchemaPathAsync() =>
        PickFile(window, "Select a GraphQL schema (SDL or introspection JSON)", Type("GraphQL schemas", "*.graphql", "*.graphqls", "*.gql", "*.sdl", "*.json"));

    Task<string?> AskCertificateFilePathAsync(string title) =>
        PickFile(window, title, Type("Certificates and keys", "*.pfx", "*.p12", "*.pem", "*.crt", "*.cer", "*.key"));

    void SetClipboardText(string text)
    {
        if (window.Clipboard is { } clipboard)
            Dispatcher.UIThread.Post(() => _ = clipboard.SetTextAsync(text));
    }

    Task<string?> AskExportResponsePathAsync(string suggestedName) => PickSave(window, "Export response body", suggestedName);

    Task<bool> ConfirmOverwriteNewerAsync(RequestTabViewModel tab) => MessageDialog.Show(Top,
        $"\"{tab.Title}\" was changed by someone else after you opened it. Saving will replace their version with yours. Save anyway?", yesNo: true);

    Task<string?> AskRenameResponseAsync(string currentName) =>
        TextPromptDialog.Ask(window, "Rename response", "Name", currentName);

    void ShowSaveError(string message) => _ = MessageDialog.Show(window, message);

    Task<bool> ConfirmCloseTabAsync(RequestTabViewModel tab) =>
        MessageDialog.Show(window, $"\"{tab.FullTitle}\" has unsaved changes. Close it anyway?", yesNo: true);

    Task<string?> AskEnvironmentNameAsync() =>
        TextPromptDialog.Ask(Top, "New environment", "Environment Name", "New environment");

    Task<string?> AskRenameEnvironmentAsync(string currentName) =>
        TextPromptDialog.Ask(Top, "Rename environment", "Name", currentName);

    Task<bool> ConfirmDeleteEnvironmentAsync(EnvironmentSet env) =>
        MessageDialog.Show(Top, $"Delete the environment \"{env.Name}\"? This cannot be undone.", yesNo: true);

    Task<string?> AskImportEnvironmentPathAsync() => PickFile(Top, "Import an environment", EnvironmentFile);

    Task<string?> AskExportEnvironmentPathAsync(string suggestedName) => PickSave(Top, "Export environment", suggestedName, EnvironmentFile);

    async Task<FirstSyncAction> AskFirstSyncActionAsync() =>
        SharingViewModel.FirstSyncAnswer(await MessageDialog.Ask(Top, SharingViewModel.FirstSyncQuestion));

    Task<bool> AskTokenLeakWarningAsync(IReadOnlyList<TokenScanMatch> leaks) =>
        MessageDialog.Show(Top, SharingViewModel.TokenLeakMessage(leaks), yesNo: true);

    Task<bool?> AskCopyLocalOnSignInAsync() => MessageDialog.Ask(Top,
        "This account is new on this computer.\n\nYes: start it with a copy of your local collections and environments.\nNo: start it empty.\n\n"
        + "Your local data stays as it is either way, and is what you see again when you are signed out.");

    Task<bool?> AskKeepAccountDataOnSignOutAsync(string accountName) => MessageDialog.Ask(Top,
        $"Sign out of {accountName}?\n\nYes: keep this account's data on this computer. You see it again when you sign in to it.\n"
        + "No: remove this account's data from this computer.\n\nEither way Ghostman restarts on your local data.");

    Task<bool> ConfirmRemoveUnsyncedAccountAsync(int unsyncedCount) => MessageDialog.Show(Top,
        $"{unsyncedCount} change(s) in shared collections have not reached the server yet and will be lost.\n\nRemove this account's data anyway?", yesNo: true);

    Task<bool> ConfirmRemoveAccountAsync(string accountName) => MessageDialog.Show(Top,
        $"Remove {accountName} from this computer?\n\nThis removes the account and its local data from this device. Your local profile and other accounts are not affected.", yesNo: true);

    void ShowAccountMessage(string message) => _ = MessageDialog.Show(Top, message);
}
