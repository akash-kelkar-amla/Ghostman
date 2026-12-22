using Ghostman.Core.Models;
using Ghostman.Core.Security;

namespace Ghostman.ViewModels;

/// <summary>
/// Single seam for UI prompts, file pickers, and clipboard operations (replaces 20+ scattered ViewModel delegates).
/// Implemented by the Desktop shell in production and <see cref="NullWorkspacePrompts"/> in headless tests.
/// </summary>
public interface IWorkspacePrompts
{
    Task<bool> AskSaveTargetAsync(SaveRequestViewModel dialog);
    Task<string?> AskDataFilePathAsync();
    Task<string?> AskBinaryFilePathAsync();
    /// <summary>A certificate or key file for Settings (ADR 0076); <paramref name="title"/> says which.</summary>
    Task<string?> AskCertificateFilePathAsync(string title);
    /// <summary>A gRPC descriptor set (<c>.protoset</c>) for a gRPC tab's schema (ADR 0080).</summary>
    Task<string?> AskDescriptorSetPathAsync();
    /// <summary>A GraphQL schema file: SDL or introspection JSON (ADR 0094).</summary>
    Task<string?> AskGraphQLSchemaPathAsync();
    IReadOnlyList<string>? AskFormFilePaths();
    void SetClipboardText(string text);
    Task<string?> AskExportResponsePathAsync(string suggestedName);
    Task<bool> ConfirmOverwriteNewerAsync(RequestTabViewModel tab);
    Task<string?> AskRenameResponseAsync(string currentName);
    bool AskSaveLargeResponse(double sizeMb);
    void ShowSaveError(string message);
    Task<bool> ConfirmCloseTabAsync(RequestTabViewModel tab);
    Task<string?> AskEnvironmentNameAsync();
    Task<string?> AskRenameEnvironmentAsync(string currentName);
    Task<bool> ConfirmDeleteEnvironmentAsync(EnvironmentSet env);
    Task<string?> AskImportEnvironmentPathAsync();
    Task<string?> AskExportEnvironmentPathAsync(string suggestedName);
    Task<FirstSyncAction> AskFirstSyncActionAsync();
    Task<bool> AskTokenLeakWarningAsync(IReadOnlyList<TokenScanMatch> leaks);
    Task<bool?> AskCopyLocalOnSignInAsync();
    Task<bool?> AskKeepAccountDataOnSignOutAsync(string accountName);
    Task<bool> ConfirmRemoveUnsyncedAccountAsync(int unsyncedCount);
    Task<bool> ConfirmRemoveAccountAsync(string accountName);
    void ShowAccountMessage(string message);
}

/// <summary>Default no-op adapter for headless tests when no UI host is attached.</summary>
public sealed class NullWorkspacePrompts : IWorkspacePrompts
{
    public static NullWorkspacePrompts Instance { get; } = new();

    private NullWorkspacePrompts() { }

    public Task<bool> AskSaveTargetAsync(SaveRequestViewModel dialog) => Task.FromResult(false);
    public Task<string?> AskDataFilePathAsync() => Task.FromResult<string?>(null);
    public Task<string?> AskBinaryFilePathAsync() => Task.FromResult<string?>(null);
    public Task<string?> AskCertificateFilePathAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> AskDescriptorSetPathAsync() => Task.FromResult<string?>(null);
    public Task<string?> AskGraphQLSchemaPathAsync() => Task.FromResult<string?>(null);
    public IReadOnlyList<string>? AskFormFilePaths() => null;
    public void SetClipboardText(string text) { }
    public Task<string?> AskExportResponsePathAsync(string suggestedName) => Task.FromResult<string?>(null);
    public Task<bool> ConfirmOverwriteNewerAsync(RequestTabViewModel tab) => Task.FromResult(false);
    public Task<string?> AskRenameResponseAsync(string currentName) => Task.FromResult<string?>(null);
    public bool AskSaveLargeResponse(double sizeMb) => true;
    public void ShowSaveError(string message) { }
    public Task<bool> ConfirmCloseTabAsync(RequestTabViewModel tab) => Task.FromResult(true);
    public Task<string?> AskEnvironmentNameAsync() => Task.FromResult<string?>(null);
    public Task<string?> AskRenameEnvironmentAsync(string currentName) => Task.FromResult<string?>(null);
    public Task<bool> ConfirmDeleteEnvironmentAsync(EnvironmentSet env) => Task.FromResult(false);
    public Task<string?> AskImportEnvironmentPathAsync() => Task.FromResult<string?>(null);
    public Task<string?> AskExportEnvironmentPathAsync(string suggestedName) => Task.FromResult<string?>(null);
    public Task<FirstSyncAction> AskFirstSyncActionAsync() => Task.FromResult(FirstSyncAction.MergeAndUpload);
    public Task<bool> AskTokenLeakWarningAsync(IReadOnlyList<TokenScanMatch> leaks) => Task.FromResult(false); // no one to ask: do not upload
    public Task<bool?> AskCopyLocalOnSignInAsync() => Task.FromResult<bool?>(null);
    public Task<bool?> AskKeepAccountDataOnSignOutAsync(string accountName) => Task.FromResult<bool?>(null);
    public Task<bool> ConfirmRemoveUnsyncedAccountAsync(int unsyncedCount) => Task.FromResult(false);
    public Task<bool> ConfirmRemoveAccountAsync(string accountName) => Task.FromResult(false);
    public void ShowAccountMessage(string message) { }
}
