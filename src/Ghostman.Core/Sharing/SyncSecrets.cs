using System.Reflection;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Core.Sharing;

/// <summary>
/// What sync may send (ADR 0082, #228): a request or folder goes up with every secret auth field of
/// <see cref="Secrets.AuthFields"/> blank and without saved responses; a pull keeps the local secret values and saved
/// responses. The content hash of a request or folder covers this upload form, so a secret edit is not a sync change.
/// </summary>
public static class SyncSecrets
{
    static readonly PropertyInfo[] Fields = Secrets.AuthFields
        .Select(n => typeof(AuthDef).GetProperty(n) ?? throw new InvalidOperationException($"AuthDef has no {n}."))
        .ToArray();

    /// <summary>A copy of <paramref name="auth"/> with every secret field blank; null stays null.</summary>
    public static AuthDef? Blank(AuthDef? auth)
    {
        if (auth == null) return null;
        var copy = auth.Clone();
        foreach (var p in Fields) p.SetValue(copy, "");
        return copy;
    }

    /// <summary>The copy of <paramref name="r"/> that goes on the wire: same id, no secrets, no saved responses.</summary>
    public static RequestDef ForUpload(RequestDef r)
    {
        var copy = r.Clone(); // Clone leaves saved responses out
        copy.Revision = 0;
        copy.SyncedHash = "";
        copy.Auth = Blank(copy.Auth)!;
        copy.GraphQLConnectionParams = null;
        return copy;
    }

    /// <summary>The copy of <paramref name="f"/> that goes on the wire: its shared fields, no secrets.</summary>
    public static Folder ForUpload(Folder f)
    {
        var copy = f.Snapshot();
        copy.Auth = Blank(copy.Auth);
        return copy;
    }

    /// <summary>The copy of <paramref name="c"/> that goes on the wire: its shared fields, no secrets.</summary>
    public static CollectionDef ForUpload(Collection c) => c.Snapshot() with { Auth = Blank(c.Auth) };

    /// <summary>The copy of <paramref name="v"/> that goes on the wire: its Value is the initial value, blank for a secret (ADR 0095).</summary>
    public static Variable ForUpload(Variable v) => new()
    {
        Key = v.Key,
        Value = v.Secret ? "" : v.Initial,
        Enabled = v.Enabled,
        Description = v.Description,
        Secret = v.Secret,
    };

    /// <summary>
    /// The variables to store for a pulled list, whose values are initial values. A current value follows its new initial
    /// value unless it was overridden here; a secret keeps both of its local values (ADR 0095).
    /// </summary>
    public static List<Variable> KeepLocal(IEnumerable<Variable> incoming, IEnumerable<Variable> local)
    {
        var left = local.ToList(); // each local row is matched once, so rows with the same name keep their own values
        return incoming.Select(v =>
        {
            var mine = left.FirstOrDefault(l => l.Key == v.Key);
            if (mine != null) left.Remove(mine);
            var secret = v.Secret && mine is { Secret: true };
            return new Variable
            {
                Key = v.Key,
                Value = mine != null && (secret || mine.Value != mine.Initial) ? mine.Value : v.Value,
                Initial = secret ? mine!.Initial : v.Value,
                Enabled = v.Enabled,
                Description = v.Description,
                Secret = v.Secret,
            };
        }).ToList();
    }

    /// <summary>Before a pulled request replaces <paramref name="local"/>: it takes over the local secret values and saved responses.</summary>
    public static void KeepLocal(RequestDef incoming, RequestDef local)
    {
        KeepLocal(incoming.Auth, local.Auth);
        incoming.SavedResponses = local.SavedResponses;
        incoming.GraphQLConnectionParams = local.GraphQLConnectionParams;
    }

    /// <summary>Before a pulled folder replaces <paramref name="local"/>: it takes over the local secret values.</summary>
    public static void KeepLocal(Folder incoming, Folder local) => KeepLocal(incoming.Auth, local.Auth);

    /// <summary>Before a pulled collection replaces <paramref name="local"/>: it takes over the local secret values.</summary>
    public static void KeepLocal(CollectionDef incoming, Collection local) => KeepLocal(incoming.Auth, local.Auth);

    static void KeepLocal(AuthDef? incoming, AuthDef? local)
    {
        if (incoming == null || local == null) return;
        foreach (var p in Fields)
            if (p.GetValue(local) is string { Length: > 0 } value) p.SetValue(incoming, value);
    }
}
