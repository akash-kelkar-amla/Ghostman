using System.Text.Json;
using System.Text.Json.Serialization;
using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// The signed-in caller, keyed by <see cref="Issuer"/> and <see cref="Subject"/> (ADR 0033, point 7). <see cref="Email"/> is
/// an attribute: invites are addressed to it, and it can claim an invite only when the issuer says it is verified (point 8).
/// </summary>
public record User(string Issuer, string Subject, string Email, bool EmailVerified = true)
{
    /// <summary>The form an issuer is compared and stored in: "https://x/" and "https://x" are one issuer.</summary>
    public static string NormIssuer(string issuer) => issuer.TrimEnd('/');
}

/// <summary>The caller may not do this (not a member, or not the owner). Mapped to 403/404 by the API.</summary>
public class AccessDeniedException(string message) : Exception(message);

/// <summary>Bad input, e.g. an empty name or a malformed address. Mapped to 400.</summary>
public class InvalidInputException(string message) : Exception(message);

/// <summary>A push would go over one of the <see cref="StoreLimits"/>. Mapped to 413.</summary>
public class TooLargeException(string message) : Exception(message);

/// <summary>Size caps in bytes of stored JSON: one request (saved responses included), one collection, the whole store (#68).</summary>
public record StoreLimits(long MaxRequestBytes, long MaxCollectionBytes, long MaxStoreBytes)
{
    public static readonly StoreLimits Default = new(5_000_000, 50_000_000, 1_000_000_000);
}

/// <summary>
/// All server rules in one place: membership, revisions, optimistic pushes (ADR 0020). One lock. Every change is
/// made on a copy, written to the JSON file, and only then swapped in, so a failed write (disk full, locked file)
/// leaves the in-memory state exactly as it was and the caller's retry sees the same server it did the first time.
/// <paramref name="path"/> null = memory only. A push that would go over <paramref name="limits"/> is refused whole;
/// deletes always go through, so a collection over a lowered cap can still shrink.
/// <paramref name="legacyIssuer"/> stamps the seats of a store written before ADR 0033, which hold only an Entra object id
/// (<c>Oid</c>), with that issuer as they load (point 10); required when the file has such seats.
/// </summary>
public class SharedStore(string? path = null, StoreLimits? limits = null, string? legacyIssuer = null)
{
    // A seat: Issuer + Subject once bound to a user, both null while it is an open invite to Email.
    class Person
    {
        public string Email { get; set; } = "";
        public string Role { get; set; } = "editor";
        public string? Issuer { get; set; }
        public string? Subject { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Oid { get; set; } // before ADR 0033; read only
    }
    class Shared
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public long Revision { get; set; }
        public List<Person> People { get; set; } = new();
        public Dictionary<string, RemoteItem> Items { get; set; } = new();

        public Shared Copy() => new()
        {
            Id = Id, Name = Name, Revision = Revision,
            People = People.Select(p => new Person { Email = p.Email, Role = p.Role, Issuer = p.Issuer, Subject = p.Subject }).ToList(),
            Items = new(Items), // RemoteItem is immutable
        };
    }

    readonly object gate = new();
    readonly StoreLimits caps = limits ?? StoreLimits.Default;
    Dictionary<string, Shared> all = Load(path, legacyIssuer);
    long? storeBytes; // size of the state last written (null until the first write)

    public string Create(User user, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidInputException("A collection needs a name.");
        lock (gate)
        {
            var s = new Shared { Id = Guid.NewGuid().ToString("N"), Name = name.Trim() };
            s.People.Add(new() { Email = Norm(user.Email), Role = "owner", Issuer = user.Issuer, Subject = user.Subject });
            Commit(next => next[s.Id] = s);
            return s.Id;
        }
    }

    public IReadOnlyList<SharedCollectionInfo> List(User user)
    {
        lock (gate)
            return all.Values.Select(s => (s, p: Find(s, user))).Where(x => x.p != null)
                .Select(x => new SharedCollectionInfo(x.s.Id, x.s.Name, x.p!.Role)).ToList();
    }

    public void Invite(User user, string id, string email)
    {
        email = Norm(email);
        if (!email.Contains('@') || email.Length < 3) throw new InvalidInputException("Enter a valid email address.");
        lock (gate)
        {
            var s = Get(user, id, owner: true);
            if (s.People.Any(p => p.Email == email)) return; // already invited or a member
            Edit(id, e => { e.People.Add(new() { Email = email }); return true; });
        }
    }

    public IReadOnlyList<Member> Members(User user, string id)
    {
        lock (gate) return Get(user, id).People.Select(p => new Member(p.Email, p.Role)).ToList();
    }

    /// <summary>Removes the seat invited as <paramref name="email"/>; null removes the caller's own seat (leave), whatever address it was invited as.</summary>
    public void RemoveMember(User user, string id, string? email)
    {
        lock (gate)
        {
            var s = Get(user, id);
            var me = Find(s, user)!;
            var p = email == null ? me : s.People.FirstOrDefault(x => x.Email == Norm(email));
            if (p != me && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that."); // anyone may leave
            if (p == null) return;
            if (p.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
            Edit(id, e => { e.People.RemoveAll(x => x.Email == p.Email); return true; });
        }
    }

    public void Delete(User user, string id)
    {
        lock (gate) { Get(user, id, owner: true); Commit(next => next.Remove(id)); }
    }

    public ChangeSet Pull(User user, string id, long since)
    {
        lock (gate)
        {
            var s = Get(user, id);
            return new(s.Revision, s.Items.Values.Where(i => i.Revision > since).ToList());
        }
    }

    /// <summary>
    /// Applies each change whose base revision is still the server's for that request; the rest come back as conflicts
    /// carrying the server's current version. A delete leaves a tombstone so other clients learn about it.
    /// </summary>
    public PushResult Push(User user, string id, IReadOnlyList<ItemChange> changes)
    {
        lock (gate)
        {
            Get(user, id);
            foreach (var ch in changes)
                if (string.IsNullOrEmpty(ch.Id) || ch.Request != null && ch.Folder != null || ch.Request != null && ch.Request.Id != ch.Id || ch.Folder != null && ch.Folder.Id != ch.Id)
                    throw new InvalidInputException("A change needs an id matching its request or folder (and not both).");
            foreach (var ch in changes.Where(c => c.Request != null || c.Folder != null))
                if (Size(new RemoteItem(ch.Id, 0, ch.Request, ch.Folder)) is var size && size > caps.MaxRequestBytes)
                    throw new TooLargeException($"\"{ch.Request?.Name ?? ch.Folder?.Name}\" is {Mb(size)} with its saved responses; the server takes at most {Mb(caps.MaxRequestBytes)} per request. Delete saved responses or shorten the body.");

            var ok = new List<RemoteItem>();
            var bad = new List<RemoteItem>();
            var copy = Edit(id, s =>
            {
                var before = Size(s);
                foreach (var ch in changes)
                {
                    var cur = s.Items.GetValueOrDefault(ch.Id);
                    if ((cur?.Revision ?? 0) != ch.BaseRevision) { bad.Add(cur ?? new RemoteItem(ch.Id, 0, null)); continue; }
                    var item = new RemoteItem(ch.Id, ++s.Revision, ch.Request, ch.Folder);
                    s.Items[ch.Id] = item;
                    ok.Add(item with { Request = null, Folder = null });
                }
                // Thrown on the copy, so nothing is applied or written.
                if (Size(s) is var after && after > caps.MaxCollectionBytes && after > before)
                    throw new TooLargeException($"This would make \"{s.Name}\" {Mb(after)}; the server takes at most {Mb(caps.MaxCollectionBytes)} per collection. Delete saved responses or requests you no longer need.");
                return ok.Count > 0; // all-conflict pushes change nothing and write nothing
            });
            return new(copy.Revision, ok, bad);
        }
    }

    // Caller holds the lock. 404 for a collection the caller cannot see, so ids do not leak.
    Shared Get(User user, string id, bool owner = false)
    {
        var s = all.GetValueOrDefault(id);
        var p = s == null ? null : Find(s, user);
        if (s == null || p == null) throw new AccessDeniedException("No such collection.");
        if (owner && p.Role != "owner") throw new AccessDeniedException("Only the owner can do that.");
        return s;
    }

    // A bound seat matches its user key and nothing else, so a changed address keeps the seat (ADR 0033, point 9).
    // An open invite is bound to the first user whose *verified* address matches; after that a different account
    // with the same address cannot take it. The binding lives in memory until the next successful write persists it
    // (a read must not fail because the disk does). Step 2.5 replaces this automatic binding with an accept step.
    Person? Find(Shared s, User user)
    {
        var bound = s.People.FirstOrDefault(x => x.Subject == user.Subject && x.Issuer == user.Issuer);
        if (bound != null || !user.EmailVerified) return bound;
        var open = s.People.FirstOrDefault(x => x.Subject == null && x.Email == Norm(user.Email));
        if (open == null) return null;
        open.Issuer = user.Issuer;
        open.Subject = user.Subject;
        return open;
    }

    // Changes a copy of one collection, writes everything, then swaps the copy in. Throws (state untouched) if the write fails.
    Shared Edit(string id, Func<Shared, bool> change)
    {
        var copy = all[id].Copy();
        if (change(copy)) Commit(next => next[id] = copy);
        return copy;
    }

    void Commit(Action<Dictionary<string, Shared>> change)
    {
        var next = new Dictionary<string, Shared>(all);
        change(next);
        var json = JsonSerializer.SerializeToUtf8Bytes(next);
        storeBytes ??= JsonSerializer.SerializeToUtf8Bytes(all).Length;
        if (json.Length > caps.MaxStoreBytes && json.Length > storeBytes)
            throw new TooLargeException($"The sharing server is full ({Mb(caps.MaxStoreBytes)} in all). Ask its administrator to raise Data:MaxStoreBytes.");
        Write(json);
        all = next;
        storeBytes = json.Length;
    }

    // ponytail: re-serialises the collection on every push (the store is rewritten whole anyway); cache item sizes if pushes get slow.
    static long Size(Shared s) => s.Items.Values.Sum(Size);
    static long Size(RemoteItem item) => JsonSerializer.SerializeToUtf8Bytes(item).Length;
    static string Mb(long bytes) => $"{bytes / 1_000_000.0:0.#} MB";

    static string Norm(string email) => (email ?? "").Trim().ToLowerInvariant();

    static Dictionary<string, Shared> Load(string? path, string? legacyIssuer)
    {
        var all = path != null && File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, Shared>>(File.ReadAllText(path)) ?? new()
            : new();
        // Seats bound before ADR 0033 hold an Entra object id: the issuer that minted it is the one authority the server
        // trusted then. Seats never used have no Oid and stay open invites.
        foreach (var p in all.Values.SelectMany(s => s.People).Where(p => p.Oid != null))
        {
            if (legacyIssuer == null)
                throw new InvalidOperationException($"{path} has members from before sign-in issuers were listed; configure the issuer they signed in with first (Auth:Issuers:0).");
            (p.Issuer, p.Subject, p.Oid) = (User.NormIssuer(legacyIssuer), p.Oid, null);
        }
        return all;
    }

    void Write(byte[] json)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
