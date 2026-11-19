using System.Text.Json.Serialization;

namespace Ghostman.Server;

public class StoreBackupData
{
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<UserBackup> Users { get; set; } = new();
    public List<ScopeBackup> Scopes { get; set; } = new();
    public List<AuditBackup> Audit { get; set; } = new();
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
