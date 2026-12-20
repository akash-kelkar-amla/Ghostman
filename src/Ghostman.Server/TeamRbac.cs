using Casbin;
using Casbin.Model;
using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// Casbin.NET RBAC-with-domains policy evaluator for teams and collections (ADR 0074).
/// Stateless per-evaluation enforcer built from the store's domain role &amp; permission data so
/// <see cref="SharedStore"/> and <see cref="PgSharedStore"/> produce identical results.
/// </summary>
internal static class TeamRbac
{
    const string ModelText = """
        [request_definition]
        r = sub, dom, obj, act

        [policy_definition]
        p = sub, dom, obj, act

        [role_definition]
        g = _, _, _
        g2 = _, _, _

        [policy_effect]
        e = some(where (p.eft == allow))

        [matchers]
        m = g(r.sub, p.sub, r.dom) && r.dom == p.dom && r.obj == p.obj && r.act == p.act
        """;

    public static readonly IReadOnlySet<string> BuiltInTeamRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "owner", "admin", "member", "invited"
    };

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Obj, string Act)>> BuiltInTeamPermissions =
        new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["owner"] =
            [
                ("team", "read"),
                ("team", "share"),
                ("team", "delete"),
                ("member", "invite"),
                ("member", "remove_member"),
                ("member", "manage_roles"),
                ("role", "manage_roles"),
                ("collection", "share"),
            ],
            ["admin"] =
            [
                ("team", "read"),
                ("team", "share"),
                ("member", "invite"),
                ("member", "remove_member"),
                ("role", "manage_roles"),
                ("collection", "share"),
            ],
            ["member"] =
            [
                ("team", "read"),
            ],
        };

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Obj, string Act)>> BuiltInCollectionPermissions =
        new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["owner"] =
            [
                ("collection", "read"),
                ("collection", "push"),
                ("collection", "share"),
                ("collection", "delete"),
                ("member", "invite"),
                ("member", "remove_member"),
            ],
            ["editor"] =
            [
                ("collection", "read"),
                ("collection", "push"),
            ],
            ["viewer"] =
            [
                ("collection", "read"),
            ],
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

    public static bool EnforceTeam(
        User user,
        string teamId,
        string? userRole,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles,
        string obj,
        string act)
    {
        if (string.IsNullOrWhiteSpace(userRole) || string.Equals(userRole, "invited", StringComparison.OrdinalIgnoreCase))
            return false;

        var sub = UserKey(user);
        var enforcer = CreateTeamEnforcer(sub, teamId, userRole, customRoles);
        return enforcer.Enforce(sub, teamId, obj, act);
    }

    public static bool EnforceCollection(User user, string collectionId, string? effectiveRole, string obj, string act)
    {
        if (string.IsNullOrWhiteSpace(effectiveRole) || string.Equals(effectiveRole, "invited", StringComparison.OrdinalIgnoreCase))
            return false;

        return CollectionEnforcer.Value!.Enforce(effectiveRole.ToLowerInvariant(), obj, act);
    }

    public static IReadOnlyList<string> ResolveTeamPermissions(
        User user,
        string teamId,
        string? userRole,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles)
    {
        if (string.IsNullOrWhiteSpace(userRole) || string.Equals(userRole, "invited", StringComparison.OrdinalIgnoreCase))
            return [];

        var sub = UserKey(user);
        var enforcer = CreateTeamEnforcer(sub, teamId, userRole, customRoles);
        var candidates = BuiltInTeamPermissions["owner"];
        var granted = new List<string>(candidates.Count);
        foreach (var (obj, act) in candidates)
        {
            if (enforcer.Enforce(sub, teamId, obj, act))
                granted.Add($"{obj}:{act}");
        }
        return granted;
    }

    public static IReadOnlyList<string> ResolveCollectionPermissions(User user, string collectionId, string? effectiveRole)
    {
        if (string.IsNullOrWhiteSpace(effectiveRole) || string.Equals(effectiveRole, "invited", StringComparison.OrdinalIgnoreCase))
            return [];

        var sub = UserKey(user);
        var enforcer = CreateCollectionEnforcer(sub, collectionId, effectiveRole);
        var candidates = BuiltInCollectionPermissions["owner"];
        var granted = new List<string>(candidates.Count);
        foreach (var (obj, act) in candidates)
        {
            if (enforcer.Enforce(sub, collectionId, obj, act))
                granted.Add($"{obj}:{act}");
        }
        return granted;
    }

    public static IReadOnlyList<TeamRoleInfo> ListTeamRoles(IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles)
    {
        var list = new List<TeamRoleInfo>
        {
            new("owner", BuiltInTeamPermissions["owner"].Select(p => $"{p.Obj}:{p.Act}").ToList(), IsBuiltIn: true),
            new("admin", BuiltInTeamPermissions["admin"].Select(p => $"{p.Obj}:{p.Act}").ToList(), IsBuiltIn: true),
            new("member", BuiltInTeamPermissions["member"].Select(p => $"{p.Obj}:{p.Act}").ToList(), IsBuiltIn: true),
        };
        if (customRoles != null)
        {
            foreach (var kv in customRoles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                list.Add(new TeamRoleInfo(kv.Key, kv.Value, IsBuiltIn: false));
        }
        return list;
    }

    static Enforcer CreateTeamEnforcer(
        string sub,
        string teamId,
        string userRole,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? customRoles)
    {
        var model = DefaultModel.CreateFromText(ModelText);
        var e = new Enforcer(model);
        e.AddGroupingPolicy(sub, userRole.ToLowerInvariant(), teamId);

        if (BuiltInTeamPermissions.TryGetValue(userRole, out var builtIn))
        {
            foreach (var (obj, act) in builtIn)
                e.AddPolicy(userRole.ToLowerInvariant(), teamId, obj, act);
        }
        else if (customRoles != null && customRoles.TryGetValue(userRole, out var perms))
        {
            foreach (var perm in perms)
            {
                var parts = perm.Split(':', 2);
                if (parts.Length == 2 && AssignableCustomPermissions.Contains(perm))
                    e.AddPolicy(userRole.ToLowerInvariant(), teamId, parts[0].ToLowerInvariant(), parts[1].ToLowerInvariant());
            }
        }
        return e;
    }

    const string CollectionModelText = """
        [request_definition]
        r = role, obj, act

        [policy_definition]
        p = role, obj, act

        [policy_effect]
        e = some(where (p.eft == allow))

        [matchers]
        m = r.role == p.role && r.obj == p.obj && r.act == p.act
        """;

    static readonly ThreadLocal<Enforcer> CollectionEnforcer = new(() =>
    {
        var model = DefaultModel.CreateFromText(CollectionModelText);
        var e = new Enforcer(model);
        foreach (var (role, perms) in BuiltInCollectionPermissions)
            foreach (var (obj, act) in perms)
                e.AddPolicy(role.ToLowerInvariant(), obj, act);
        return e;
    });

    static Enforcer CreateCollectionEnforcer(string sub, string collectionId, string effectiveRole)
    {
        var model = DefaultModel.CreateFromText(ModelText);
        var e = new Enforcer(model);
        e.AddGroupingPolicy(sub, effectiveRole.ToLowerInvariant(), collectionId);
        if (BuiltInCollectionPermissions.TryGetValue(effectiveRole, out var builtIn))
        {
            foreach (var (obj, act) in builtIn)
                e.AddPolicy(effectiveRole.ToLowerInvariant(), collectionId, obj, act);
        }
        return e;
    }
}
