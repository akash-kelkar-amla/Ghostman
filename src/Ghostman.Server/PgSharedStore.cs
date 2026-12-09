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
public sealed class PgSharedStore : ISharedStore, IDisposable
{
    readonly NpgsqlDataSource db;
    readonly StoreLimits caps;

    public PgSharedStore(string connectionString, StoreLimits? limits = null)
    {
        db = NpgsqlDataSource.Create(connectionString);
        caps = limits ?? StoreLimits.Default;
        Migrate();
    }

    public void Dispose() => db.Dispose();

    public async Task<bool> CheckHealth(CancellationToken ct = default)
    {
        try
        {
            await using var c = await db.OpenConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand("select 1", c);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch
        {
            return false;
        }
    }

    record Seat(string Email, string Role);

    public Task<string> Create(User user, string name, CancellationToken ct = default)
    {
        StoreRules.CheckName(name);
        return Tx(async (c, tx) =>
        {
            var id = Guid.NewGuid();
            var uid = await UserId(c, tx, user, ct); // its upsert locks the user's row, so the caller's creates count one at a time
            StoreRules.CheckOwnedCount(await Count(c, tx,
                "select count(*) from members m join scopes s on s.id = m.scope_id where m.user_id = @uid and m.role = 'owner' and s.kind = 'shared'",
                ct, ("uid", uid)), caps);
            await Exec(c, tx, "insert into scopes (id, name) values (@id, @name)", ct, ("id", id), ("name", name.Trim()));
            await Exec(c, tx, "insert into members (scope_id, email, role, user_id) values (@id, @email, 'owner', @uid)", ct,
                ("id", id), ("email", StoreRules.Norm(user.Email)), ("uid", uid));
            await Audit(c, tx, uid, id, "create", ct, new { name = name.Trim() });
            return Key(id);
        }, ct: ct);
    }

    public Task<ScopeInfo> EnsurePersonalScope(User user, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var uid = await UserId(c, tx, user, ct);
        var existing = (await Rows(c, tx, """
            select s.id, s.name, s.revision from scopes s
            join members m on m.scope_id = s.id
            where m.user_id = @uid and s.kind = 'personal' and m.role = 'owner'
            limit 1
            """, r => new ScopeInfo(Key(r.GetGuid(0)), r.GetString(1), r.GetInt64(2)), ct, ("uid", uid))).FirstOrDefault();

        if (existing != null) return existing;

        var id = Guid.NewGuid();
        await Exec(c, tx, "insert into scopes (id, kind, name, revision, bytes) values (@id, 'personal', 'Personal Workspace', 0, 0)", ct, ("id", id));
        await Exec(c, tx, "insert into members (scope_id, email, role, user_id) values (@id, @email, 'owner', @uid)", ct,
            ("id", id), ("email", StoreRules.Norm(user.Email)), ("uid", uid));
        await Audit(c, tx, uid, id, "create_personal_scope", ct, new { name = "Personal Workspace" });
        return new ScopeInfo(Key(id), "Personal Workspace", 0);
    }, ct: ct);

    public async Task<IReadOnlyList<SharedCollectionInfo>> List(User user, CancellationToken ct = default) => await Tx(async (c, tx) =>
        await Rows(c, tx, """
            select s.id, s.name, m.role from scopes s
            join members m on m.scope_id = s.id join users u on u.id = m.user_id
            where u.issuer = @issuer and u.subject = @subject and s.kind = 'shared' order by s.created_at
            """, r => new SharedCollectionInfo(Key(r.GetGuid(0)), r.GetString(1), r.GetString(2)), ct, Who(user)), ct: ct);

    public Task Invite(User user, string id, string email, CancellationToken ct = default)
    {
        email = StoreRules.Norm(email);
        StoreRules.CheckInvite(email);
        return Tx(async (c, tx) =>
        {
            var (scope, me) = await Get(c, tx, user, id, ct, owner: true);
            await Exec(c, tx, "select 1 from scopes where id = @id for update", ct, ("id", scope)); // invites to one collection count one at a time
            if (await Count(c, tx, "select count(*) from members where scope_id = @id and email = @email", ct, ("id", scope), ("email", email)) > 0)
                return; // already invited or a member: nothing changes
            // ponytail: open invites to one address across collections are not locked, so concurrent invites can overshoot that cap by one each.
            StoreRules.CheckInviteCaps(
                await Count(c, tx, "select count(*) from members where scope_id = @id", ct, ("id", scope)),
                await Count(c, tx, "select count(*) from members where email = @email and user_id is null", ct, ("email", email)), caps);
            var uid = await UserId(c, tx, user, ct);
            await Exec(c, tx, "insert into members (scope_id, email, role, invited_by) values (@id, @email, 'editor', @by) on conflict do nothing", ct,
                ("id", scope), ("email", email), ("by", me.Email)); // already invited or a member: nothing changes
            await Audit(c, tx, uid, scope, "invite", ct, new { email, role = "editor" });
        }, ct);
    }

    public async Task<IReadOnlyList<Member>> Members(User user, string id, CancellationToken ct = default) => await Tx(async (c, tx) =>
    {
        var (scope, _) = await Get(c, tx, user, id, ct);
        return await Rows(c, tx, "select email, case when user_id is null then 'invited' else role end from members where scope_id = @id order by added_at",
            r => new Member(r.GetString(0), r.GetString(1)), ct, ("id", scope));
    }, ct: ct);

    public async Task<IReadOnlyList<Invitation>> Invitations(User user, CancellationToken ct = default)
    {
        if (!user.EmailVerified) return [];
        return await Tx(async (c, tx) => await Rows(c, tx, """
            select s.id, s.name, coalesce(m.invited_by, '') from members m join scopes s on s.id = m.scope_id
            where m.user_id is null and m.email = @email
              and not exists (select 1 from members b join users u on u.id = b.user_id
                              where b.scope_id = m.scope_id and u.issuer = @issuer and u.subject = @subject)
            order by s.created_at
            """, r => new Invitation(Key(r.GetGuid(0)), r.GetString(1), r.GetString(2)), ct,
            [.. Who(user), ("email", StoreRules.Norm(user.Email))]), ct: ct);
    }

    public Task Accept(User user, string id, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var scope = Parse(id);
        if (scope != null && await Find(c, tx, scope.Value, user, ct) != null) return; // already a member
        if (scope == null || !user.EmailVerified) throw new AccessDeniedException("No such invite.");
        var uid = await UserId(c, tx, user, ct);
        if (await Exec(c, tx, "update members set user_id = @uid where scope_id = @id and email = @email and user_id is null", ct,
                ("uid", uid), ("id", scope.Value), ("email", StoreRules.Norm(user.Email))) == 0)
            throw new AccessDeniedException("No such invite.");
        await Audit(c, tx, uid, scope.Value, "accept", ct, new { email = StoreRules.Norm(user.Email) });
    }, ct);

    public Task Decline(User user, string id, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        if (Parse(id) is not { } scope || !user.EmailVerified ||
            await Exec(c, tx, "delete from members where scope_id = @id and email = @email and user_id is null", ct,
                ("id", scope), ("email", StoreRules.Norm(user.Email))) == 0)
            throw new AccessDeniedException("No such invite.");
        var uid = await UserId(c, tx, user, ct);
        await Audit(c, tx, uid, scope, "decline", ct, new { email = StoreRules.Norm(user.Email) });
    }, ct);

    public Task RemoveMember(User user, string id, string? email, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var (scope, me) = await Get(c, tx, user, id, ct);
        var target = email == null ? me
            : (await Rows(c, tx, "select email, role from members where scope_id = @id and email = @email",
                r => new Seat(r.GetString(0), r.GetString(1)), ct, ("id", scope), ("email", StoreRules.Norm(email)))).FirstOrDefault();
        if (target?.Email != me.Email && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that."); // anyone may leave
        if (target == null) return;
        if (target.Role == "owner") throw new InvalidInputException("The owner cannot be removed; delete the collection instead.");
        await Exec(c, tx, "delete from members where scope_id = @id and email = @email", ct, ("id", scope), ("email", target.Email));
        var uid = await UserId(c, tx, user, ct);
        await Audit(c, tx, uid, scope, "remove_member", ct, new { email = target.Email, role = target.Role });
    }, ct);

    public Task Delete(User user, string id, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var (scope, _) = await Get(c, tx, user, id, ct, owner: true);
        var uid = await UserId(c, tx, user, ct);
        await Audit(c, tx, uid, scope, "delete", ct, new { id });
        await Exec(c, tx, "delete from scopes where id = @id", ct, ("id", scope)); // members and items go with it
    }, ct);

    // Repeatable read: the revision and the items come from one snapshot, so the cursor never runs ahead of what was sent.
    public Task<ChangeSet> Pull(User user, string id, long since, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var (scope, _) = await Get(c, tx, user, id, ct);
        long revision = 0, compactedRevision = 0;
        await using (var cmd = Cmd(c, tx, "select revision, compacted_revision from scopes where id = @id", ("id", scope)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (await r.ReadAsync(ct))
            {
                revision = r.GetInt64(0);
                compactedRevision = r.GetInt64(1);
            }
        }

        if (StoreRules.ShouldFullResync(since, compactedRevision))
            return new ChangeSet(revision, [], FullResyncRequired: true);

        return new ChangeSet(revision, await Items(c, tx, "scope_id = @id and revision > @since order by revision", ct, ("id", scope), ("since", since)));
    }, IsolationLevel.RepeatableRead, ct);

    public Task<PushResult?> Receipt(User user, string id, string key, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        StoreRules.CheckKey(key);
        var (scope, _) = await Get(c, tx, user, id, ct);
        return await FindReceipt(c, tx, scope, key, ct);
    }, ct: ct);

    public Task<PushResult> Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        StoreRules.CheckKey(key);
        var (scope, me) = await Get(c, tx, user, id, ct);
        if (key != null && await FindReceipt(c, tx, scope, key, ct) is { } already) return already;
        StoreRules.Check(changes, caps);

        // The row lock serialises pushes to this collection: revisions stay strict and no change is lost (ADR 0046, point 4).
        long revision = 0, before = 0;
        var name = "";
        var scopeKind = "";
        await using (var cmd = Cmd(c, tx, "select revision, bytes, name, kind from scopes where id = @id for update", ("id", scope)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct)) (revision, before, name, scopeKind) = (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3));

        StoreRules.ValidateScopeItems(scopeKind, changes);

        if (key != null && await FindReceipt(c, tx, scope, key, ct) is { } seen) return seen;

        var ids = changes.Select(ch => ch.Id).Distinct().ToArray();
        var current = (await Items(c, tx, "scope_id = @id and id = any(@ids)", ct, ("id", scope), ("ids", ids))).ToDictionary(i => i.Id);
        var after = before;
        var toUpsert = new List<(RemoteItem Item, long Size)>();
        var (ok, bad) = StoreRules.EvaluatePush(changes, me.Email, ref revision, itemId => current.GetValueOrDefault(itemId), (item, cur) =>
        {
            var size = StoreRules.Size(item);
            after += size - (cur == null ? 0 : StoreRules.Size(cur));
            toUpsert.Add((item, size));
            current[item.Id] = item;
        });
        // Thrown before commit, so the transaction rolls back and nothing is applied.
        StoreRules.CheckCollectionCap(name, before, after, caps);
        if (after > before)
        {
            // ponytail: other collections are not locked, so concurrent pushes elsewhere can overshoot the store cap by one push each.
            await using var totalCmd = Cmd(c, tx, "select coalesce(sum(bytes), 0)::bigint from scopes where id <> @id", ("id", scope));
            var total = (long)(await totalCmd.ExecuteScalarAsync(ct))! + after;
            StoreRules.CheckStoreCap(total, before, after, caps);
            await using var ownerCmd = Cmd(c, tx, """
                select coalesce(sum(s.bytes), 0)::bigint from scopes s join members m on m.scope_id = s.id and m.role = 'owner'
                where s.id <> @id and m.user_id = (select user_id from members where scope_id = @id and role = 'owner' limit 1)
                """, ("id", scope));
            StoreRules.CheckOwnerCap((long)(await ownerCmd.ExecuteScalarAsync(ct))! + after, before, after, caps);
        }
        foreach (var (item, size) in toUpsert)
        {
            await Exec(c, tx, """
                insert into items (scope_id, id, kind, revision, body, bytes, updated_by, updated_at)
                values (@scope, @id, @kind, @revision, @body, @bytes, @by, now())
                on conflict (scope_id, id) do update set kind = excluded.kind, revision = excluded.revision, body = excluded.body,
                    bytes = excluded.bytes, updated_by = excluded.updated_by, updated_at = excluded.updated_at
                """, ct, ("scope", scope), ("id", item.Id), ("kind", StoreRules.Kind(item)), ("revision", item.Revision), ("body", StoreRules.Body(item)),
                ("bytes", (int)size), ("by", me.Email));
        }
        if (ok.Count > 0)
        {
            await Exec(c, tx, "update scopes set revision = @revision, bytes = @bytes where id = @id", ct, ("revision", revision), ("bytes", after), ("id", scope));
            if (StoreRules.CreateReceipt(revision, ok, key) is { } receipt)
            {
                var receiptJson = JsonSerializer.Serialize(receipt);
                await Exec(c, tx, """
                    insert into push_receipts (scope_id, key, result, created_at)
                    values (@scope, @key, @result, now())
                    on conflict (scope_id, key) do update set result = excluded.result, created_at = excluded.created_at
                    """, ct, ("scope", scope), ("key", key!), ("result", receiptJson));
                await Exec(c, tx, "delete from push_receipts where scope_id = @scope and created_at < now() - interval '7 days'", ct, ("scope", scope));
            }
            var uid = await UserId(c, tx, user, ct);
            await Audit(c, tx, uid, scope, "push", ct, new { revision, accepted = ok.Count, key });
        }
        return new PushResult(revision, ok, bad);
    }, ct: ct);

    static async Task<PushResult?> FindReceipt(NpgsqlConnection c, NpgsqlTransaction tx, Guid scope, string key, CancellationToken ct)
    {
        await using var cmd = Cmd(c, tx,
            "select result::text from push_receipts where scope_id = @scope and key = @key and created_at >= now() - interval '7 days'",
            ("scope", scope), ("key", key));
        var json = (string?)await cmd.ExecuteScalarAsync(ct);
        return json == null ? null : JsonSerializer.Deserialize<PushResult>(json, StoreRules.JsonOptions);
    }

    // ---- membership ----

    // 404 for a collection the caller cannot see (or an id that is not one), so ids do not leak.
    static async Task<(Guid Scope, Seat Me)> Get(NpgsqlConnection c, NpgsqlTransaction tx, User user, string id, CancellationToken ct, bool owner = false)
    {
        if (Parse(id) is not { } scope || await Find(c, tx, scope, user, ct) is not { } me) throw new AccessDeniedException("No such collection.");
        if (owner && me.Role != "owner") throw new AccessDeniedException("Only the owner can do that.");
        return (scope, me);
    }

    // A seat matches its user key and nothing else (ADR 0033, point 9).
    static async Task<Seat?> Find(NpgsqlConnection c, NpgsqlTransaction tx, Guid scope, User user, CancellationToken ct) =>
        (await Rows(c, tx, """
            select m.email, m.role from members m join users u on u.id = m.user_id
            where m.scope_id = @id and u.issuer = @issuer and u.subject = @subject
            """, r => new Seat(r.GetString(0), r.GetString(1)), ct, [("id", scope), .. Who(user)])).FirstOrDefault();

    static async Task<Guid> UserId(NpgsqlConnection c, NpgsqlTransaction tx, User user, CancellationToken ct)
    {
        await using var cmd = Cmd(c, tx, """
            insert into users (id, issuer, subject, email) values (gen_random_uuid(), @issuer, @subject, @email)
            on conflict (issuer, subject) do update set email = excluded.email returning id
            """, [.. Who(user), ("email", user.Email)]);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    static (string, object?)[] Who(User user) => [("issuer", user.Issuer), ("subject", user.Subject)];

    static Guid? Parse(string id) => Guid.TryParse(id, out var g) ? g : null;
    static string Key(Guid id) => id.ToString("N"); // the same shape as the JSON store's ids

    // ---- items ----

    static Task<List<RemoteItem>> Items(NpgsqlConnection c, NpgsqlTransaction tx, string where, CancellationToken ct, params (string, object?)[] args) =>
        Rows(c, tx, $"select id, revision, kind, body::text, updated_by from items where {where}", r =>
            StoreRules.DeserializeItem(
                r.GetString(0),
                r.GetInt64(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4)), ct, args);

    // ---- plumbing ----

    async Task<T> Tx<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, IsolationLevel level = IsolationLevel.ReadCommitted, CancellationToken ct = default)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(level, ct);
        var result = await work(c, tx); // a throw disposes the transaction uncommitted: nothing was applied
        await tx.CommitAsync(ct);
        return result;
    }

    Task Tx(Func<NpgsqlConnection, NpgsqlTransaction, Task> work, CancellationToken ct = default) =>
        Tx(async (c, tx) => { await work(c, tx); return 0; }, IsolationLevel.ReadCommitted, ct);

    static NpgsqlCommand Cmd(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in args)
            cmd.Parameters.Add(name is "body" or "result" or "detail"
                ? new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value ?? DBNull.Value }
                : new NpgsqlParameter(name, value ?? DBNull.Value));
        return cmd;
    }

    static Task Audit(NpgsqlConnection c, NpgsqlTransaction tx, Guid? userId, Guid? scopeId, string action, CancellationToken ct, object? detail = null)
    {
        var json = detail == null ? null : JsonSerializer.Serialize(detail);
        return Exec(c, tx, "insert into audit (user_id, scope_id, action, detail, at) values (@uid, @scope, @action, @detail, now())", ct,
            ("uid", (object?)userId ?? DBNull.Value),
            ("scope", (object?)scopeId ?? DBNull.Value),
            ("action", action),
            ("detail", (object?)json ?? DBNull.Value));
    }

    internal record AuditRecord(long Id, DateTime At, Guid? UserId, Guid? ScopeId, string Action, string? Detail);

    internal async Task<IReadOnlyList<AuditRecord>> GetAudit(string? collectionId = null, CancellationToken ct = default) => await Tx(async (c, tx) =>
    {
        var scope = collectionId != null ? Parse(collectionId) : null;
        var sql = scope != null
            ? "select id, at, user_id, scope_id, action, detail::text from audit where scope_id = @id order by id"
            : "select id, at, user_id, scope_id, action, detail::text from audit order by id";
        return await Rows(c, tx, sql, r => new AuditRecord(
            r.GetInt64(0),
            r.GetDateTime(1),
            r.IsDBNull(2) ? null : r.GetGuid(2),
            r.IsDBNull(3) ? null : r.GetGuid(3),
            r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5)),
            ct,
            scope != null ? [("id", scope)] : []);
    }, ct: ct);

    static async Task<int> Count(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Cmd(c, tx, sql, args);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// Deletes audit rows older than <paramref name="retention"/> (#230): the trail would otherwise grow for ever. A maintenance
    /// command (<c>prune-audit</c>), run with a role that may delete; the server's own role only inserts (ADR 0050).
    /// </summary>
    public Task<int> PruneAudit(TimeSpan retention, CancellationToken ct = default) => Tx(async (c, tx) =>
        await Exec(c, tx, "delete from audit where at < @cutoff", ct, ("cutoff", DateTime.UtcNow - retention)), ct: ct);

    static async Task<int> Exec(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Cmd(c, tx, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    static int ExecSync(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    static async Task<List<T>> Rows<T>(NpgsqlConnection c, NpgsqlTransaction tx, string sql, Func<NpgsqlDataReader, T> read, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Cmd(c, tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(read(r));
        return list;
    }

    static DateTime AsUtc(DateTime dt) => dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    public async Task Backup(string filePath, CancellationToken ct = default)
    {
        var backup = await Tx(async (c, tx) =>
        {
            var data = new StoreBackupData();

            data.Users = await Rows(c, tx, "select id, issuer, subject, email, created_at from users order by created_at",
                r => new UserBackup
                {
                    Id = r.GetGuid(0),
                    Issuer = r.GetString(1),
                    Subject = r.GetString(2),
                    Email = r.GetString(3),
                    CreatedAt = r.GetDateTime(4)
                }, ct);

            var scopes = await Rows(c, tx, "select id, kind, name, revision, compacted_revision, bytes, created_at from scopes order by created_at",
                r => new ScopeBackup
                {
                    Id = r.GetGuid(0),
                    Kind = r.GetString(1),
                    Name = r.GetString(2),
                    Revision = r.GetInt64(3),
                    CompactedRevision = r.GetInt64(4),
                    Bytes = r.GetInt64(5),
                    CreatedAt = r.GetDateTime(6)
                }, ct);

            var members = await Rows(c, tx, "select scope_id, email, role, user_id, invited_by, added_at from members order by added_at",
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
                ), ct);

            var items = await Rows(c, tx, "select scope_id, id, kind, revision, body::text, bytes, updated_by, updated_at from items order by revision",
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
                ), ct);

            var receipts = await Rows(c, tx, "select scope_id, key, result::text, created_at from push_receipts order by created_at",
                r => (
                    ScopeId: r.GetGuid(0),
                    Receipt: new ReceiptBackup
                    {
                        Key = r.GetString(1),
                        Result = r.GetString(2),
                        CreatedAt = r.GetDateTime(3)
                    }
                ), ct);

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

            data.Audit = await Rows(c, tx, "select id, at, user_id, scope_id, action, detail::text from audit order by id",
                r => new AuditBackup
                {
                    Id = r.GetInt64(0),
                    At = r.GetDateTime(1),
                    UserId = r.IsDBNull(2) ? null : r.GetGuid(2),
                    ScopeId = r.IsDBNull(3) ? null : r.GetGuid(3),
                    Action = r.GetString(4),
                    Detail = r.IsDBNull(5) ? null : r.GetString(5)
                }, ct);

            return data;
        }, IsolationLevel.RepeatableRead, ct);

        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(filePath, json, ct);
    }

    public async Task Restore(string filePath, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(filePath, ct);
        var backup = JsonSerializer.Deserialize<StoreBackupData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid backup file.");

        await Tx(async (c, tx) =>
        {
            await Exec(c, tx, "delete from push_receipts", ct);
            await Exec(c, tx, "delete from audit", ct);
            await Exec(c, tx, "delete from items", ct);
            await Exec(c, tx, "delete from members", ct);
            await Exec(c, tx, "delete from scopes", ct);
            await Exec(c, tx, "delete from users", ct);
            await Insert(c, tx, backup, ct);
        }, ct);
    }

    /// <summary>
    /// Copies a JSON store (<see cref="SharedStore.Snapshot"/>) into this database in one transaction, keeping collection ids,
    /// revisions and item bodies (ADR 0046, point 9). Refuses a database that already holds users or collections, so it never
    /// overwrites live data and a second run changes nothing. A collection id that is not a GUID cannot be kept, so clients
    /// would lose track of it: such a store is refused too.
    /// </summary>
    public Task Import(StoreBackupData data, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        if (data.Scopes.FirstOrDefault(s => s.StringId != null) is { } odd)
            throw new InvalidOperationException($"Collection id '{odd.StringId}' is not a GUID and would change; nothing was imported.");
        await using var cmd = Cmd(c, tx, "select exists (select 1 from scopes) or exists (select 1 from users)");
        if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
            throw new InvalidOperationException("The database already holds collections or users; nothing was imported.");
        await Insert(c, tx, data, ct);
    }, ct);

    static async Task Insert(NpgsqlConnection c, NpgsqlTransaction tx, StoreBackupData backup, CancellationToken ct)
    {
        foreach (var u in backup.Users)
        {
            await Exec(c, tx, "insert into users (id, issuer, subject, email, created_at) values (@id, @issuer, @subject, @email, @at)", ct,
                ("id", u.Id), ("issuer", u.Issuer), ("subject", u.Subject), ("email", u.Email), ("at", AsUtc(u.CreatedAt)));
        }

        foreach (var s in backup.Scopes)
        {
            await Exec(c, tx, "insert into scopes (id, kind, name, revision, compacted_revision, bytes, created_at) values (@id, @kind, @name, @rev, @compacted_rev, @bytes, @at)", ct,
                ("id", s.Id), ("kind", s.Kind ?? "shared"), ("name", s.Name), ("rev", s.Revision), ("compacted_rev", s.CompactedRevision), ("bytes", s.Bytes), ("at", AsUtc(s.CreatedAt)));

            foreach (var m in s.Members)
            {
                await Exec(c, tx, "insert into members (scope_id, email, role, user_id, invited_by, added_at) values (@sid, @email, @role, @uid, @by, @at)", ct,
                    ("sid", s.Id), ("email", m.Email), ("role", m.Role), ("uid", (object?)m.UserId ?? DBNull.Value), ("by", (object?)m.InvitedBy ?? DBNull.Value), ("at", AsUtc(m.AddedAt)));
            }

            foreach (var i in s.Items)
            {
                await Exec(c, tx, "insert into items (scope_id, id, kind, revision, body, bytes, updated_by, updated_at) values (@sid, @id, @kind, @rev, @body, @bytes, @by, @at)", ct,
                    ("sid", s.Id), ("id", i.Id), ("kind", i.Kind), ("rev", i.Revision), ("body", (object?)i.Body ?? DBNull.Value), ("bytes", i.Bytes), ("by", (object?)i.UpdatedBy ?? DBNull.Value), ("at", AsUtc(i.UpdatedAt)));
            }

            foreach (var r in s.Receipts)
            {
                await Exec(c, tx, "insert into push_receipts (scope_id, key, result, created_at) values (@sid, @key, @result, @at)", ct,
                    ("sid", s.Id), ("key", r.Key), ("result", r.Result), ("at", AsUtc(r.CreatedAt)));
            }
        }

        if (backup.Audit != null && backup.Audit.Count > 0)
        {
            foreach (var a in backup.Audit)
            {
                await Exec(c, tx, "insert into audit (id, at, user_id, scope_id, action, detail) overriding system value values (@id, @at, @uid, @sid, @action, @detail)", ct,
                    ("id", a.Id), ("at", AsUtc(a.At)), ("uid", (object?)a.UserId ?? DBNull.Value), ("sid", (object?)a.ScopeId ?? DBNull.Value), ("action", a.Action), ("detail", (object?)a.Detail ?? DBNull.Value));
            }
            await Exec(c, tx, "select setval(pg_get_serial_sequence('audit', 'id'), coalesce(max(id), 1), max(id) is not null) from audit", ct);
        }
    }

    public Task<AccountExport> ExportAccount(User user, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var ownedScopes = await Rows(c, tx, """
            select s.id, s.name from scopes s
            join members m on m.scope_id = s.id
            join users u on u.id = m.user_id
            where u.issuer = @issuer and u.subject = @subject and m.role = 'owner'
            order by s.created_at
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1)), ct, Who(user));

        var collections = new List<AccountCollectionExport>();
        foreach (var (scopeId, name) in ownedScopes)
        {
            var items = await Items(c, tx, "scope_id = @id", ct, ("id", scopeId));
            var folders = items.Where(i => i.Folder != null).Select(i => i.Folder!).ToList();
            var requests = items.Where(i => i.Request != null).Select(i => i.Request!).ToList();
            collections.Add(new AccountCollectionExport(Key(scopeId), name, folders, requests));
        }

        return new AccountExport(StoreRules.Norm(user.Email), DateTime.UtcNow, collections);
    }, IsolationLevel.RepeatableRead, ct);

    public Task DeleteAccount(User user, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        await using var uidCmd = Cmd(c, tx, "select id from users where issuer = @issuer and subject = @subject", Who(user));
        var uidObj = await uidCmd.ExecuteScalarAsync(ct);
        if (uidObj == null)
        {
            await Exec(c, tx, "delete from members where email = @email and user_id is null", ct,
                ("email", StoreRules.Norm(user.Email)));
            return;
        }

        var uid = (Guid)uidObj;

        var memberships = await Rows(c, tx, "select scope_id, role from members where user_id = @uid",
            r => (ScopeId: r.GetGuid(0), Role: r.GetString(1)), ct, ("uid", uid));

        foreach (var (scopeId, role) in memberships)
        {
            if (role == "owner")
            {
                var otherMembers = await Rows(c, tx, """
                    select email, user_id, role from members
                    where scope_id = @sid and (user_id is null or user_id <> @uid)
                    order by added_at
                    """, r => (Email: r.GetString(0), UserId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Role: r.GetString(2)),
                    ct, ("sid", scopeId), ("uid", uid));

                var nextOwner = otherMembers.FirstOrDefault(m => m.UserId != null && m.Role == "editor");
                if (nextOwner.Email == null)
                    nextOwner = otherMembers.FirstOrDefault(m => m.Role == "editor");

                if (nextOwner.Email != null)
                {
                    await Exec(c, tx, "update members set role = 'owner' where scope_id = @sid and email = @email", ct,
                        ("sid", scopeId), ("email", nextOwner.Email));
                    await Exec(c, tx, "delete from members where scope_id = @sid and user_id = @uid", ct,
                        ("sid", scopeId), ("uid", uid));
                    await Audit(c, tx, uid, scopeId, "transfer_ownership", ct, new { new_owner = nextOwner.Email });
                }
                else
                {
                    await Exec(c, tx, "delete from scopes where id = @sid", ct, ("sid", scopeId));
                    await Audit(c, tx, uid, scopeId, "delete_orphan_scope", ct, new { id = Key(scopeId) });
                }
            }
            else
            {
                await Exec(c, tx, "delete from members where scope_id = @sid and user_id = @uid", ct,
                    ("sid", scopeId), ("uid", uid));
            }
        }

        await Exec(c, tx, "delete from members where user_id = @uid or email = @email", ct,
            ("uid", uid), ("email", StoreRules.Norm(user.Email)));

        await Exec(c, tx, "delete from users where id = @uid", ct, ("uid", uid));

        await Audit(c, tx, uid, null, "account_delete", ct, new { email = user.Email, issuer = user.Issuer, subject = user.Subject });
    }, ct);

    public Task<int> CompactTombstones(TimeSpan retention, CancellationToken ct = default) => Tx(async (c, tx) =>
    {
        var cutoff = DateTime.UtcNow - retention;

        var scopesToUpdate = await Rows(c, tx, """
            select scope_id, max(revision) from items
            where kind = 'deleted' and updated_at <= @cutoff
            group by scope_id
            """, r => (ScopeId: r.GetGuid(0), MaxRev: r.GetInt64(1)), ct, ("cutoff", cutoff));

        foreach (var (scopeId, maxRev) in scopesToUpdate)
        {
            await Exec(c, tx, "update scopes set compacted_revision = greatest(compacted_revision, @maxRev) where id = @sid", ct,
                ("maxRev", maxRev), ("sid", scopeId));
        }

        var deleted = await Exec(c, tx, "delete from items where kind = 'deleted' and updated_at <= @cutoff", ct,
            ("cutoff", cutoff));

        if (deleted > 0)
        {
            await Audit(c, tx, null, null, "compact_tombstones", ct, new { deleted, retention_days = retention.TotalDays });
        }

        return deleted;
    }, ct: ct);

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
        ExecSync(c, tx, "select pg_advisory_xact_lock(46046)");
        ExecSync(c, tx, "create table if not exists schema_version (version int not null)");
        var current = Cmd(c, tx, "select max(version) from schema_version").ExecuteScalar() is int v ? v : 0;
        if (current > known)
            throw new InvalidOperationException($"The database schema is version {current}; this server knows up to {known}. Run a newer server.");
        foreach (var (version, name) in steps.Where(s => s.Version > current))
        {
            using var sql = new StreamReader(assembly.GetManifestResourceStream(name)!);
            ExecSync(c, tx, sql.ReadToEnd());
            ExecSync(c, tx, "insert into schema_version (version) values (@v)", ("v", version));
        }
        tx.Commit();
    }
}
