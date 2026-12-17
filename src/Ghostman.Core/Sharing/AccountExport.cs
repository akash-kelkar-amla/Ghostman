using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>Exported data for a user account (ADR 0052, ADR 0071, GDPR portability).</summary>
public record AccountExport(
    string Email,
    DateTime ExportedAt,
    IReadOnlyList<AccountCollectionExport> Collections,
    IReadOnlyList<AccountTeamExport>? Teams = null);

/// <summary>One team in an account export (ADR 0071).</summary>
public record AccountTeamExport(
    string Id,
    string Name,
    string Role,
    DateTime JoinedAt);

/// <summary>One collection in an account export, including its folders and requests.</summary>
public record AccountCollectionExport(
    string Id,
    string Name,
    IReadOnlyList<Folder> Folders,
    IReadOnlyList<RequestDef> Requests);
