using System.Text.Json;
using System.Text.Json.Serialization;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// The <see cref="ISharedStore"/> for development, self-hosting and fast tests: everything in memory under one lock. Every change is
/// made on a copy, written to the JSON file, and only then swapped in, so a failed write (disk full, locked file)
/// leaves the in-memory state exactly as it was and the caller's retry sees the same server it did the first time.
/// <paramref name="path"/> null = memory only. A push that would go over <paramref name="limits"/> is refused whole;
/// deletes always go through, so a collection over a lowered cap can still shrink.
/// <paramref name="legacyIssuer"/> stamps the seats of a store written before ADR 0033, which hold only an Entra object id
/// (<c>Oid</c>), with that issuer as they load (point 10); required when the file has such seats.
/// </summary>
public class SharedStore(string? path = null, StoreLimits? limits = null, string? legacyIssuer = null) : ISharedStore
{
    // A seat: Issuer + Subject once bound to a user, both null while it is an open invite to Email.
    class Person
    {
        public string Email { get; set; } = "";
        public string Role { get; set; } = "editor";
        public string? Issuer { get; set; }
        public string? Subject { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? InvitedBy { get; set; } // the owner's address, shown with the invite
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Oid { get; set; } // before ADR 0033; read only
    }
    class Shared
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "shared";
        public string Name { get; set; } = "";
        public long Revision { get; set; }
        public long CompactedRevision { get; set; }
        public List<Person> People { get; set; } = new();
        public Dictionary<string, RemoteItem> Items { get; set; } = new();
        // Answers to the last pushes by idempotency key, oldest first (ADR 0049, point 2).
        public List<PushReceipt> Receipts { get; set; } = new();
        public Dictionary<string, DateTime> TombstoneDates { get; set; } = new();

        public Shared Copy() => new()
        {
            Id = Id, Kind = Kind, Name = Name, Revision = Revision, CompactedRevision = CompactedRevision,
            People = People.Select(p => new Person { Email = p.Email, Role = p.Role, Issuer = p.Issuer, Subject = p.Subject, InvitedBy = p.InvitedBy }).ToList(),
            Items = new(Items), // RemoteItem is immutable
            Receipts = new(Receipts), // so is PushReceipt
            TombstoneDates = new(TombstoneDates),
        };
    }

    /// <summary>Receipts kept per collection: far more than the pushes a device makes before it hears back.</summary>
    public const int MaxReceipts = 200;

    readonly object gate = new();
    readonly StoreLimits caps = limits ?? StoreLimits.Default;
    Dictionary<string, Shared> all = Load(path, legacyIssuer);
    long? storeBytes; // size of the state last written (null until the first write)

    public string Create(User user, string name)
    {
        CheckName(name);
        lock (gate)
        {
            var s = new Shared { Id = Guid.NewGuid().ToString("N"), Name = name.Trim() };
            s.People.Add(new() { Email = Norm(user.Email), Role = "owner", Issuer = user.Issuer, Subject = user.Subject });
            Commit(next => next[s.Id] = s);
            return s.Id;
        }
    }

    public ScopeInfo EnsurePersonalScope(User user)
    {
        lock (gate)
        {
            var existing = all.Values.FirstOrDefault(s => s.Kind == "personal" && Find(s, user)?.Role == "owner");
            if (existing != null)
                return new ScopeInfo(existing.Id, existing.Name, existing.Revision);

            var id = Guid.NewGuid().ToString("N");
            var s = new Shared
            {
                Id = id,
                Kind = "personal",
                Name = "Personal Workspace",
                Revision = 0
            };
            s.People.Add(new() { Email = Norm(user.Email), Role = "owner", Issuer = user.Issuer, Subject = user.Subject });
            Commit(next => next[s.Id] = s);
            return new ScopeInfo(s.Id, s.Name, s.Revision);
        }
    }

    public IReadOnlyList<SharedCollectionInfo> List(User user)
    {
        lock (gate)
            return all.Values.Where(s => s.Kind == "shared" || string.IsNullOrEmpty(s.Kind)).Select(s => (s, p: Find(s, user))).Where(x => x.p != null)
                .Select(x => new SharedCollectionInfo(x.s.Id, x.s.Name, x.p!.Role)).ToList();
    }

    public void Invite(User user, string id, string email)
    {
        email = Norm(email);
        CheckInvite(email);
        lock (gate)
        {
            var s = Get(user, id, owner: true);
            if (s.People.Any(p => p.Email == email)) return; // already invited or a member
            var by = Find(s, user)!.Email;
            Edit(id, e => { e.People.Add(new() { Email = email, InvitedBy = by }); return true; });
        }
    }

    public IReadOnlyList<Member> Members(User user, string id)
    {
        lock (gate) return Get(user, id).People.Select(p => new Member(p.Email, p.Subject == null ? "invited" : p.Role)).ToList();
    }

    public IReadOnlyList<Invitation> Invitations(User user)
    {
        if (!user.EmailVerified) return [];
        lock (gate)
            return all.Values.Where(s => Find(s, user) == null && Open(s, user) != null)
                .Select(s => new Invitation(s.Id, s.Name, Open(s, user)!.InvitedBy ?? "")).ToList();
    }

    public void Accept(User user, string id)
    {
        lock (gate)
        {
            var s = all.GetValueOrDefault(id);
            if (s != null && Find(s, user) != null) return; // already a member
            if (s == null || !user.EmailVerified || Open(s, user) == null) throw new AccessDeniedException("No such invite.");
            Edit(id, e => { var seat = Open(e, user)!; seat.Issuer = user.Issuer; seat.Subject = user.Subject; return true; });
        }
    }

    public void Decline(User user, string id)
    {
        lock (gate)
        {
            var s = all.GetValueOrDefault(id);
            if (s == null || !user.EmailVerified || Open(s, user) is not { } seat) throw new AccessDeniedException("No such invite.");
            Edit(id, e => { e.People.RemoveAll(x => x.Subject == null && x.Email == seat.Email); return true; });
        }
    }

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
            if (since > 0 && since < s.CompactedRevision)
                return new(s.Revision, [], FullResyncRequired: true);

            return new(s.Revision, s.Items.Values.Where(i => i.Revision > since).ToList());
        }
    }

    public PushResult? Receipt(User user, string id, string key)
    {
        lock (gate) return Get(user, id).Receipts.FirstOrDefault(r => r.Key == key)?.Result;
    }

    public PushResult Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null)
    {
        lock (gate)
        {
            var shared = Get(user, id);
            if (shared.Kind != "personal" && changes.Any(ch => ch.Environment != null || ch.Globals != null))
                throw new InvalidInputException("Environments and globals can only be synced to a personal workspace.");

            if (key != null && shared.Receipts.FirstOrDefault(r => r.Key == key) is { } seen) return seen.Result; // sent again: same answer, nothing changes
            var by = Find(shared, user)!.Email; // shown to teammates as who changed it (#65)
            Check(changes, caps);

            var ok = new List<RemoteItem>();
            var bad = new List<RemoteItem>();
            var copy = Edit(id, s =>
            {
                var before = Size(s);
                foreach (var ch in changes)
                {
                    var cur = s.Items.GetValueOrDefault(ch.Id);
                    if ((cur?.Revision ?? 0) != ch.BaseRevision) { bad.Add(cur ?? new RemoteItem(ch.Id, 0, null)); continue; }
                    var item = new RemoteItem(ch.Id, ++s.Revision, ch.Request, ch.Folder, by, ch.Collection, ch.Environment, ch.Globals);
                    s.Items[ch.Id] = item;
                    if (item.Request == null && item.Folder == null && item.Collection == null && item.Environment == null && item.Globals == null) s.TombstoneDates[ch.Id] = DateTime.UtcNow;
                    else s.TombstoneDates.Remove(ch.Id);
                    ok.Add(item with { Request = null, Folder = null, Collection = null, Environment = null, Globals = null });
                }
                // Thrown on the copy, so nothing is applied or written.
                if (Size(s) is var after && after > caps.MaxCollectionBytes && after > before) throw CollectionFull(s.Name, after, caps);
                if (ok.Count == 0) return false; // all-conflict pushes change nothing and write nothing
                if (key != null)
                {
                    s.Receipts.Add(new(key, new(s.Revision, ok, []))); // ids and revisions only: conflicts are found again by the next sync
                    if (s.Receipts.Count > MaxReceipts) s.Receipts.RemoveRange(0, s.Receipts.Count - MaxReceipts);
                }
                return true;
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

    // A seat matches its user key and nothing else, so a changed address keeps the seat (ADR 0033, point 9). An open
    // invite gives nothing until it is accepted.
    static Person? Find(Shared s, User user) => s.People.FirstOrDefault(x => x.Subject == user.Subject && x.Issuer == user.Issuer);

    // The open invite to the caller's address; the caller checks the address is verified.
    static Person? Open(Shared s, User user) => s.People.FirstOrDefault(x => x.Subject == null && x.Email == Norm(user.Email));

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
        if (json.Length > caps.MaxStoreBytes && json.Length > storeBytes) throw StoreFull(caps);
        Write(json);
        all = next;
        storeBytes = json.Length;
    }

    // ponytail: re-serialises the collection on every push (the store is rewritten whole anyway); cache item sizes if pushes get slow.
    static long Size(Shared s) => s.Items.Values.Sum(Size);

    // The rules below are shared with PgSharedStore, so both stores refuse the same pushes with the same words.

    /// <summary>Bytes an item counts for against the caps: its JSON as stored.</summary>
    internal static long Size(RemoteItem item) => JsonSerializer.SerializeToUtf8Bytes(item).Length;
    static string Mb(long bytes) => $"{bytes / 1_000_000.0:0.#} MB";

    internal static string Norm(string email) => (email ?? "").Trim().ToLowerInvariant();

    /// <summary>Refuses a malformed change or one item over the request cap, before anything is looked at.</summary>
    internal static void Check(IReadOnlyList<ItemChange> changes, StoreLimits caps)
    {
        foreach (var ch in changes)
        {
            var kinds = (ch.Request != null ? 1 : 0) + (ch.Folder != null ? 1 : 0) + (ch.Collection != null ? 1 : 0)
                + (ch.Environment != null ? 1 : 0) + (ch.Globals != null ? 1 : 0);
            if (string.IsNullOrEmpty(ch.Id) || kinds > 1
                || (ch.Request != null && ch.Request.Id != ch.Id)
                || (ch.Folder != null && ch.Folder.Id != ch.Id)
                || (ch.Collection != null && ch.Collection.Id != ch.Id)
                || (ch.Environment != null && ch.Environment.Id != ch.Id))
                throw new InvalidInputException("A change needs an id matching its request, folder, collection, or environment (and not more than one).");
        }
        foreach (var ch in changes.Where(c => c.Request != null || c.Folder != null || c.Collection != null || c.Environment != null || c.Globals != null))
            if (Size(new RemoteItem(ch.Id, 0, ch.Request, ch.Folder, null, ch.Collection, ch.Environment, ch.Globals)) is var size && size > caps.MaxRequestBytes)
                throw new TooLargeException($"\"{ch.Request?.Name ?? ch.Folder?.Name ?? ch.Collection?.Name ?? ch.Environment?.Name ?? "Globals"}\" is {Mb(size)} with its saved responses; the server takes at most {Mb(caps.MaxRequestBytes)} per request. Delete saved responses or shorten the body.");
    }

    internal static TooLargeException CollectionFull(string name, long bytes, StoreLimits caps) =>
        new($"This would make \"{name}\" {Mb(bytes)}; the server takes at most {Mb(caps.MaxCollectionBytes)} per collection. Delete saved responses or requests you no longer need.");

    internal static TooLargeException StoreFull(StoreLimits caps) =>
        new($"The sharing server is full ({Mb(caps.MaxStoreBytes)} in all). Ask its administrator to raise Data:MaxStoreBytes.");

    internal static void CheckInvite(string email)
    {
        if (!email.Contains('@') || email.Length < 3) throw new InvalidInputException("Enter a valid email address.");
    }

    internal static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidInputException("A collection needs a name.");
    }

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
        Ghostman.Core.Storage.SafeMove.Over(tmp, path);
    }

    static readonly JsonSerializerOptions jsonOptions = new() { PropertyNameCaseInsensitive = true };

    public void Backup(string filePath)
    {
        var backup = Snapshot();
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }

    /// <summary>The whole store in the backup format both stores share; what <c>import</c> copies into PostgreSQL (ADR 0046, point 9).</summary>
    public StoreBackupData Snapshot()
    {
        StoreBackupData backup;
        lock (gate)
        {
            backup = new StoreBackupData();
            var userMap = new Dictionary<(string Issuer, string Subject), Guid>();

            foreach (var s in all.Values)
            {
                foreach (var p in s.People)
                {
                    if (p.Issuer != null && p.Subject != null && !userMap.ContainsKey((p.Issuer, p.Subject)))
                    {
                        var uid = Guid.NewGuid();
                        userMap[(p.Issuer, p.Subject)] = uid;
                        backup.Users.Add(new UserBackup
                        {
                            Id = uid,
                            Issuer = p.Issuer,
                            Subject = p.Subject,
                            Email = p.Email,
                            CreatedAt = DateTime.UtcNow
                        });
                    }
                }
            }

            foreach (var s in all.Values)
            {
                var isGuid = Guid.TryParse(s.Id, out var scopeId);
                if (!isGuid) scopeId = Guid.NewGuid();

                var sb = new ScopeBackup
                {
                    Id = scopeId,
                    StringId = isGuid ? null : s.Id,
                    Kind = s.Kind,
                    Name = s.Name,
                    Revision = s.Revision,
                    CompactedRevision = s.CompactedRevision,
                    Bytes = Size(s),
                    CreatedAt = DateTime.UtcNow
                };

                foreach (var p in s.People)
                {
                    Guid? uid = null;
                    if (p.Issuer != null && p.Subject != null && userMap.TryGetValue((p.Issuer, p.Subject), out var u))
                        uid = u;

                    sb.Members.Add(new MemberBackup
                    {
                        Email = p.Email,
                        Role = p.Role,
                        UserId = uid,
                        InvitedBy = p.InvitedBy,
                        AddedAt = DateTime.UtcNow
                    });
                }

                foreach (var item in s.Items.Values)
                {
                    var kind = item.Request != null ? "request" :
                               item.Folder != null ? "folder" :
                               item.Collection != null ? "collection" :
                               item.Environment != null ? "environment" :
                               item.Globals != null ? "globals" : "deleted";
                    var body = item.Request != null ? JsonSerializer.Serialize(item.Request) :
                               item.Folder != null ? JsonSerializer.Serialize(item.Folder) :
                               item.Collection != null ? JsonSerializer.Serialize(item.Collection) :
                               item.Environment != null ? JsonSerializer.Serialize(item.Environment) :
                               item.Globals != null ? JsonSerializer.Serialize(item.Globals) : null;
                    sb.Items.Add(new ItemBackup
                    {
                        Id = item.Id,
                        Kind = kind,
                        Revision = item.Revision,
                        Body = body,
                        Bytes = (int)Size(item),
                        UpdatedBy = item.UpdatedBy,
                        // A tombstone keeps its age, so compaction (ADR 0053) still counts from the delete.
                        UpdatedAt = s.TombstoneDates.TryGetValue(item.Id, out var deleted) ? deleted : DateTime.UtcNow
                    });
                }

                foreach (var rc in s.Receipts)
                {
                    sb.Receipts.Add(new ReceiptBackup
                    {
                        Key = rc.Key,
                        Result = JsonSerializer.Serialize(rc.Result),
                        CreatedAt = DateTime.UtcNow
                    });
                }

                backup.Scopes.Add(sb);
            }
        }
        return backup;
    }

    public void Restore(string filePath)
    {
        var json = File.ReadAllText(filePath);
        var backup = JsonSerializer.Deserialize<StoreBackupData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid backup file.");

        var usersById = backup.Users.ToDictionary(u => u.Id);
        var restored = new Dictionary<string, Shared>();

        foreach (var sb in backup.Scopes)
        {
            var id = sb.StringId ?? sb.Id.ToString("N");
            var s = new Shared
            {
                Id = id,
                Kind = sb.Kind ?? "shared",
                Name = sb.Name,
                Revision = sb.Revision,
                CompactedRevision = sb.CompactedRevision
            };

            foreach (var m in sb.Members)
            {
                var p = new Person
                {
                    Email = Norm(m.Email),
                    Role = m.Role,
                    InvitedBy = m.InvitedBy
                };
                if (m.UserId.HasValue && usersById.TryGetValue(m.UserId.Value, out var u))
                {
                    p.Issuer = u.Issuer;
                    p.Subject = u.Subject;
                }
                s.People.Add(p);
            }

            foreach (var i in sb.Items)
            {
                RemoteItem item;
                if (i.Kind == "request" && !string.IsNullOrEmpty(i.Body))
                    item = new RemoteItem(i.Id, i.Revision, JsonSerializer.Deserialize<RequestDef>(i.Body), null, i.UpdatedBy);
                else if (i.Kind == "folder" && !string.IsNullOrEmpty(i.Body))
                    item = new RemoteItem(i.Id, i.Revision, null, JsonSerializer.Deserialize<Folder>(i.Body), i.UpdatedBy);
                else if (i.Kind == "collection" && !string.IsNullOrEmpty(i.Body))
                    item = new RemoteItem(i.Id, i.Revision, null, null, i.UpdatedBy, JsonSerializer.Deserialize<CollectionDef>(i.Body, jsonOptions));
                else if (i.Kind == "environment" && !string.IsNullOrEmpty(i.Body))
                    item = new RemoteItem(i.Id, i.Revision, null, null, i.UpdatedBy, null, JsonSerializer.Deserialize<EnvironmentDef>(i.Body, jsonOptions));
                else if (i.Kind == "globals" && !string.IsNullOrEmpty(i.Body))
                    item = new RemoteItem(i.Id, i.Revision, null, null, i.UpdatedBy, null, null, JsonSerializer.Deserialize<GlobalsDef>(i.Body, jsonOptions));
                else
                    item = new RemoteItem(i.Id, i.Revision, null, null, i.UpdatedBy);

                if (item.Request == null && item.Folder == null && item.Collection == null && item.Environment == null && item.Globals == null)
                    s.TombstoneDates[i.Id] = i.UpdatedAt;

                s.Items[i.Id] = item;
            }

            foreach (var r in sb.Receipts)
            {
                var result = JsonSerializer.Deserialize<PushResult>(r.Result, jsonOptions);
                if (result != null)
                    s.Receipts.Add(new PushReceipt(r.Key, result));
            }

            restored[s.Id] = s;
        }

        lock (gate)
        {
            Commit(next =>
            {
                next.Clear();
                foreach (var kv in restored)
                    next[kv.Key] = kv.Value;
            });
        }
    }

    public AccountExport ExportAccount(User user)
    {
        lock (gate)
        {
            var owned = all.Values
                .Where(s => Find(s, user)?.Role == "owner")
                .OrderBy(s => s.Name)
                .Select(s => new AccountCollectionExport(
                    s.Id,
                    s.Name,
                    s.Items.Values.Where(i => i.Folder != null).Select(i => i.Folder!).ToList(),
                    s.Items.Values.Where(i => i.Request != null).Select(i => i.Request!).ToList()
                )).ToList();

            return new AccountExport(Norm(user.Email), DateTime.UtcNow, owned);
        }
    }

    public void DeleteAccount(User user)
    {
        lock (gate)
        {
            Commit(next =>
            {
                var userNormEmail = Norm(user.Email);
                foreach (var s in next.Values.ToList())
                {
                    var me = Find(s, user);
                    if (me != null)
                    {
                        if (me.Role == "owner")
                        {
                            var others = s.People.Where(p => p != me).ToList();
                            var nextOwner = others.FirstOrDefault(p => p.Subject != null && p.Role == "editor")
                                ?? others.FirstOrDefault(p => p.Role == "editor");

                            if (nextOwner != null)
                            {
                                nextOwner.Role = "owner";
                                s.People.Remove(me);
                            }
                            else
                            {
                                next.Remove(s.Id);
                            }
                        }
                        else
                        {
                            s.People.Remove(me);
                        }
                    }

                    // Also remove any unaccepted invites for this user's email
                    s.People.RemoveAll(p => p.Subject == null && p.Email == userNormEmail);
                }
            });
        }
    }

    public int CompactTombstones(TimeSpan retention)
    {
        var cutoff = DateTime.UtcNow - retention;
        var totalDeleted = 0;
        lock (gate)
        {
            Commit(next =>
            {
                foreach (var s in next.Values)
                {
                    var tombstonesToDelete = s.Items.Values
                        .Where(i => i.Request == null && i.Folder == null && i.Collection == null && i.Environment == null && i.Globals == null)
                        .Where(i => !s.TombstoneDates.TryGetValue(i.Id, out var dt) || dt <= cutoff)
                        .ToList();

                    if (tombstonesToDelete.Count > 0)
                    {
                        var maxRev = tombstonesToDelete.Max(i => i.Revision);
                        s.CompactedRevision = Math.Max(s.CompactedRevision, maxRev);

                        foreach (var t in tombstonesToDelete)
                        {
                            s.Items.Remove(t.Id);
                            s.TombstoneDates.Remove(t.Id);
                            totalDeleted++;
                        }
                    }
                }
            });
        }
        return totalDeleted;
    }
}

/// <summary>The answer the server gave to a push, kept under its idempotency key (ADR 0049).</summary>
public record PushReceipt(string Key, PushResult Result);
