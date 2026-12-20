using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghostman.Server;

public class StoreBackupData
{
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<UserBackup> Users { get; set; } = new();
    public List<ScopeBackup> Scopes { get; set; } = new();
    public List<AuditBackup> Audit { get; set; } = new();
    public List<TeamBackup> Teams { get; set; } = new();

    /// <summary>
    /// Writes the backup as indented JSON. It holds every user's address and synced data, so on Linux and macOS the file
    /// is readable and writable by its owner only (0600), also when it already existed (issue #232).
    /// </summary>
    public async Task WriteTo(string filePath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = ownerOnly;
        await using (var fs = new FileStream(filePath, options))
            await JsonSerializer.SerializeAsync(fs, this, new JsonSerializerOptions { WriteIndented = true }, ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(filePath, ownerOnly);
    }
}

public class UserBackup
{
    public Guid Id { get; set; }
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class ScopeBackup
{
    public Guid Id { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StringId { get; set; }
    public string Kind { get; set; } = "shared";
    public string Name { get; set; } = "";
    public long Revision { get; set; }
    public long CompactedRevision { get; set; }
    public long Bytes { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<MemberBackup> Members { get; set; } = new();
    public List<ItemBackup> Items { get; set; } = new();
    public List<ReceiptBackup> Receipts { get; set; } = new();
}

public class MemberBackup
{
    public string Email { get; set; } = "";
    public string Role { get; set; } = "editor";
    public Guid? UserId { get; set; }
    public string? InvitedBy { get; set; }
    public DateTime AddedAt { get; set; }
}

public class ItemBackup
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public long Revision { get; set; }
    public string? Body { get; set; }
    public int Bytes { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class ReceiptBackup
{
    public string Key { get; set; } = "";
    public string Result { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class AuditBackup
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid? UserId { get; set; }
    public Guid? ScopeId { get; set; }
    public string Action { get; set; } = "";
    public string? Detail { get; set; }
}

public class TeamBackup
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public List<TeamMemberBackup> Members { get; set; } = new();
    public List<TeamInvitationBackup> Invitations { get; set; } = new();
    public List<CollectionTeamShareBackup> CollectionShares { get; set; } = new();
    public List<TeamRoleBackup> CustomRoles { get; set; } = new();
}

public class TeamMemberBackup
{
    public Guid UserId { get; set; }
    public string UserKey { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "member";
    public DateTime JoinedAt { get; set; }
}

public class TeamInvitationBackup
{
    public string Email { get; set; } = "";
    public string Role { get; set; } = "member";
    public string InvitedBy { get; set; } = "";
    public DateTime InvitedAt { get; set; }
}

public class CollectionTeamShareBackup
{
    public Guid CollectionId { get; set; }
    public string Role { get; set; } = "editor";
    public string SharedBy { get; set; } = "";
    public DateTime SharedAt { get; set; }
}

public class TeamRoleBackup
{
    public string RoleName { get; set; } = "";
    public List<string> Permissions { get; set; } = new();
}
