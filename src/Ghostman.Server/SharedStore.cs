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

    string? TeamsPath => path == null ? null : path + ".teams.json";

    class TeamMemberRecord
    {
        public string UserKey { get; set; } = "";
        public string Issuer { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Email { get; set; } = "";
        public string Role { get; set; } = "member";
        public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

        public TeamMemberRecord Copy() => new()
        {
            UserKey = UserKey, Issuer = Issuer, Subject = Subject, Email = Email, Role = Role, JoinedAt = JoinedAt
        };
    }

    class TeamInvitationRecord
    {
        public string Email { get; set; } = "";
        public string Role { get; set; } = "member";
        public string InvitedBy { get; set; } = "";
        public DateTime InvitedAt { get; set; } = DateTime.UtcNow;

        public TeamInvitationRecord Copy() => new()
        {
            Email = Email, Role = Role, InvitedBy = InvitedBy, InvitedAt = InvitedAt
        };
    }

    class CollectionTeamShareRecord
    {
        public string CollectionId { get; set; } = "";
        public string Role { get; set; } = "editor";
        public string SharedBy { get; set; } = "";
        public DateTime SharedAt { get; set; } = DateTime.UtcNow;

        public CollectionTeamShareRecord Copy() => new()
        {
            CollectionId = CollectionId, Role = Role, SharedBy = SharedBy, SharedAt = SharedAt
        };
    }

    class TeamRecord
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string CreatedBy { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public List<TeamMemberRecord> Members { get; set; } = new();
        public List<TeamInvitationRecord> Invitations { get; set; } = new();
        public List<CollectionTeamShareRecord> CollectionShares { get; set; } = new();
        public Dictionary<string, List<string>> CustomRoles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public TeamRecord Copy() => new()
        {
            Id = Id, Name = Name, CreatedBy = CreatedBy, CreatedAt = CreatedAt,
            Members = Members.Select(m => m.Copy()).ToList(),
            Invitations = Invitations.Select(i => i.Copy()).ToList(),
            CollectionShares = CollectionShares.Select(c => c.Copy()).ToList(),
            CustomRoles = CustomRoles.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value), StringComparer.OrdinalIgnoreCase)
        };
    }

    readonly object gate = new();
    readonly StoreLimits caps = limits ?? StoreLimits.Default;
    Dictionary<string, Shared> all = Load(path, legacyIssuer);
    Dictionary<string, TeamRecord> teams = LoadTeams(path == null ? null : path + ".teams.json");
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
        {
            var result = new List<SharedCollectionInfo>();
            foreach (var s in all.Values.Where(s => s.Kind == "shared" || string.IsNullOrEmpty(s.Kind)))
            {
                var (effectiveRole, viaTeams, viaTeamIds) = EffectiveAccessWithIds(s, user);
                if (effectiveRole == null) continue;
                var perms = TeamRbac.ResolveCollectionPermissions(user, s.Id, effectiveRole);
                result.Add(new SharedCollectionInfo(
                    s.Id,
                    s.Name,
                    effectiveRole,
                    viaTeams.Count > 0 ? viaTeams : null,
                    perms,
                    viaTeamIds.Count > 0 ? viaTeamIds : null));
            }
            return Task.FromResult<IReadOnlyList<SharedCollectionInfo>>(result);
        }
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
            var me = Find(s, user);
            if (email == null || (me != null && StoreRules.Norm(email) == me.Email))
            {
                if (me == null) return Task.CompletedTask;
                if (me.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
                Edit(id, e => { e.People.RemoveAll(x => x.Email == me.Email); return true; });
                return Task.CompletedTask;
            }
            if (me?.Role != "owner") throw new AccessDeniedException("Only the owner can do that.");
            var p = s.People.FirstOrDefault(x => x.Email == StoreRules.Norm(email));
            if (p == null) return Task.CompletedTask;
            if (p.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
            Edit(id, e => { e.People.RemoveAll(x => x.Email == p.Email); return true; });
        }
        return Task.CompletedTask;
    }

    public Task Delete(User user, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Get(user, id, owner: true);
            Commit(next => next.Remove(id));
            CommitTeams(next =>
            {
                foreach (var t in next.Values)
                {
                    if (t.CollectionShares.Any(c => c.CollectionId == id))
                    {
                        var copy = t.Copy();
                        copy.CollectionShares.RemoveAll(c => c.CollectionId == id);
                        next[t.Id] = copy;
                    }
                }
            });
        }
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
            var shared = Get(user, id, act: "push");
            StoreRules.ValidateScopeItems(shared.Kind, changes);

            if (key != null && shared.Receipts.FirstOrDefault(r => r.Key == key) is { } seen) return Task.FromResult(seen.Result); // sent again: same answer, nothing changes
            var by = Find(shared, user)?.Email ?? StoreRules.Norm(user.Email); // shown to teammates as who changed it (#65)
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
    Shared Get(User user, string id, bool owner = false, string act = "read")
    {
        var s = all.GetValueOrDefault(id);
        var (effectiveRole, _) = s == null ? (null, []) : EffectiveAccess(s, user);
        if (s == null || effectiveRole == null) throw new AccessDeniedException("No such collection.");
        if (owner && effectiveRole != "owner") throw new AccessDeniedException("Only the owner can do that.");
        if (!TeamRbac.EnforceCollection(user, id, effectiveRole, "collection", act))
            throw new AccessDeniedException($"Your role \"{effectiveRole}\" does not allow {act} on this collection.");
        return s;
    }

    (string? EffectiveRole, List<string> ViaTeams) EffectiveAccess(Shared s, User user)
    {
        var (best, viaTeams, _) = EffectiveAccessWithIds(s, user);
        return (best, viaTeams);
    }

    (string? EffectiveRole, List<string> ViaTeams, List<string> ViaTeamIds) EffectiveAccessWithIds(Shared s, User user)
    {
        var direct = Find(s, user)?.Role;
        string? best = direct;
        var viaTeams = new List<string>();
        var viaTeamIds = new List<string>();
        foreach (var t in teams.Values)
        {
            var share = t.CollectionShares.FirstOrDefault(c => c.CollectionId == s.Id);
            if (share == null) continue;
            if (FindTeamMember(t, user) == null) continue;
            viaTeams.Add(t.Name);
            viaTeamIds.Add(t.Id);
            best = StoreRules.MaxCollectionRole(best, share.Role);
        }
        return (best, viaTeams, viaTeamIds);
    }

    static TeamMemberRecord? FindTeamMember(TeamRecord t, User user) =>
        t.Members.FirstOrDefault(m => m.Subject == user.Subject && m.Issuer == user.Issuer);

    static TeamInvitationRecord? FindTeamInvite(TeamRecord t, User user) =>
        t.Invitations.FirstOrDefault(i => i.Email == StoreRules.Norm(user.Email));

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

    static Dictionary<string, TeamRecord> LoadTeams(string? teamsPath) =>
        teamsPath != null && File.Exists(teamsPath)
            ? JsonSerializer.Deserialize<Dictionary<string, TeamRecord>>(File.ReadAllText(teamsPath)) ?? new()
            : new();

    void CommitTeams(Action<Dictionary<string, TeamRecord>> change)
    {
        var next = new Dictionary<string, TeamRecord>(teams);
        change(next);
        if (TeamsPath is { } tp)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(next);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(tp))!);
            var tmp = tp + ".tmp";
            File.WriteAllBytes(tmp, json);
            Ghostman.Core.Storage.SafeMove.Over(tmp, tp);
        }
        teams = next;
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
        await backup.WriteTo(filePath, ct);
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

            foreach (var t in teams.Values)
            {
                var teamGuid = Guid.TryParse(t.Id, out var tg) ? tg : Guid.NewGuid();
                var tb = new TeamBackup
                {
                    Id = teamGuid,
                    Name = t.Name,
                    CreatedBy = t.CreatedBy,
                    CreatedAt = t.CreatedAt
                };
                foreach (var m in t.Members)
                {
                    if (!userMap.TryGetValue((m.Issuer, m.Subject), out var uid))
                    {
                        uid = Guid.NewGuid();
                        userMap[(m.Issuer, m.Subject)] = uid;
                        backup.Users.Add(new UserBackup
                        {
                            Id = uid, Issuer = m.Issuer, Subject = m.Subject, Email = m.Email, CreatedAt = m.JoinedAt
                        });
                    }
                    tb.Members.Add(new TeamMemberBackup
                    {
                        UserId = uid, UserKey = m.UserKey, Email = m.Email, Role = m.Role, JoinedAt = m.JoinedAt
                    });
                }
                foreach (var inv in t.Invitations)
                    tb.Invitations.Add(new TeamInvitationBackup { Email = inv.Email, Role = inv.Role, InvitedBy = inv.InvitedBy, InvitedAt = inv.InvitedAt });
                foreach (var cs in t.CollectionShares)
                {
                    var colId = Guid.TryParse(cs.CollectionId, out var cg) ? cg : Guid.Empty;
                    if (colId != Guid.Empty)
                        tb.CollectionShares.Add(new CollectionTeamShareBackup { CollectionId = colId, Role = cs.Role, SharedBy = cs.SharedBy, SharedAt = cs.SharedAt });
                }
                foreach (var cr in t.CustomRoles)
                    tb.CustomRoles.Add(new TeamRoleBackup { RoleName = cr.Key, Permissions = new(cr.Value) });
                backup.Teams.Add(tb);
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

        var restoredTeams = new Dictionary<string, TeamRecord>();
        foreach (var tb in backup.Teams)
        {
            var tid = tb.Id.ToString("N");
            var tr = new TeamRecord
            {
                Id = tid,
                Name = tb.Name,
                CreatedBy = tb.CreatedBy,
                CreatedAt = tb.CreatedAt
            };
            foreach (var m in tb.Members)
            {
                if (!usersById.TryGetValue(m.UserId, out var u)) continue;
                tr.Members.Add(new TeamMemberRecord
                {
                    UserKey = m.UserKey, Issuer = u.Issuer, Subject = u.Subject, Email = StoreRules.Norm(m.Email), Role = m.Role, JoinedAt = m.JoinedAt
                });
            }
            foreach (var inv in tb.Invitations)
                tr.Invitations.Add(new TeamInvitationRecord { Email = StoreRules.Norm(inv.Email), Role = string.IsNullOrWhiteSpace(inv.Role) ? "member" : inv.Role, InvitedBy = inv.InvitedBy, InvitedAt = inv.InvitedAt });
            foreach (var cs in tb.CollectionShares)
                tr.CollectionShares.Add(new CollectionTeamShareRecord { CollectionId = cs.CollectionId.ToString("N"), Role = cs.Role, SharedBy = cs.SharedBy, SharedAt = cs.SharedAt });
            foreach (var cr in tb.CustomRoles)
                tr.CustomRoles[cr.RoleName] = new List<string>(cr.Permissions);
            restoredTeams[tid] = tr;
        }

        lock (gate)
        {
            Commit(next =>
            {
                next.Clear();
                foreach (var kv in restored)
                    next[kv.Key] = kv.Value;
            });
            CommitTeams(next =>
            {
                next.Clear();
                foreach (var kv in restoredTeams)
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

            var myTeams = teams.Values
                .Select(t => (Team: t, Me: FindTeamMember(t, user)))
                .Where(x => x.Me != null)
                .OrderBy(x => x.Team.Name)
                .Select(x => new AccountTeamExport(x.Team.Id, x.Team.Name, x.Me!.Role, x.Me.JoinedAt))
                .ToList();

            return Task.FromResult(new AccountExport(StoreRules.Norm(user.Email), DateTime.UtcNow, owned, myTeams));
        }
    }

    public Task DeleteAccount(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            // Changes copies, so a failed write leaves memory as it was (#231).
            Commit(next =>
            {
                var userNormEmail = StoreRules.Norm(user.Email);
                foreach (var old in next.Values.ToList())
                {
                    if (Find(old, user) == null && !old.People.Any(p => p.Subject == null && p.Email == userNormEmail)) continue;
                    var s = old.Copy();
                    var me = Find(s, user);
                    if (me?.Role == "owner")
                    {
                        // Only a bound editor takes over: an open invite would make whoever accepts it the owner (#231).
                        var nextOwner = s.People.FirstOrDefault(p => p != me && p.Subject != null && p.Role == "editor");
                        if (nextOwner == null) { next.Remove(s.Id); continue; }
                        nextOwner.Role = "owner";
                    }
                    if (me != null) s.People.Remove(me);
                    // Also remove any unaccepted invites for this user's email
                    s.People.RemoveAll(p => p.Subject == null && p.Email == userNormEmail);
                    next[s.Id] = s;
                }
            });
            CommitTeams(next =>
            {
                var userNormEmail = StoreRules.Norm(user.Email);
                foreach (var old in next.Values.ToList())
                {
                    var me = FindTeamMember(old, user);
                    var hasInvite = old.Invitations.Any(i => i.Email == userNormEmail);
                    if (me == null && !hasInvite) continue;

                    var t = old.Copy();
                    var tMe = FindTeamMember(t, user);
                    if (tMe?.Role == "owner")
                    {
                        var nextOwner = t.Members
                            .Where(m => m != tMe && string.Equals(m.Role, "admin", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(m => m.JoinedAt)
                            .FirstOrDefault()
                            ?? t.Members
                            .Where(m => m != tMe)
                            .OrderBy(m => m.JoinedAt)
                            .FirstOrDefault();
                        if (nextOwner == null)
                        {
                            next.Remove(t.Id);
                            continue;
                        }
                        nextOwner.Role = "owner";
                    }
                    if (tMe != null) t.Members.Remove(tMe);
                    t.Invitations.RemoveAll(i => i.Email == userNormEmail);
                    next[t.Id] = t;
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
                foreach (var old in next.Values.ToList())
                {
                    var tombstonesToDelete = old.Items.Values
                        .Where(StoreRules.IsTombstone)
                        .Where(i => !old.TombstoneDates.TryGetValue(i.Id, out var dt) || dt <= cutoff)
                        .ToList();

                    if (tombstonesToDelete.Count > 0)
                    {
                        var s = old.Copy(); // a failed write leaves memory as it was (#231)
                        var maxRev = tombstonesToDelete.Max(i => i.Revision);
                        s.CompactedRevision = Math.Max(s.CompactedRevision, maxRev);

                        foreach (var t in tombstonesToDelete)
                        {
                            s.Items.Remove(t.Id);
                            s.TombstoneDates.Remove(t.Id);
                            totalDeleted++;
                        }
                        next[s.Id] = s;
                    }
                }
            });
        }
        return Task.FromResult(totalDeleted);
    }

    // ---- Teams (ADRs 0071-0074) ----

    public Task<TeamInfo> CreateTeam(User user, string name, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StoreRules.CheckTeamName(name);
        lock (gate)
        {
            var userTeamCount = teams.Values.Count(t => FindTeamMember(t, user) != null);
            StoreRules.CheckUserTeamCount(userTeamCount, caps);
            var id = Guid.NewGuid().ToString("N");
            var createdAt = DateTime.UtcNow;
            var createdBy = TeamRbac.UserKey(user);
            var t = new TeamRecord
            {
                Id = id,
                Name = name.Trim(),
                CreatedBy = createdBy,
                CreatedAt = createdAt,
                Members =
                [
                    new TeamMemberRecord
                    {
                        UserKey = createdBy,
                        Issuer = user.Issuer,
                        Subject = user.Subject,
                        Email = StoreRules.Norm(user.Email),
                        Role = "owner",
                        JoinedAt = createdAt
                    }
                ]
            };
            CommitTeams(next => next[id] = t);
            var perms = TeamRbac.ResolveTeamPermissions(user, id, "owner", null);
            return Task.FromResult(new TeamInfo(id, t.Name, "owner", createdAt, createdBy, perms));
        }
    }

    public Task<IReadOnlyList<TeamInfo>> ListTeams(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var list = new List<TeamInfo>();
            foreach (var t in teams.Values.OrderBy(x => x.CreatedAt))
            {
                var me = FindTeamMember(t, user);
                if (me == null) continue;
                var custom = CustomRoleDict(t);
                var perms = TeamRbac.ResolveTeamPermissions(user, t.Id, me.Role, custom);
                list.Add(new TeamInfo(t.Id, t.Name, me.Role, t.CreatedAt, t.CreatedBy, perms));
            }
            return Task.FromResult<IReadOnlyList<TeamInfo>>(list);
        }
    }

    public Task RenameTeam(User user, string teamId, string name, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StoreRules.CheckTeamName(name);
        lock (gate)
        {
            var (t, me) = GetTeam(user, teamId, "team", "share");
            var copy = t.Copy();
            copy.Name = name.Trim();
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task DeleteTeam(User user, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            GetTeam(user, teamId, "team", "delete");
            CommitTeams(next => next.Remove(teamId));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TeamMember>> TeamMembers(User user, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var (t, _) = GetTeam(user, teamId, "team", "read");
            var list = t.Members.Select(m => new TeamMember(m.Email, m.Role, m.JoinedAt))
                .Concat(t.Invitations.Select(i => new TeamMember(i.Email, "invited", null)))
                .ToList();
            return Task.FromResult<IReadOnlyList<TeamMember>>(list);
        }
    }

    public Task InviteTeamMember(User user, string teamId, string email, string? role = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        email = StoreRules.Norm(email);
        StoreRules.CheckInvite(email);
        var normalizedRole = string.IsNullOrWhiteSpace(role) ? "member" : role.Trim().ToLowerInvariant();
        lock (gate)
        {
            var (t, me) = GetTeam(user, teamId, "member", "invite");
            if (normalizedRole == "owner")
                throw new InvalidInputException("Cannot invite a member as owner.");
            if (normalizedRole is not ("admin" or "member") && !t.CustomRoles.ContainsKey(normalizedRole))
                throw new InvalidInputException($"Unknown team role \"{normalizedRole}\".");
            if (normalizedRole == "admin" && !TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "member", "manage_roles"))
                throw new AccessDeniedException("Only the team owner can invite admins.");
            if (normalizedRole != "member"
                && !TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "member", "manage_roles")
                && !TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "role", "manage_roles"))
                throw new AccessDeniedException("You do not have permission to assign roles on invite.");

            if (t.Members.Any(m => m.Email == email) || t.Invitations.Any(i => i.Email == email))
                return Task.CompletedTask;
            StoreRules.CheckTeamMemberCap(t.Members.Count + t.Invitations.Count, caps);
            var copy = t.Copy();
            copy.Invitations.Add(new TeamInvitationRecord
            {
                Email = email,
                Role = normalizedRole,
                InvitedBy = me.Email,
                InvitedAt = DateTime.UtcNow
            });
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task UpdateTeamMemberRole(User user, string teamId, string email, string role, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        email = StoreRules.Norm(email);
        role = (role ?? "").Trim().ToLowerInvariant();
        if (role == "owner")
            return TransferTeamOwnership(user, teamId, email, ct);

        lock (gate)
        {
            var (t, me) = GetTeam(user, teamId, "team", "read");
            var target = t.Members.FirstOrDefault(m => m.Email == email)
                ?? throw new InvalidInputException("No such member.");

            if (string.Equals(target.Role, "owner", StringComparison.OrdinalIgnoreCase))
                throw new InvalidInputException("Transfer ownership before changing the owner's role.");

            if (role is not ("admin" or "member") && !t.CustomRoles.ContainsKey(role))
                throw new InvalidInputException($"Unknown team role \"{role}\".");

            var isAdminChange = string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(target.Role, "admin", StringComparison.OrdinalIgnoreCase);
            if (isAdminChange && !TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "member", "manage_roles"))
                throw new AccessDeniedException("Only the team owner can promote or demote admins.");

            if (!TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "member", "manage_roles")
                && !TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "role", "manage_roles"))
                throw new AccessDeniedException("You do not have permission to change member roles.");

            var updated = t.Copy();
            updated.Members.First(m => m.UserKey == target.UserKey).Role = role;
            CommitTeams(next => next[teamId] = updated);
        }
        return Task.CompletedTask;
    }

    public Task TransferTeamOwnership(User user, string teamId, string newOwnerEmail, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var email = StoreRules.Norm(newOwnerEmail ?? "");
        if (string.IsNullOrWhiteSpace(email))
            throw new InvalidInputException("New owner email is required.");

        lock (gate)
        {
            var (t, me) = GetTeam(user, teamId, "team", "read");
            if (!string.Equals(me.Role, "owner", StringComparison.OrdinalIgnoreCase))
                throw new AccessDeniedException("Only the team owner can transfer ownership.");

            var target = t.Members.FirstOrDefault(m => m.Email == email);
            if (target == null)
            {
                if (t.Invitations.Any(i => i.Email == email))
                    throw new InvalidInputException("Cannot transfer ownership to a pending invitation. Wait until the member accepts.");
                throw new InvalidInputException("No such member.");
            }
            if (target.UserKey == me.UserKey) return Task.CompletedTask;

            var copy = t.Copy();
            copy.Members.First(m => m.UserKey == me.UserKey).Role = "admin";
            copy.Members.First(m => m.UserKey == target.UserKey).Role = "owner";
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task RemoveTeamMember(User user, string teamId, string? email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var (t, me) = GetTeam(user, teamId, "team", "read");
            var normEmail = email == null ? null : StoreRules.Norm(email);
            if (normEmail == null || normEmail == me.Email)
            {
                if (string.Equals(me.Role, "owner", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidInputException("The team owner cannot leave without transferring ownership or deleting the team.");
                var copy = t.Copy();
                copy.Members.RemoveAll(m => m.UserKey == me.UserKey);
                CommitTeams(next => next[teamId] = copy);
                return Task.CompletedTask;
            }

            if (!TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "member", "remove_member"))
                throw new AccessDeniedException("You do not have permission to remove team members.");

            if (t.Invitations.Any(i => i.Email == normEmail))
            {
                var copy = t.Copy();
                copy.Invitations.RemoveAll(i => i.Email == normEmail);
                CommitTeams(next => next[teamId] = copy);
                return Task.CompletedTask;
            }

            var target = t.Members.FirstOrDefault(m => m.Email == normEmail);
            if (target == null) return Task.CompletedTask;
            if (string.Equals(target.Role, "owner", StringComparison.OrdinalIgnoreCase))
                throw new AccessDeniedException("The team owner cannot be removed.");
            if (string.Equals(target.Role, "admin", StringComparison.OrdinalIgnoreCase) && !string.Equals(me.Role, "owner", StringComparison.OrdinalIgnoreCase))
                throw new AccessDeniedException("Only the team owner can remove an admin.");

            var nextCopy = t.Copy();
            nextCopy.Members.RemoveAll(m => m.UserKey == target.UserKey);
            CommitTeams(next => next[teamId] = nextCopy);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TeamInvitation>> TeamInvitations(User user, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!user.EmailVerified) return Task.FromResult<IReadOnlyList<TeamInvitation>>([]);
        lock (gate)
        {
            var list = new List<TeamInvitation>();
            foreach (var t in teams.Values)
            {
                if (FindTeamMember(t, user) != null) continue;
                var inv = FindTeamInvite(t, user);
                if (inv != null)
                    list.Add(new TeamInvitation(t.Id, t.Name, inv.InvitedBy, inv.InvitedAt));
            }
            return Task.FromResult<IReadOnlyList<TeamInvitation>>(list);
        }
    }

    public Task AcceptTeamInvitation(User user, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var t = teams.GetValueOrDefault(teamId);
            if (t != null && FindTeamMember(t, user) != null) return Task.CompletedTask;
            if (t == null || !user.EmailVerified || FindTeamInvite(t, user) is not { } inv)
                throw new AccessDeniedException("No such invite.");

            var userTeamCount = teams.Values.Count(x => FindTeamMember(x, user) != null);
            StoreRules.CheckUserTeamCount(userTeamCount, caps);

            var copy = t.Copy();
            copy.Invitations.RemoveAll(i => i.Email == inv.Email);
            copy.Members.Add(new TeamMemberRecord
            {
                UserKey = TeamRbac.UserKey(user),
                Issuer = user.Issuer,
                Subject = user.Subject,
                Email = StoreRules.Norm(user.Email),
                Role = string.IsNullOrWhiteSpace(inv.Role) ? "member" : inv.Role,
                JoinedAt = DateTime.UtcNow
            });
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task DeclineTeamInvitation(User user, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var t = teams.GetValueOrDefault(teamId);
            if (t == null || !user.EmailVerified || FindTeamInvite(t, user) is not { } inv)
                throw new AccessDeniedException("No such invite.");
            var copy = t.Copy();
            copy.Invitations.RemoveAll(i => i.Email == inv.Email);
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CollectionTeamShare>> CollectionTeams(User user, string collectionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Get(user, collectionId);
            var list = new List<CollectionTeamShare>();
            foreach (var t in teams.Values)
            {
                var share = t.CollectionShares.FirstOrDefault(c => c.CollectionId == collectionId);
                if (share != null)
                    list.Add(new CollectionTeamShare(collectionId, t.Id, t.Name, share.Role, share.SharedBy, share.SharedAt));
            }
            return Task.FromResult<IReadOnlyList<CollectionTeamShare>>(list);
        }
    }

    public Task ShareCollectionWithTeam(User user, string collectionId, string teamId, string role = "editor", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        role = StoreRules.NormalizeCollectionShareRole(role);
        lock (gate)
        {
            var col = Get(user, collectionId);
            if (col.Kind == "personal") throw new InvalidInputException("Personal workspaces cannot be shared with a team.");
            var t = teams.GetValueOrDefault(teamId);
            var me = t == null ? null : FindTeamMember(t, user);
            if (t == null || me == null) throw new AccessDeniedException("No such team.");

            var (effectiveColRole, _) = EffectiveAccess(col, user);
            var isColOwner = effectiveColRole == "owner";
            var canTeamShare = TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "collection", "share");
            if (!isColOwner && (!canTeamShare || StoreRules.CollectionRoleRank(effectiveColRole) < StoreRules.CollectionRoleRank("editor")))
                throw new AccessDeniedException("You do not have permission to share this collection with that team.");

            var copy = t.Copy();
            copy.CollectionShares.RemoveAll(c => c.CollectionId == collectionId);
            copy.CollectionShares.Add(new CollectionTeamShareRecord
            {
                CollectionId = collectionId,
                Role = role,
                SharedBy = StoreRules.Norm(user.Email),
                SharedAt = DateTime.UtcNow
            });
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task UnshareCollectionWithTeam(User user, string collectionId, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var col = Get(user, collectionId);
            var t = teams.GetValueOrDefault(teamId);
            if (t == null) throw new AccessDeniedException("No such team.");
            var me = FindTeamMember(t, user);

            var (effectiveColRole, _) = EffectiveAccess(col, user);
            var isColOwner = effectiveColRole == "owner";
            var canTeamShare = me != null && TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), "collection", "share");
            if (!isColOwner && !canTeamShare)
                throw new AccessDeniedException("You do not have permission to unshare this collection from that team.");

            if (!t.CollectionShares.Any(c => c.CollectionId == collectionId)) return Task.CompletedTask;
            var copy = t.Copy();
            copy.CollectionShares.RemoveAll(c => c.CollectionId == collectionId);
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TeamRoleInfo>> TeamRoles(User user, string teamId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var (t, _) = GetTeam(user, teamId, "team", "read");
            return Task.FromResult(TeamRbac.ListTeamRoles(CustomRoleDict(t)));
        }
    }

    public Task UpsertTeamRole(User user, string teamId, string roleName, IReadOnlyList<string> permissions, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        roleName = StoreRules.CheckCustomRoleName(roleName);
        var clean = StoreRules.CheckCustomPermissions(permissions);
        lock (gate)
        {
            var (t, _) = GetTeam(user, teamId, "role", "manage_roles");
            var copy = t.Copy();
            copy.CustomRoles[roleName] = clean;
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    public Task DeleteTeamRole(User user, string teamId, string roleName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        roleName = StoreRules.CheckCustomRoleName(roleName);
        lock (gate)
        {
            var (t, _) = GetTeam(user, teamId, "role", "manage_roles");
            if (!t.CustomRoles.ContainsKey(roleName)) return Task.CompletedTask;
            var copy = t.Copy();
            copy.CustomRoles.Remove(roleName);
            foreach (var m in copy.Members.Where(m => string.Equals(m.Role, roleName, StringComparison.OrdinalIgnoreCase)))
                m.Role = "member";
            CommitTeams(next => next[teamId] = copy);
        }
        return Task.CompletedTask;
    }

    (TeamRecord Team, TeamMemberRecord Member) GetTeam(User user, string teamId, string obj, string act)
    {
        var t = teams.GetValueOrDefault(teamId);
        var me = t == null ? null : FindTeamMember(t, user);
        if (t == null || me == null) throw new AccessDeniedException("No such team.");
        if (!TeamRbac.EnforceTeam(user, teamId, me.Role, CustomRoleDict(t), obj, act))
            throw new AccessDeniedException($"Your role \"{me.Role}\" does not allow that action.");
        return (t, me);
    }

    static IReadOnlyDictionary<string, IReadOnlyList<string>> CustomRoleDict(TeamRecord t) =>
        t.CustomRoles.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.OrdinalIgnoreCase);
}

/// <summary>The answer the server gave to a push, kept under its idempotency key (ADR 0049).</summary>
public record PushReceipt(string Key, PushResult Result);
