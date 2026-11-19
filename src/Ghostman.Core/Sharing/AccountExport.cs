using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>Exported data for a user account (ADR 0052, GDPR portability).</summary>
public record AccountExport(
    string Email,
    DateTime ExportedAt,
    IReadOnlyList<AccountCollectionExport> Collections);

/// <summary>One collection in an account export, including its folders and requests.</summary>
public record AccountCollectionExport(
    string Id,
    string Name,
    IReadOnlyList<Folder> Folders,
    IReadOnlyList<RequestDef> Requests);
