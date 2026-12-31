using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// What each team and collection role may do, as "object:action" permissions (ADR 0098). Both stores ask here, so
/// <see cref="SharedStore"/> and <see cref="PgSharedStore"/> give the same answers. An unknown, blank or invited role may do nothing.
/// </summary>
internal static class TeamRbac
{
    public static readonly IReadOnlySet<string> BuiltInTeamRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "owner", "admin", "member", "invited"
    };

    static readonly Dictionary<string, string[]> TeamPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["owner"] = ["team:read", "team:share", "team:delete", "member:invite", "member:remove_member", "member:manage_roles", "role:manage_roles", "collection:share"],
        ["admin"] = ["team:read", "team:share", "member:invite", "member:remove_member", "role:manage_roles", "collection:share"],
        ["member"] = ["team:read"],
        ["invited"] = [],
    };

    static readonly Dictionary<string, string[]> CollectionPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["owner"] = ["collection:read", "collection:push", "collection:share", "collection:delete", "member:invite", "member:remove_member"],
        ["editor"] = ["collection:read", "collection:push"],
        ["viewer"] = ["collection:read"],
    };

    /// <summary>Permissions assignable to custom team roles (owner-only capabilities like team:delete are excluded per owner floor).</summary>
    public static readonly IReadOnlySet<string> AssignableCustomPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "team:read",
        "team:share",
        "member:invite",
        "member:remove_member",
        "role:manage_roles",
        "collection:share",
    };

    public static string UserKey(User user) => $"{User.NormIssuer(user.Issuer)}|{user.Subject}";

    public static bool EnforceTeam(string? role, IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles, string obj, string act) =>
        ResolveTeamPermissions(role, customRoles).Contains($"{obj}:{act}");

    public static bool EnforceCollection(string? role, string obj, string act) =>
        ResolveCollectionPermissions(role).Contains($"{obj}:{act}");

    public static IReadOnlyList<string> ResolveTeamPermissions(string? role, IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles)
    {
        if (string.IsNullOrWhiteSpace(role)) return [];
        if (TeamPermissions.TryGetValue(role, out var builtIn)) return builtIn;
        // A stored role is filtered again: a permission that is not assignable never counts, whatever the store holds.
        return customRoles != null && customRoles.TryGetValue(role, out var custom)
            ? TeamPermissions["owner"].Where(p => AssignableCustomPermissions.Contains(p) && custom.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList()
            : [];
    }

    public static IReadOnlyList<string> ResolveCollectionPermissions(string? role) =>
        CollectionPermissions.GetValueOrDefault(role ?? "", []);

    public static IReadOnlyList<TeamRoleInfo> ListTeamRoles(IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles)
    {
        var list = new[] { "owner", "admin", "member" }.Select(r => new TeamRoleInfo(r, TeamPermissions[r], IsBuiltIn: true)).ToList();
        if (customRoles != null)
        {
            foreach (var kv in customRoles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                list.Add(new TeamRoleInfo(kv.Key, kv.Value, IsBuiltIn: false));
        }
        return list;
    }
}
