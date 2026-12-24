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
    static readonly FilePickerFileType[] EnvironmentFiles =
        [new("Postman environment (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All];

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

    async Task<string?> AskDataFilePathAsync()
    {
        if (!window.StorageProvider.CanOpen) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select iteration data file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Data files (CSV, JSON)") { Patterns = ["*.csv", "*.json"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string?> AskBinaryFilePathAsync()
    {
        if (!window.StorageProvider.CanOpen) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select binary file to upload",
            AllowMultiple = false,
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string?> AskDescriptorSetPathAsync()
    {
        if (!window.StorageProvider.CanOpen) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select a gRPC descriptor set (protoc --descriptor_set_out)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Descriptor sets") { Patterns = ["*.protoset", "*.pb", "*.desc", "*.bin"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string?> AskGraphQLSchemaPathAsync()
    {
        if (!window.StorageProvider.CanOpen) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select a GraphQL schema (SDL or introspection JSON)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("GraphQL schemas") { Patterns = ["*.graphql", "*.graphqls", "*.gql", "*.sdl", "*.json"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string?> AskCertificateFilePathAsync(string title)
    {
        if (!window.StorageProvider.CanOpen) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Certificates and keys") { Patterns = ["*.pfx", "*.p12", "*.pem", "*.crt", "*.cer", "*.key"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    void SetClipboardText(string text)
    {
        if (window.Clipboard is { } clipboard)
            Dispatcher.UIThread.Post(() => _ = clipboard.SetTextAsync(text));
    }

    async Task<string?> AskExportResponsePathAsync(string suggestedName)
    {
        if (!window.StorageProvider.CanSave) return null;
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export response body",
            SuggestedFileName = suggestedName,
        });
        return file?.Path.LocalPath;
    }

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

    async Task<string?> AskImportEnvironmentPathAsync()
    {
        var storage = Top.StorageProvider;
        if (!storage.CanOpen) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import an environment", FileTypeFilter = EnvironmentFiles });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    async Task<string?> AskExportEnvironmentPathAsync(string suggestedName)
    {
        var storage = Top.StorageProvider;
        if (!storage.CanSave) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export environment",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = EnvironmentFiles,
        });
        return file?.Path.LocalPath;
    }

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
