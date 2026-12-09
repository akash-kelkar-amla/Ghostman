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

    public Task<string> Create(User user, string name, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StoreRules.CheckName(name);
        lock (gate)
        {
            StoreRules.CheckOwnedCount(all.Values.Count(x => x.Kind == "shared" && Find(x, user)?.Role == "owner"), caps);
            var s = new Shared { Id = Guid.NewGuid().ToString("N"), Name = name.Trim() };
            s.People.Add(new() { Email = StoreRules.Norm(user.Email), Role = "owner", Issuer = user.Issuer, Subject = user.Subject });
            Commit(next => next[s.Id] = s);
            return Task.FromResult(s.Id);
        }
    }

    public Task<ScopeInfo> EnsurePersonalScope(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var existing = all.Values.FirstOrDefault(s => s.Kind == "personal" && Find(s, user)?.Role == "owner");
            if (existing != null)
                return Task.FromResult(new ScopeInfo(existing.Id, existing.Name, existing.Revision));

            var id = Guid.NewGuid().ToString("N");
            var s = new Shared
            {
                Id = id,
                Kind = "personal",
                Name = "Personal Workspace",
                Revision = 0
            };
            s.People.Add(new() { Email = StoreRules.Norm(user.Email), Role = "owner", Issuer = user.Issuer, Subject = user.Subject });
            Commit(next => next[s.Id] = s);
            return Task.FromResult(new ScopeInfo(s.Id, s.Name, s.Revision));
        }
    }

    public Task<IReadOnlyList<SharedCollectionInfo>> List(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<IReadOnlyList<SharedCollectionInfo>>(
                all.Values.Where(s => s.Kind == "shared" || string.IsNullOrEmpty(s.Kind)).Select(s => (s, p: Find(s, user))).Where(x => x.p != null)
                    .Select(x => new SharedCollectionInfo(x.s.Id, x.s.Name, x.p!.Role)).ToList());
    }

    public Task Invite(User user, string id, string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        email = StoreRules.Norm(email);
        StoreRules.CheckInvite(email);
        lock (gate)
        {
            var s = Get(user, id, owner: true);
            if (s.People.Any(p => p.Email == email)) return Task.CompletedTask; // already invited or a member
            StoreRules.CheckInviteCaps(s.People.Count, all.Values.Count(x => x.People.Any(p => p.Subject == null && p.Email == email)), caps);
            var by = Find(s, user)!.Email;
            Edit(id, e => { e.People.Add(new() { Email = email, InvitedBy = by }); return true; });
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Member>> Members(User user, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<IReadOnlyList<Member>>(
                Get(user, id).People.Select(p => new Member(p.Email, p.Subject == null ? "invited" : p.Role)).ToList());
    }

    public Task<IReadOnlyList<Invitation>> Invitations(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!user.EmailVerified) return Task.FromResult<IReadOnlyList<Invitation>>([]);
        lock (gate)
            return Task.FromResult<IReadOnlyList<Invitation>>(
                all.Values.Where(s => Find(s, user) == null && Open(s, user) != null)
                    .Select(s => new Invitation(s.Id, s.Name, Open(s, user)!.InvitedBy ?? "")).ToList());
    }

    public Task Accept(User user, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var s = all.GetValueOrDefault(id);
            if (s != null && Find(s, user) != null) return Task.CompletedTask; // already a member
            if (s == null || !user.EmailVerified || Open(s, user) == null) throw new AccessDeniedException("No such invite.");
            Edit(id, e => { var seat = Open(e, user)!; seat.Issuer = user.Issuer; seat.Subject = user.Subject; return true; });
        }
        return Task.CompletedTask;
    }

    public Task Decline(User user, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var s = all.GetValueOrDefault(id);
            if (s == null || !user.EmailVerified || Open(s, user) is not { } seat) throw new AccessDeniedException("No such invite.");
            Edit(id, e => { e.People.RemoveAll(x => x.Subject == null && x.Email == seat.Email); return true; });
        }
        return Task.CompletedTask;
    }

    public Task RemoveMember(User user, string id, string? email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var s = Get(user, id);
            var me = Find(s, user)!;
            var p = email == null ? me : s.People.FirstOrDefault(x => x.Email == StoreRules.Norm(email));
            if (p != me && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that."); // anyone may leave
            if (p == null) return Task.CompletedTask;
            if (p.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
            Edit(id, e => { e.People.RemoveAll(x => x.Email == p.Email); return true; });
        }
        return Task.CompletedTask;
    }

    public Task Delete(User user, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate) { Get(user, id, owner: true); Commit(next => next.Remove(id)); }
        return Task.CompletedTask;
    }

    public Task<ChangeSet> Pull(User user, string id, long since, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var s = Get(user, id);
            if (StoreRules.ShouldFullResync(since, s.CompactedRevision))
                return Task.FromResult(new ChangeSet(s.Revision, [], FullResyncRequired: true));

            return Task.FromResult(new ChangeSet(s.Revision, s.Items.Values.Where(i => i.Revision > since).ToList()));
        }
    }

    public Task<PushResult?> Receipt(User user, string id, string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StoreRules.CheckKey(key);
        lock (gate) return Task.FromResult(Get(user, id).Receipts.FirstOrDefault(r => r.Key == key)?.Result);
    }

    public Task<PushResult> Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StoreRules.CheckKey(key);
        lock (gate)
        {
            var shared = Get(user, id);
            StoreRules.ValidateScopeItems(shared.Kind, changes);

            if (key != null && shared.Receipts.FirstOrDefault(r => r.Key == key) is { } seen) return Task.FromResult(seen.Result); // sent again: same answer, nothing changes
            var by = Find(shared, user)!.Email; // shown to teammates as who changed it (#65)
            StoreRules.Check(changes, caps);

            List<RemoteItem> ok = [];
            List<RemoteItem> bad = [];
            var copy = Edit(id, s =>
            {
                var before = Size(s);
                var rev = s.Revision;
                (ok, bad) = StoreRules.EvaluatePush(changes, by, ref rev, itemId => s.Items.GetValueOrDefault(itemId), (item, _) =>
                {
                    s.Items[item.Id] = item;
                    if (StoreRules.IsTombstone(item)) s.TombstoneDates[item.Id] = DateTime.UtcNow;
                    else s.TombstoneDates.Remove(item.Id);
                });
                s.Revision = rev;
                // Thrown on the copy, so nothing is applied or written.
                var after = Size(s);
                StoreRules.CheckCollectionCap(s.Name, before, after, caps);
                if (after > before) StoreRules.CheckOwnerCap(OwnedBytesBesides(s) + after, before, after, caps);
                if (ok.Count == 0) return false; // all-conflict pushes change nothing and write nothing
                if (StoreRules.CreateReceipt(s.Revision, ok, key) is { } receipt)
                {
                    s.Receipts.Add(new(key!, receipt));
                    if (s.Receipts.Count > MaxReceipts) s.Receipts.RemoveRange(0, s.Receipts.Count - MaxReceipts);
                }
                return true;
            });
            return Task.FromResult(new PushResult(copy.Revision, ok, bad));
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
    static Person? Open(Shared s, User user) => s.People.FirstOrDefault(x => x.Subject == null && x.Email == StoreRules.Norm(user.Email));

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
        if (json.Length > caps.MaxStoreBytes && json.Length > storeBytes) throw StoreRules.StoreFull(caps);
        Write(json);
        all = next;
        storeBytes = json.Length;
    }

    // Bytes of the other collections the owner of s owns. Caller holds the lock.
    long OwnedBytesBesides(Shared s)
    {
        if (s.People.FirstOrDefault(p => p.Role == "owner") is not { Subject: not null } owner) return 0;
        return all.Values.Where(x => x.Id != s.Id && x.People.Any(p => p.Role == "owner" && p.Issuer == owner.Issuer && p.Subject == owner.Subject)).Sum(Size);
    }

    // ponytail: re-serialises the collection on every push (the store is rewritten whole anyway); cache item sizes if pushes get slow.
    static long Size(Shared s) => s.Items.Values.Sum(StoreRules.Size);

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

    public async Task Backup(string filePath, CancellationToken ct = default)
    {
        var backup = Snapshot();
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(filePath, json, ct);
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
                    sb.Items.Add(new ItemBackup
                    {
                        Id = item.Id,
                        Kind = StoreRules.Kind(item),
                        Revision = item.Revision,
                        Body = StoreRules.Body(item),
                        Bytes = (int)StoreRules.Size(item),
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

    public async Task Restore(string filePath, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(filePath, ct);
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
                    Email = StoreRules.Norm(m.Email),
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
                var item = StoreRules.DeserializeItem(i.Id, i.Revision, i.Kind, i.Body, i.UpdatedBy);
                if (StoreRules.IsTombstone(item))
                    s.TombstoneDates[i.Id] = i.UpdatedAt;

                s.Items[i.Id] = item;
            }

            foreach (var r in sb.Receipts)
            {
                var result = JsonSerializer.Deserialize<PushResult>(r.Result, StoreRules.JsonOptions);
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

    public Task<AccountExport> ExportAccount(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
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

            return Task.FromResult(new AccountExport(StoreRules.Norm(user.Email), DateTime.UtcNow, owned));
        }
    }

    public Task DeleteAccount(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Commit(next =>
            {
                var userNormEmail = StoreRules.Norm(user.Email);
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
        return Task.CompletedTask;
    }

    public Task<int> CompactTombstones(TimeSpan retention, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var cutoff = DateTime.UtcNow - retention;
        var totalDeleted = 0;
        lock (gate)
        {
            Commit(next =>
            {
                foreach (var s in next.Values)
                {
                    var tombstonesToDelete = s.Items.Values
                        .Where(StoreRules.IsTombstone)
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
        return Task.FromResult(totalDeleted);
    }
}

/// <summary>The answer the server gave to a push, kept under its idempotency key (ADR 0049).</summary>
public record PushReceipt(string Key, PushResult Result);
