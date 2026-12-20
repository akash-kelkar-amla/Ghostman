namespace Ghostman.Core.Sharing;

/// <summary>A team the signed-in user belongs to (ADR 0071, ADR 0074).</summary>
public record TeamInfo(
    string Id,
    string Name,
    string Role,
    DateTime CreatedAt,
    string CreatedBy,
    IReadOnlyList<string>? Permissions = null);

/// <summary>A member or pending invite seat in a team (ADR 0071).</summary>
public record TeamMember(string Email, string Role, DateTime? JoinedAt = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsInvited => string.Equals(Role, "invited", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A pending team invitation addressed to the signed-in user's verified email (ADR 0071).</summary>
public record TeamInvitation(string TeamId, string TeamName, string InvitedBy, DateTime InvitedAt);

/// <summary>A link sharing a collection with a team (ADR 0072).</summary>
public record CollectionTeamShare(
    string CollectionId,
    string TeamId,
    string TeamName,
    string Role,
    string SharedBy,
    DateTime SharedAt);

/// <summary>A built-in or custom team role and its granted permissions (ADR 0074).</summary>
public record TeamRoleInfo(string Name, IReadOnlyList<string> Permissions, bool IsBuiltIn = false);

/// <summary>Server status including feature flags for the caller (ADR 0071).</summary>
public record ServerStatusInfo(
    string Status,
    bool Maintenance = false,
    bool KillSwitch = false,
    string? MinClientVersion = null,
    bool TeamsEnabled = true);
