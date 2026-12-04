using System.Data;
using System.Reflection;
using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Npgsql;
using NpgsqlTypes;

namespace Ghostman.Server;

/// <summary>
/// The <see cref="ISharedStore"/> on PostgreSQL (ADR 0046) for the hosted service: one row per item, plain SQL, the same rules
/// as <see cref="SharedStore"/> (they share its checks and messages). Every call is one transaction; a push locks its
/// collection's row, so pushes to one collection are serialised across any number of server processes while other
/// collections push in parallel. The schema is created and upgraded at construction from the embedded migrations.
/// </summary>
public sealed class PgSharedStore : ISharedStore
{
    static readonly JsonSerializerOptions jsonOptions = new() { PropertyNameCaseInsensitive = true };
    readonly NpgsqlDataSource db;
    readonly StoreLimits caps;

    public PgSharedStore(string connectionString, StoreLimits? limits = null)
    {
        db = NpgsqlDataSource.Create(connectionString);
        caps = limits ?? StoreLimits.Default;
        Migrate();
    }

    public bool CheckHealth()
    {
        try
        {
            using var c = db.OpenConnection();
            using var cmd = new NpgsqlCommand("select 1", c);
            return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
        }
        catch
        {
            return false;
        }
    }

    record Seat(string Email, string Role);

    public string Create(User user, string name)
    {
        SharedStore.CheckName(name);
        return Tx((c, tx) =>
        {
            var id = Guid.NewGuid();
            var uid = UserId(c, tx, user);
            Exec(c, tx, "insert into scopes (id, name) values (@id, @name)", ("id", id), ("name", name.Trim()));
            Exec(c, tx, "insert into members (scope_id, email, role, user_id) values (@id, @email, 'owner', @uid)",
                ("id", id), ("email", SharedStore.Norm(user.Email)), ("uid", uid));
            Audit(c, tx, uid, id, "create", new { name = name.Trim() });
            return Key(id);
        });
    }

    public ScopeInfo EnsurePersonalScope(User user) => Tx((c, tx) =>
    {
        var uid = UserId(c, tx, user);
        var existing = Rows(c, tx, """
            select s.id, s.name, s.revision from scopes s
            join members m on m.scope_id = s.id
            where m.user_id = @uid and s.kind = 'personal' and m.role = 'owner'
            limit 1
            """, r => new ScopeInfo(Key(r.GetGuid(0)), r.GetString(1), r.GetInt64(2)), ("uid", uid)).FirstOrDefault();

        if (existing != null) return existing;

        var id = Guid.NewGuid();
        Exec(c, tx, "insert into scopes (id, kind, name, revision, bytes) values (@id, 'personal', 'Personal Workspace', 0, 0)", ("id", id));
        Exec(c, tx, "insert into members (scope_id, email, role, user_id) values (@id, @email, 'owner', @uid)",
            ("id", id), ("email", SharedStore.Norm(user.Email)), ("uid", uid));
        Audit(c, tx, uid, id, "create_personal_scope", new { name = "Personal Workspace" });
        return new ScopeInfo(Key(id), "Personal Workspace", 0);
    });

    public IReadOnlyList<SharedCollectionInfo> List(User user) => Tx((c, tx) =>
        Rows(c, tx, """
            select s.id, s.name, m.role from scopes s
            join members m on m.scope_id = s.id join users u on u.id = m.user_id
            where u.issuer = @issuer and u.subject = @subject and s.kind = 'shared' order by s.created_at
            """, r => new SharedCollectionInfo(Key(r.GetGuid(0)), r.GetString(1), r.GetString(2)), Who(user)));

    public void Invite(User user, string id, string email)
    {
        email = SharedStore.Norm(email);
        SharedStore.CheckInvite(email);
        Tx((c, tx) =>
        {
            var (scope, me) = Get(c, tx, user, id, owner: true);
            var uid = UserId(c, tx, user);
            Exec(c, tx, "insert into members (scope_id, email, role, invited_by) values (@id, @email, 'editor', @by) on conflict do nothing",
                ("id", scope), ("email", email), ("by", me.Email)); // already invited or a member: nothing changes
            Audit(c, tx, uid, scope, "invite", new { email, role = "editor" });
        });
    }

    public IReadOnlyList<Member> Members(User user, string id) => Tx((c, tx) =>
    {
        var (scope, _) = Get(c, tx, user, id);
        return Rows(c, tx, "select email, case when user_id is null then 'invited' else role end from members where scope_id = @id order by added_at",
            r => new Member(r.GetString(0), r.GetString(1)), ("id", scope));
    });

    public IReadOnlyList<Invitation> Invitations(User user)
    {
        if (!user.EmailVerified) return [];
        return Tx((c, tx) => Rows(c, tx, """
            select s.id, s.name, coalesce(m.invited_by, '') from members m join scopes s on s.id = m.scope_id
            where m.user_id is null and m.email = @email
              and not exists (select 1 from members b join users u on u.id = b.user_id
                              where b.scope_id = m.scope_id and u.issuer = @issuer and u.subject = @subject)
            order by s.created_at
            """, r => new Invitation(Key(r.GetGuid(0)), r.GetString(1), r.GetString(2)),
            [.. Who(user), ("email", SharedStore.Norm(user.Email))]));
    }

    public void Accept(User user, string id) => Tx((c, tx) =>
    {
        var scope = Parse(id);
        if (scope != null && Find(c, tx, scope.Value, user) != null) return; // already a member
        if (scope == null || !user.EmailVerified) throw new AccessDeniedException("No such invite.");
        var uid = UserId(c, tx, user);
        if (Exec(c, tx, "update members set user_id = @uid where scope_id = @id and email = @email and user_id is null",
                ("uid", uid), ("id", scope.Value), ("email", SharedStore.Norm(user.Email))) == 0)
            throw new AccessDeniedException("No such invite.");
        Audit(c, tx, uid, scope.Value, "accept", new { email = SharedStore.Norm(user.Email) });
    });

    public void Decline(User user, string id) => Tx((c, tx) =>
    {
        if (Parse(id) is not { } scope || !user.EmailVerified ||
            Exec(c, tx, "delete from members where scope_id = @id and email = @email and user_id is null",
                ("id", scope), ("email", SharedStore.Norm(user.Email))) == 0)
            throw new AccessDeniedException("No such invite.");
        var uid = UserId(c, tx, user);
        Audit(c, tx, uid, scope, "decline", new { email = SharedStore.Norm(user.Email) });
    });

    public void RemoveMember(User user, string id, string? email) => Tx((c, tx) =>
    {
        var (scope, me) = Get(c, tx, user, id);
        var target = email == null ? me
            : Rows(c, tx, "select email, role from members where scope_id = @id and email = @email",
                r => new Seat(r.GetString(0), r.GetString(1)), ("id", scope), ("email", SharedStore.Norm(email))).FirstOrDefault();
        if (target?.Email != me.Email && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that."); // anyone may leave
        if (target == null) return;
        if (target.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
        Exec(c, tx, "delete from members where scope_id = @id and email = @email", ("id", scope), ("email", target.Email));
        var uid = UserId(c, tx, user);
        Audit(c, tx, uid, scope, "remove_member", new { email = target.Email, role = target.Role });
    });

    public void Delete(User user, string id) => Tx((c, tx) =>
    {
        var (scope, _) = Get(c, tx, user, id, owner: true);
        var uid = UserId(c, tx, user);
        Audit(c, tx, uid, scope, "delete", new { id });
        Exec(c, tx, "delete from scopes where id = @id", ("id", scope)); // members and items go with it
    });

    // Repeatable read: the revision and the items come from one snapshot, so the cursor never runs ahead of what was sent.
    public ChangeSet Pull(User user, string id, long since) => Tx((c, tx) =>
    {
        var (scope, _) = Get(c, tx, user, id);
        long revision = 0, compactedRevision = 0;
        using (var r = Cmd(c, tx, "select revision, compacted_revision from scopes where id = @id", ("id", scope)).ExecuteReader())
        {
            if (r.Read())
            {
                revision = r.GetInt64(0);
                compactedRevision = r.GetInt64(1);
            }
        }

        if (since > 0 && since < compactedRevision)
            return new ChangeSet(revision, [], FullResyncRequired: true);

        return new ChangeSet(revision, Items(c, tx, "scope_id = @id and revision > @since order by revision", ("id", scope), ("since", since)));
    }, IsolationLevel.RepeatableRead);

    public PushResult? Receipt(User user, string id, string key) => Tx((c, tx) =>
    {
        var (scope, _) = Get(c, tx, user, id);
        return FindReceipt(c, tx, scope, key);
    });

    public PushResult Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null) => Tx((c, tx) =>
    {
        var (scope, me) = Get(c, tx, user, id);
        if (key != null && FindReceipt(c, tx, scope, key) is { } already) return already;
        SharedStore.Check(changes, caps);

        // The row lock serialises pushes to this collection: revisions stay strict and no change is lost (ADR 0046, point 4).
        long revision = 0, before = 0;
        var name = "";
        var scopeKind = "";
        using (var r = Cmd(c, tx, "select revision, bytes, name, kind from scopes where id = @id for update", ("id", scope)).ExecuteReader())
            if (r.Read()) (revision, before, name, scopeKind) = (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3));

        if (scopeKind != "personal" && changes.Any(ch => ch.Environment != null || ch.Globals != null))
            throw new InvalidInputException("Environments and globals can only be synced to a personal workspace.");

        if (key != null && FindReceipt(c, tx, scope, key) is { } seen) return seen;

        var ids = changes.Select(ch => ch.Id).Distinct().ToArray();
        var current = Items(c, tx, "scope_id = @id and id = any(@ids)", ("id", scope), ("ids", ids)).ToDictionary(i => i.Id);
        var after = before;
        var ok = new List<RemoteItem>();
        var bad = new List<RemoteItem>();
        foreach (var ch in changes)
        {
            var cur = current.GetValueOrDefault(ch.Id);
            if ((cur?.Revision ?? 0) != ch.BaseRevision) { bad.Add(cur ?? new RemoteItem(ch.Id, 0, null)); continue; }
            var item = new RemoteItem(ch.Id, ++revision, ch.Request, ch.Folder, me.Email, ch.Collection, ch.Environment, ch.Globals);
            var size = SharedStore.Size(item);
            after += size - (cur == null ? 0 : SharedStore.Size(cur));
            Exec(c, tx, """
                insert into items (scope_id, id, kind, revision, body, bytes, updated_by, updated_at)
                values (@scope, @id, @kind, @revision, @body, @bytes, @by, now())
                on conflict (scope_id, id) do update set kind = excluded.kind, revision = excluded.revision, body = excluded.body,
                    bytes = excluded.bytes, updated_by = excluded.updated_by, updated_at = excluded.updated_at
                """, ("scope", scope), ("id", ch.Id), ("kind", Kind(item)), ("revision", revision), ("body", Body(item)),
                ("bytes", (int)size), ("by", me.Email));
            current[ch.Id] = item;
            ok.Add(item with { Request = null, Folder = null, Collection = null, Environment = null, Globals = null });
        }
        // Thrown before commit, so the transaction rolls back and nothing is applied.
        if (after > caps.MaxCollectionBytes && after > before) throw SharedStore.CollectionFull(name, after, caps);
        if (after > before)
        {
            // ponytail: other collections are not locked, so concurrent pushes elsewhere can overshoot the store cap by one push each.
            var total = (long)Cmd(c, tx, "select coalesce(sum(bytes), 0)::bigint from scopes where id <> @id", ("id", scope)).ExecuteScalar()! + after;
            if (total > caps.MaxStoreBytes) throw SharedStore.StoreFull(caps);
        }
        if (ok.Count > 0)
        {
            Exec(c, tx, "update scopes set revision = @revision, bytes = @bytes where id = @id", ("revision", revision), ("bytes", after), ("id", scope));
            if (key != null)
            {
                var receiptJson = JsonSerializer.Serialize(new PushResult(revision, ok, []));
                Exec(c, tx, """
                    insert into push_receipts (scope_id, key, result, created_at)
                    values (@scope, @key, @result, now())
                    on conflict (scope_id, key) do update set result = excluded.result, created_at = excluded.created_at
                    """, ("scope", scope), ("key", key), ("result", receiptJson));
                Exec(c, tx, "delete from push_receipts where scope_id = @scope and created_at < now() - interval '7 days'", ("scope", scope));
            }
            var uid = UserId(c, tx, user);
            Audit(c, tx, uid, scope, "push", new { revision, accepted = ok.Count, key });
        }
        return new PushResult(revision, ok, bad);
    });

    static PushResult? FindReceipt(NpgsqlConnection c, NpgsqlTransaction tx, Guid scope, string key)
    {
        var json = (string?)Cmd(c, tx,
            "select result::text from push_receipts where scope_id = @scope and key = @key and created_at >= now() - interval '7 days'",
            ("scope", scope), ("key", key)).ExecuteScalar();
        return json == null ? null : JsonSerializer.Deserialize<PushResult>(json, jsonOptions);
    }

    // ---- membership ----

    // 404 for a collection the caller cannot see (or an id that is not one), so ids do not leak.
    static (Guid Scope, Seat Me) Get(NpgsqlConnection c, NpgsqlTransaction tx, User user, string id, bool owner = false)
    {
        if (Parse(id) is not { } scope || Find(c, tx, scope, user) is not { } me) throw new AccessDeniedException("No such collection.");
        if (owner && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that.");
        return (scope, me);
    }

    // A seat matches its user key and nothing else (ADR 0033, point 9).
    static Seat? Find(NpgsqlConnection c, NpgsqlTransaction tx, Guid scope, User user) =>
        Rows(c, tx, """
            select m.email, m.role from members m join users u on u.id = m.user_id
            where m.scope_id = @id and u.issuer = @issuer and u.subject = @subject
            """, r => new Seat(r.GetString(0), r.GetString(1)), [("id", scope), .. Who(user)]).FirstOrDefault();

    static Guid UserId(NpgsqlConnection c, NpgsqlTransaction tx, User user) =>
        (Guid)Cmd(c, tx, """
            insert into users (id, issuer, subject, email) values (gen_random_uuid(), @issuer, @subject, @email)
            on conflict (issuer, subject) do update set email = excluded.email returning id
            """, [.. Who(user), ("email", user.Email)]).ExecuteScalar()!;

    static (string, object?)[] Who(User user) => [("issuer", user.Issuer), ("subject", user.Subject)];

    static Guid? Parse(string id) => Guid.TryParse(id, out var g) ? g : null;
    static string Key(Guid id) => id.ToString("N"); // the same shape as the JSON store's ids

    // ---- items ----

    static string Kind(RemoteItem i) =>
        i.Request != null ? "request" :
        i.Folder != null ? "folder" :
        i.Collection != null ? "collection" :
        i.Environment != null ? "environment" :
        i.Globals != null ? "globals" : "deleted";

    static string? Body(RemoteItem i) =>
        i.Request != null ? JsonSerializer.Serialize(i.Request) :
        i.Folder != null ? JsonSerializer.Serialize(i.Folder) :
        i.Collection != null ? JsonSerializer.Serialize(i.Collection) :
        i.Environment != null ? JsonSerializer.Serialize(i.Environment) :
        i.Globals != null ? JsonSerializer.Serialize(i.Globals) : null;

    static List<RemoteItem> Items(NpgsqlConnection c, NpgsqlTransaction tx, string where, params (string, object?)[] args) =>
        Rows(c, tx, $"select id, revision, kind, body::text, updated_by from items where {where}", r =>
        {
            var body = r.IsDBNull(3) ? null : r.GetString(3);
            var kind = r.GetString(2);
            return new RemoteItem(r.GetString(0), r.GetInt64(1),
                kind == "request" && body != null ? JsonSerializer.Deserialize<RequestDef>(body) : null,
                kind == "folder" && body != null ? JsonSerializer.Deserialize<Folder>(body) : null,
                r.IsDBNull(4) ? null : r.GetString(4),
                kind == "collection" && body != null ? JsonSerializer.Deserialize<CollectionDef>(body, jsonOptions) : null,
                kind == "environment" && body != null ? JsonSerializer.Deserialize<EnvironmentDef>(body, jsonOptions) : null,
                kind == "globals" && body != null ? JsonSerializer.Deserialize<GlobalsDef>(body, jsonOptions) : null);
        }, args);

    // ---- plumbing ----

    T Tx<T>(Func<NpgsqlConnection, NpgsqlTransaction, T> work, IsolationLevel level = IsolationLevel.ReadCommitted)
    {
        using var c = db.OpenConnection();
        using var tx = c.BeginTransaction(level);
        var result = work(c, tx); // a throw disposes the transaction uncommitted: nothing was applied
        tx.Commit();
        return result;
    }

    void Tx(Action<NpgsqlConnection, NpgsqlTransaction> work) => Tx((c, tx) => { work(c, tx); return 0; });

    static NpgsqlCommand Cmd(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in args)
            cmd.Parameters.Add(name is "body" or "result" or "detail"
                ? new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value ?? DBNull.Value }
                : new NpgsqlParameter(name, value ?? DBNull.Value));
        return cmd;
    }

    static void Audit(NpgsqlConnection c, NpgsqlTransaction tx, Guid? userId, Guid? scopeId, string action, object? detail = null)
    {
        var json = detail == null ? null : JsonSerializer.Serialize(detail);
        Exec(c, tx, "insert into audit (user_id, scope_id, action, detail, at) values (@uid, @scope, @action, @detail, now())",
            ("uid", (object?)userId ?? DBNull.Value),
            ("scope", (object?)scopeId ?? DBNull.Value),
            ("action", action),
            ("detail", (object?)json ?? DBNull.Value));
    }

    internal record AuditRecord(long Id, DateTime At, Guid? UserId, Guid? ScopeId, string Action, string? Detail);

    internal IReadOnlyList<AuditRecord> GetAudit(string? collectionId = null) => Tx((c, tx) =>
    {
        var scope = collectionId != null ? Parse(collectionId) : null;
        var sql = scope != null
            ? "select id, at, user_id, scope_id, action, detail::text from audit where scope_id = @id order by id"
            : "select id, at, user_id, scope_id, action, detail::text from audit order by id";
        return Rows(c, tx, sql, r => new AuditRecord(
            r.GetInt64(0),
            r.GetDateTime(1),
            r.IsDBNull(2) ? null : r.GetGuid(2),
            r.IsDBNull(3) ? null : r.GetGuid(3),
            r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5)),
            scope != null ? [("id", scope)] : []);
    });

    static int Exec(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    static List<T> Rows<T>(NpgsqlConnection c, NpgsqlTransaction tx, string sql, Func<NpgsqlDataReader, T> read, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    static DateTime AsUtc(DateTime dt) => dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    public void Backup(string filePath)
    {
        var backup = Tx((c, tx) =>
        {
            var data = new StoreBackupData();

            data.Users = Rows(c, tx, "select id, issuer, subject, email, created_at from users order by created_at",
                r => new UserBackup
                {
                    Id = r.GetGuid(0),
                    Issuer = r.GetString(1),
                    Subject = r.GetString(2),
                    Email = r.GetString(3),
                    CreatedAt = r.GetDateTime(4)
                });

            var scopes = Rows(c, tx, "select id, kind, name, revision, compacted_revision, bytes, created_at from scopes order by created_at",
                r => new ScopeBackup
                {
                    Id = r.GetGuid(0),
                    Kind = r.GetString(1),
                    Name = r.GetString(2),
                    Revision = r.GetInt64(3),
                    CompactedRevision = r.GetInt64(4),
                    Bytes = r.GetInt64(5),
                    CreatedAt = r.GetDateTime(6)
                });

            var members = Rows(c, tx, "select scope_id, email, role, user_id, invited_by, added_at from members order by added_at",
                r => (
                    ScopeId: r.GetGuid(0),
                    Member: new MemberBackup
                    {
                        Email = r.GetString(1),
                        Role = r.GetString(2),
                        UserId = r.IsDBNull(3) ? null : r.GetGuid(3),
                        InvitedBy = r.IsDBNull(4) ? null : r.GetString(4),
                        AddedAt = r.GetDateTime(5)
                    }
                ));

            var items = Rows(c, tx, "select scope_id, id, kind, revision, body::text, bytes, updated_by, updated_at from items order by revision",
                r => (
                    ScopeId: r.GetGuid(0),
                    Item: new ItemBackup
                    {
                        Id = r.GetString(1),
                        Kind = r.GetString(2),
                        Revision = r.GetInt64(3),
                        Body = r.IsDBNull(4) ? null : r.GetString(4),
                        Bytes = r.GetInt32(5),
                        UpdatedBy = r.IsDBNull(6) ? null : r.GetString(6),
                        UpdatedAt = r.GetDateTime(7)
                    }
                ));

            var receipts = Rows(c, tx, "select scope_id, key, result::text, created_at from push_receipts order by created_at",
                r => (
                    ScopeId: r.GetGuid(0),
                    Receipt: new ReceiptBackup
                    {
                        Key = r.GetString(1),
                        Result = r.GetString(2),
                        CreatedAt = r.GetDateTime(3)
                    }
                ));

            var membersByScope = members.GroupBy(m => m.ScopeId).ToDictionary(g => g.Key, g => g.Select(x => x.Member).ToList());
            var itemsByScope = items.GroupBy(i => i.ScopeId).ToDictionary(g => g.Key, g => g.Select(x => x.Item).ToList());
            var receiptsByScope = receipts.GroupBy(rc => rc.ScopeId).ToDictionary(g => g.Key, g => g.Select(x => x.Receipt).ToList());

            foreach (var s in scopes)
            {
                if (membersByScope.TryGetValue(s.Id, out var mList)) s.Members = mList;
                if (itemsByScope.TryGetValue(s.Id, out var iList)) s.Items = iList;
                if (receiptsByScope.TryGetValue(s.Id, out var rList)) s.Receipts = rList;
            }

            data.Scopes = scopes;

            data.Audit = Rows(c, tx, "select id, at, user_id, scope_id, action, detail::text from audit order by id",
                r => new AuditBackup
                {
                    Id = r.GetInt64(0),
                    At = r.GetDateTime(1),
                    UserId = r.IsDBNull(2) ? null : r.GetGuid(2),
                    ScopeId = r.IsDBNull(3) ? null : r.GetGuid(3),
                    Action = r.GetString(4),
                    Detail = r.IsDBNull(5) ? null : r.GetString(5)
                });

            return data;
        }, IsolationLevel.RepeatableRead);

        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }

    public void Restore(string filePath)
    {
        var json = File.ReadAllText(filePath);
        var backup = JsonSerializer.Deserialize<StoreBackupData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid backup file.");

        Tx((c, tx) =>
        {
            Exec(c, tx, "delete from push_receipts");
            Exec(c, tx, "delete from audit");
            Exec(c, tx, "delete from items");
            Exec(c, tx, "delete from members");
            Exec(c, tx, "delete from scopes");
            Exec(c, tx, "delete from users");
            Insert(c, tx, backup);
        });
    }

    /// <summary>
    /// Copies a JSON store (<see cref="SharedStore.Snapshot"/>) into this database in one transaction, keeping collection ids,
    /// revisions and item bodies (ADR 0046, point 9). Refuses a database that already holds users or collections, so it never
    /// overwrites live data and a second run changes nothing. A collection id that is not a GUID cannot be kept, so clients
    /// would lose track of it: such a store is refused too.
    /// </summary>
    public void Import(StoreBackupData data) => Tx((c, tx) =>
    {
        if (data.Scopes.FirstOrDefault(s => s.StringId != null) is { } odd)
            throw new InvalidOperationException($"Collection id '{odd.StringId}' is not a GUID and would change; nothing was imported.");
        if ((bool)Cmd(c, tx, "select exists (select 1 from scopes) or exists (select 1 from users)").ExecuteScalar()!)
            throw new InvalidOperationException("The database already holds collections or users; nothing was imported.");
        Insert(c, tx, data);
    });

    static void Insert(NpgsqlConnection c, NpgsqlTransaction tx, StoreBackupData backup)
    {
        foreach (var u in backup.Users)
        {
            Exec(c, tx, "insert into users (id, issuer, subject, email, created_at) values (@id, @issuer, @subject, @email, @at)",
                ("id", u.Id), ("issuer", u.Issuer), ("subject", u.Subject), ("email", u.Email), ("at", AsUtc(u.CreatedAt)));
        }

        foreach (var s in backup.Scopes)
        {
            Exec(c, tx, "insert into scopes (id, kind, name, revision, compacted_revision, bytes, created_at) values (@id, @kind, @name, @rev, @compacted_rev, @bytes, @at)",
                ("id", s.Id), ("kind", s.Kind ?? "shared"), ("name", s.Name), ("rev", s.Revision), ("compacted_rev", s.CompactedRevision), ("bytes", s.Bytes), ("at", AsUtc(s.CreatedAt)));

            foreach (var m in s.Members)
            {
                Exec(c, tx, "insert into members (scope_id, email, role, user_id, invited_by, added_at) values (@sid, @email, @role, @uid, @by, @at)",
                    ("sid", s.Id), ("email", m.Email), ("role", m.Role), ("uid", (object?)m.UserId ?? DBNull.Value), ("by", (object?)m.InvitedBy ?? DBNull.Value), ("at", AsUtc(m.AddedAt)));
            }

            foreach (var i in s.Items)
            {
                Exec(c, tx, "insert into items (scope_id, id, kind, revision, body, bytes, updated_by, updated_at) values (@sid, @id, @kind, @rev, @body, @bytes, @by, @at)",
                    ("sid", s.Id), ("id", i.Id), ("kind", i.Kind), ("rev", i.Revision), ("body", (object?)i.Body ?? DBNull.Value), ("bytes", i.Bytes), ("by", (object?)i.UpdatedBy ?? DBNull.Value), ("at", AsUtc(i.UpdatedAt)));
            }

            foreach (var r in s.Receipts)
            {
                Exec(c, tx, "insert into push_receipts (scope_id, key, result, created_at) values (@sid, @key, @result, @at)",
                    ("sid", s.Id), ("key", r.Key), ("result", r.Result), ("at", AsUtc(r.CreatedAt)));
            }
        }

        if (backup.Audit != null && backup.Audit.Count > 0)
        {
            foreach (var a in backup.Audit)
            {
                Exec(c, tx, "insert into audit (id, at, user_id, scope_id, action, detail) overriding system value values (@id, @at, @uid, @sid, @action, @detail)",
                    ("id", a.Id), ("at", AsUtc(a.At)), ("uid", (object?)a.UserId ?? DBNull.Value), ("sid", (object?)a.ScopeId ?? DBNull.Value), ("action", a.Action), ("detail", (object?)a.Detail ?? DBNull.Value));
            }
            Exec(c, tx, "select setval(pg_get_serial_sequence('audit', 'id'), coalesce(max(id), 1), max(id) is not null) from audit");
        }
    }

    public AccountExport ExportAccount(User user) => Tx((c, tx) =>
    {
        var ownedScopes = Rows(c, tx, """
            select s.id, s.name from scopes s
            join members m on m.scope_id = s.id
            join users u on u.id = m.user_id
            where u.issuer = @issuer and u.subject = @subject and m.role = 'owner'
            order by s.created_at
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1)), Who(user));

        var collections = new List<AccountCollectionExport>();
        foreach (var (scopeId, name) in ownedScopes)
        {
            var items = Items(c, tx, "scope_id = @id", ("id", scopeId));
            var folders = items.Where(i => i.Folder != null).Select(i => i.Folder!).ToList();
            var requests = items.Where(i => i.Request != null).Select(i => i.Request!).ToList();
            collections.Add(new AccountCollectionExport(Key(scopeId), name, folders, requests));
        }

        return new AccountExport(SharedStore.Norm(user.Email), DateTime.UtcNow, collections);
    }, IsolationLevel.RepeatableRead);

    public void DeleteAccount(User user) => Tx((c, tx) =>
    {
        var uidObj = Cmd(c, tx, "select id from users where issuer = @issuer and subject = @subject", Who(user)).ExecuteScalar();
        if (uidObj == null)
        {
            Exec(c, tx, "delete from members where email = @email and user_id is null",
                ("email", SharedStore.Norm(user.Email)));
            return;
        }

        var uid = (Guid)uidObj;

        var memberships = Rows(c, tx, "select scope_id, role from members where user_id = @uid",
            r => (ScopeId: r.GetGuid(0), Role: r.GetString(1)), ("uid", uid));

        foreach (var (scopeId, role) in memberships)
        {
            if (role == "owner")
            {
                var otherMembers = Rows(c, tx, """
                    select email, user_id, role from members
                    where scope_id = @sid and (user_id is null or user_id <> @uid)
                    order by added_at
                    """, r => (Email: r.GetString(0), UserId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Role: r.GetString(2)),
                    ("sid", scopeId), ("uid", uid));

                var nextOwner = otherMembers.FirstOrDefault(m => m.UserId != null && m.Role == "editor");
                if (nextOwner.Email == null)
                    nextOwner = otherMembers.FirstOrDefault(m => m.Role == "editor");

                if (nextOwner.Email != null)
                {
                    Exec(c, tx, "update members set role = 'owner' where scope_id = @sid and email = @email",
                        ("sid", scopeId), ("email", nextOwner.Email));
                    Exec(c, tx, "delete from members where scope_id = @sid and user_id = @uid",
                        ("sid", scopeId), ("uid", uid));
                    Audit(c, tx, uid, scopeId, "transfer_ownership", new { new_owner = nextOwner.Email });
                }
                else
                {
                    Exec(c, tx, "delete from scopes where id = @sid", ("sid", scopeId));
                    Audit(c, tx, uid, scopeId, "delete_orphan_scope", new { id = Key(scopeId) });
                }
            }
            else
            {
                Exec(c, tx, "delete from members where scope_id = @sid and user_id = @uid",
                    ("sid", scopeId), ("uid", uid));
            }
        }

        Exec(c, tx, "delete from members where user_id = @uid or email = @email",
            ("uid", uid), ("email", SharedStore.Norm(user.Email)));

        Exec(c, tx, "delete from users where id = @uid", ("uid", uid));

        Audit(c, tx, uid, null, "account_delete", new { email = user.Email, issuer = user.Issuer, subject = user.Subject });
    });

    public int CompactTombstones(TimeSpan retention) => Tx((c, tx) =>
    {
        var cutoff = DateTime.UtcNow - retention;

        var scopesToUpdate = Rows(c, tx, """
            select scope_id, max(revision) from items
            where kind = 'deleted' and updated_at <= @cutoff
            group by scope_id
            """, r => (ScopeId: r.GetGuid(0), MaxRev: r.GetInt64(1)), ("cutoff", cutoff));

        foreach (var (scopeId, maxRev) in scopesToUpdate)
        {
            Exec(c, tx, "update scopes set compacted_revision = greatest(compacted_revision, @maxRev) where id = @sid",
                ("maxRev", maxRev), ("sid", scopeId));
        }

        var deleted = Exec(c, tx, "delete from items where kind = 'deleted' and updated_at <= @cutoff",
            ("cutoff", cutoff));

        if (deleted > 0)
        {
            Audit(c, tx, null, null, "compact_tombstones", new { deleted, retention_days = retention.TotalDays });
        }

        return deleted;
    });

    // Numbered migrations (Migrations/NNN_name.sql), applied in order in one transaction under an advisory lock, so two
    // servers starting together do not both apply them. A database newer than this server is refused (ADR 0046, point 7).
    void Migrate()
    {
        var assembly = typeof(PgSharedStore).Assembly;
        var steps = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.") && n.EndsWith(".sql"))
            .Select(n => (Version: int.Parse(n[(n.IndexOf(".Migrations.") + 12)..].Split('_')[0]), Name: n))
            .OrderBy(s => s.Version).ToList();
        var known = steps.Count == 0 ? 0 : steps[^1].Version;

        using var c = db.OpenConnection();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "select pg_advisory_xact_lock(46046)");
        Exec(c, tx, "create table if not exists schema_version (version int not null)");
        var current = Cmd(c, tx, "select max(version) from schema_version").ExecuteScalar() is int v ? v : 0;
        if (current > known)
            throw new InvalidOperationException($"The database schema is version {current}; this server knows up to {known}. Run a newer server.");
        foreach (var (version, name) in steps.Where(s => s.Version > current))
        {
            using var sql = new StreamReader(assembly.GetManifestResourceStream(name)!);
            Exec(c, tx, sql.ReadToEnd());
            Exec(c, tx, "insert into schema_version (version) values (@v)", ("v", version));
        }
        tx.Commit();
    }
}
