using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>
/// The rules every <see cref="ISharedStore"/> keeps (ADR 0046, point 8). Each store runs these through a subclass:
/// <see cref="SharedStoreTests"/> (JSON file) always, <see cref="PgSharedStoreTests"/> when a test database is configured.
/// </summary>
public abstract class SharedStoreContract : IDisposable
{
    protected static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");
    protected static readonly User Bob = new(TestAuth.Issuer, "oid-bob", "Bob@X.com");
    protected static readonly User Eve = new(TestAuth.Issuer, "oid-eve", "eve@x.com");

    /// <summary>Opens this test's storage: empty the first time, the same data on every later call (a restart).</summary>
    protected abstract ISharedStore Open(StoreLimits? limits = null);

    public abstract void Dispose();

    /// <summary>The store serves from one process only (the JSON file), so concurrency is tested on one instance.</summary>
    protected virtual bool OneProcessOnly => false;

    protected static RequestDef Req(string id, string url = "http://x") => new() { Id = id, Name = id, Url = url };
    protected static ItemChange Put(string id, long baseRev, string url = "http://x") => new(id, baseRev, Req(id, url));

    (ISharedStore, string) Shared()
    {
        var s = Open();
        return (s, s.Create(Alice, "API"));
    }

    [Fact]
    public void Creator_is_owner_and_sees_the_collection()
    {
        var (s, _) = Shared();
        var c = Assert.Single(s.List(Alice));
        Assert.Equal(("API", "owner"), (c.Name, c.Role));
    }

    [Fact]
    public void Collection_is_invisible_until_invited()
    {
        var (s, id) = Shared();
        Assert.Empty(s.List(Bob));
        Assert.Throws<AccessDeniedException>(() => s.Pull(Bob, id, 0));
    }

    [Fact]
    public void Invited_user_gets_access_after_accepting_matching_the_email_case_insensitively()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, " BOB@x.com ");

        s.Accept(Bob, id);

        Assert.Equal("editor", Assert.Single(s.List(Bob)).Role);
        Assert.Contains(s.Members(Bob, id), m => m.Email == "bob@x.com");
    }

    [Fact]
    public void An_invite_gives_nothing_until_accepted()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);

        Assert.Empty(s.List(Bob));
        Assert.Throws<AccessDeniedException>(() => s.Pull(Bob, id, 0));
        Assert.Throws<AccessDeniedException>(() => s.Push(Bob, id, new[] { Put("a", 0) }));
        Assert.Equal(new Invitation(id, "API", "alice@x.com"), Assert.Single(s.Invitations(Bob)));
        Assert.Equal("invited", Assert.Single(s.Members(Alice, id), m => m.Email == "bob@x.com").Role);
    }

    [Fact]
    public void Declining_removes_the_invite_and_the_owner_can_invite_again()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);

        s.Decline(Bob, id);

        Assert.Empty(s.Invitations(Bob));
        Assert.DoesNotContain(s.Members(Alice, id), m => m.Email == "bob@x.com");
        Assert.Throws<AccessDeniedException>(() => s.Accept(Bob, id));
        s.Invite(Alice, id, Bob.Email);
        Assert.Single(s.Invitations(Bob));
    }

    [Fact]
    public void Only_the_invited_verified_address_can_answer_an_invite()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        var unverified = Bob with { Subject = "oid-unverified", EmailVerified = false };

        Assert.Empty(s.Invitations(Eve));
        Assert.Empty(s.Invitations(unverified));
        Assert.Throws<AccessDeniedException>(() => s.Accept(Eve, id));
        Assert.Throws<AccessDeniedException>(() => s.Accept(unverified, id));
        Assert.Throws<AccessDeniedException>(() => s.Decline(unverified, id));
        Assert.Single(s.Invitations(Bob)); // still open for the verified owner of the address
    }

    [Fact]
    public void Accepting_twice_or_as_a_member_changes_nothing()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);

        s.Accept(Bob, id);
        s.Accept(Alice, id);

        Assert.Equal(2, s.Members(Alice, id).Count);
        Assert.Empty(s.Invitations(Bob));
    }

    [Fact]
    public void Answering_an_invite_to_a_collection_that_does_not_exist_is_no_such_invite()
    {
        var s = Open();
        Assert.Throws<AccessDeniedException>(() => s.Accept(Bob, "nope"));
        Assert.Throws<AccessDeniedException>(() => s.Decline(Bob, Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void Only_the_owner_can_invite_remove_or_delete()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);

        Assert.Throws<AccessDeniedException>(() => s.Invite(Bob, id, Eve.Email));
        Assert.Throws<AccessDeniedException>(() => s.RemoveMember(Bob, id, Alice.Email));
        Assert.Throws<AccessDeniedException>(() => s.Delete(Bob, id));
    }

    [Fact]
    public void Same_email_with_another_object_id_cannot_take_an_invite()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id); // binds the seat to Bob's issuer and subject

        var impostor = new User(TestAuth.Issuer, "oid-other", Bob.Email);

        Assert.Empty(s.List(impostor));
        Assert.Throws<AccessDeniedException>(() => s.Pull(impostor, id, 0));
    }

    [Fact]
    public void The_same_subject_from_another_issuer_is_another_user()
    {
        var (s, id) = Shared();
        var lookalike = Alice with { Issuer = "https://other.test" };

        Assert.Empty(s.List(lookalike));
        Assert.Throws<AccessDeniedException>(() => s.Pull(lookalike, id, 0));
    }

    [Fact]
    public void A_member_keeps_the_seat_when_the_address_changes_and_the_old_address_claims_nothing()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);
        var renamed = Bob with { Email = "robert@x.com" };

        Assert.Single(s.List(renamed));
        var newOwnerOfOldAddress = new User(TestAuth.Issuer, "oid-new-owner-of-old-address", Bob.Email);
        Assert.Empty(s.List(newOwnerOfOldAddress));
        Assert.Empty(s.Invitations(newOwnerOfOldAddress));

        s.RemoveMember(renamed, id, null); // leaving needs no address
        Assert.Empty(s.List(renamed));
    }

    [Fact]
    public void Removed_member_loses_access_and_the_owner_cannot_be_removed()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);

        s.RemoveMember(Alice, id, Bob.Email);

        Assert.Throws<AccessDeniedException>(() => s.Pull(Bob, id, 0));
        Assert.Throws<InvalidInputException>(() => s.RemoveMember(Alice, id, Alice.Email));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nobody")]
    public void Invite_rejects_a_bad_address(string email)
    {
        var (s, id) = Shared();
        Assert.Throws<InvalidInputException>(() => s.Invite(Alice, id, email));
    }

    [Fact]
    public void Create_rejects_an_empty_name()
    {
        Assert.Throws<InvalidInputException>(() => Open().Create(Alice, "  "));
    }

    [Fact]
    public void Push_then_pull_returns_only_what_changed_since()
    {
        var (s, id) = Shared();
        var r1 = s.Push(Alice, id, new[] { Put("a", 0), Put("b", 0) });
        Assert.Equal(2, r1.Accepted.Count);

        s.Push(Alice, id, new[] { Put("a", r1.Accepted[0].Revision, "http://new") });
        var pull = s.Pull(Alice, id, r1.Revision);

        Assert.Equal("http://new", Assert.Single(pull.Items).Request!.Url);
        Assert.Equal(3, pull.Revision);
    }

    [Fact]
    public void A_pulled_item_carries_its_content_and_who_pushed_it()
    {
        var (s, id) = Shared();
        var folder = new Folder { Id = "f", Name = "auth", PreRequestScript = "gm.environment.set('a', 1)" };
        s.Push(Alice, id, new[] { new ItemChange("r", 0, new RequestDef { Id = "r", Name = "login", Method = "POST", Url = "http://x", FolderId = "f" }),
                                  new ItemChange("f", 0, null, folder) });

        var items = s.Pull(Alice, id, 0).Items.ToDictionary(i => i.Id);

        Assert.Equal(("login", "POST", "f"), (items["r"].Request!.Name, items["r"].Request!.Method, items["r"].Request!.FolderId));
        Assert.Equal(folder.ContentHash(), items["f"].Folder!.ContentHash());
        Assert.All(items.Values, i => Assert.Equal("alice@x.com", i.UpdatedBy));
    }

    [Fact]
    public void Push_on_a_stale_base_is_a_conflict_carrying_the_server_version()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);
        var first = s.Push(Alice, id, new[] { Put("a", 0) });
        s.Push(Bob, id, new[] { Put("a", first.Accepted[0].Revision, "http://bob") });

        var late = s.Push(Alice, id, new[] { Put("a", first.Accepted[0].Revision, "http://alice") });

        Assert.Empty(late.Accepted);
        Assert.Equal("http://bob", Assert.Single(late.Conflicts).Request!.Url);
    }

    [Fact]
    public void Delete_leaves_a_tombstone_other_clients_can_pull()
    {
        var (s, id) = Shared();
        var r = s.Push(Alice, id, new[] { Put("a", 0) });
        s.Push(Alice, id, new[] { new ItemChange("a", r.Accepted[0].Revision, null) });

        var pull = s.Pull(Alice, id, r.Revision);

        Assert.Null(Assert.Single(pull.Items).Request);
    }

    [Fact]
    public void Push_rejects_a_change_whose_request_id_differs()
    {
        var (s, id) = Shared();
        Assert.Throws<InvalidInputException>(() => s.Push(Alice, id, new[] { new ItemChange("a", 0, Req("other")) }));
    }

    [Fact]
    public void Stale_base_on_an_unknown_request_conflicts_instead_of_crashing()
    {
        var (s, id) = Shared();
        var r = s.Push(Alice, id, new[] { Put("ghost", 5) });
        Assert.Null(Assert.Single(r.Conflicts).Request);
    }

    [Fact]
    public void Data_survives_a_restart()
    {
        var a = Open();
        var id = a.Create(Alice, "API");
        a.Invite(Alice, id, Bob.Email);
        a.Accept(Bob, id);
        a.Push(Alice, id, new[] { Put("a", 0) });

        var b = Open();

        Assert.Equal("a", Assert.Single(b.Pull(Bob, id, 0).Items).Id);
    }

    [Fact]
    public void An_all_conflict_push_changes_nothing()
    {
        var (s, id) = Shared();
        var first = s.Push(Alice, id, new[] { Put("a", 0) });

        var late = s.Push(Alice, id, new[] { Put("a", 0, "http://x/late") });

        Assert.Empty(late.Accepted);
        Assert.Equal(first.Revision, late.Revision);
    }

    [Fact]
    public void Deleted_collection_is_gone_for_everyone()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);
        s.Delete(Alice, id);
        Assert.Empty(s.List(Alice));
        Assert.Empty(s.List(Bob));
    }

    [Fact]
    public void Parallel_pushes_to_one_collection_keep_revisions_strict_and_lose_nothing()
    {
        var (s, id) = Shared();
        var stores = OneProcessOnly ? [s] : Enumerable.Range(0, 4).Select(_ => Open()).ToArray(); // like four server processes on one database

        var results = Enumerable.Range(0, 40).AsParallel().WithDegreeOfParallelism(8)
            .Select(i => stores[i % stores.Length].Push(Alice, id, new[] { Put($"r{i}", 0) })).ToList();

        var revisions = results.SelectMany(r => r.Accepted).Select(a => a.Revision).Order().ToList();
        Assert.Equal(Enumerable.Range(1, 40).Select(i => (long)i), revisions);  // each push its own revision, none reused
        var pulled = Open().Pull(Alice, id, 0);
        Assert.Equal(40, pulled.Revision);
        Assert.Equal(40, pulled.Items.Count);
    }

    [Fact]
    public void Push_with_same_key_is_idempotent_and_returns_first_answer_without_reapplying()
    {
        var (s, id) = Shared();
        var r1 = s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        Assert.Single(r1.Accepted);
        Assert.Equal(1, r1.Revision);

        // Sent again with same key: returns same result, no duplicate item or new revision
        var r2 = s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        Assert.Single(r2.Accepted);
        Assert.Equal(1, r2.Revision);

        var pull = s.Pull(Alice, id, 0);
        Assert.Equal(1, pull.Revision);
        Assert.Single(pull.Items);
    }

    [Fact]
    public void Receipt_returns_stored_result_for_members_and_throws_for_non_members()
    {
        var (s, id) = Shared();
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);

        var r = s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        var receiptAlice = s.Receipt(Alice, id, "k1");
        Assert.NotNull(receiptAlice);
        Assert.Equal(r.Revision, receiptAlice.Revision);
        Assert.Single(receiptAlice.Accepted);

        var receiptBob = s.Receipt(Bob, id, "k1");
        Assert.NotNull(receiptBob);
        Assert.Equal(r.Revision, receiptBob.Revision);

        Assert.Null(s.Receipt(Alice, id, "unknown-key"));
        Assert.Throws<AccessDeniedException>(() => s.Receipt(Eve, id, "k1"));
    }

    [Fact]
    public void An_all_conflict_push_does_not_create_a_receipt()
    {
        var (s, id) = Shared();
        s.Push(Alice, id, new[] { Put("a", 0) });

        var conflict = s.Push(Alice, id, new[] { Put("a", 0, "http://x/stale") }, "k-conflict");
        Assert.Empty(conflict.Accepted);
        Assert.Single(conflict.Conflicts);

        Assert.Null(s.Receipt(Alice, id, "k-conflict"));
    }

    // ---- size caps (#68) ----

    static ItemChange Sized(string id, int chars, long baseRev = 0) => Put(id, baseRev, "http://x/" + new string('a', chars));

    [Fact]
    public void A_request_over_the_cap_is_refused_and_the_whole_push_changes_nothing()
    {
        var s = Open(new(MaxRequestBytes: 1_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000));
        var id = s.Create(Alice, "API");

        var e = Assert.Throws<TooLargeException>(() => s.Push(Alice, id, new[] { Put("small", 0), Sized("big", 2_000) }));

        Assert.Contains("big", e.Message);
        Assert.Empty(s.Pull(Alice, id, 0).Items);
    }

    [Fact]
    public void A_push_that_takes_a_collection_over_its_cap_is_refused_and_other_collections_are_unaffected()
    {
        var s = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 5_000, MaxStoreBytes: 1_000_000));
        var full = s.Create(Alice, "Full");
        var other = s.Create(Alice, "Other");
        s.Push(Alice, full, new[] { Sized("a", 3_000) });

        var e = Assert.Throws<TooLargeException>(() => s.Push(Alice, full, new[] { Sized("b", 3_000) }));

        Assert.Contains("\"Full\"", e.Message);
        Assert.Single(s.Pull(Alice, full, 0).Items);
        Assert.Equal(1, s.Pull(Alice, full, 0).Revision);
        Assert.Single(s.Push(Alice, other, new[] { Sized("c", 3_000) }).Accepted);
    }

    [Fact]
    public void A_push_that_takes_the_whole_store_over_its_cap_is_refused()
    {
        var s = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 10_000, MaxStoreBytes: 6_000));
        var one = s.Create(Alice, "One");
        var two = s.Create(Alice, "Two");
        s.Push(Alice, one, new[] { Sized("a", 3_000) });

        Assert.Throws<TooLargeException>(() => s.Push(Alice, two, new[] { Sized("b", 3_000) }));

        Assert.Empty(s.Pull(Alice, two, 0).Items);
    }

    [Fact]
    public void A_collection_over_a_lowered_cap_can_still_shrink_but_not_grow()
    {
        var roomy = Open();
        var id = roomy.Create(Alice, "API");
        roomy.Push(Alice, id, new[] { Sized("a", 3_000), Sized("b", 3_000) });
        var tight = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 2_000, MaxStoreBytes: 2_000));

        Assert.Throws<TooLargeException>(() => tight.Push(Alice, id, new[] { Put("c", 0) }));
        Assert.Equal(2, tight.Pull(Alice, id, 0).Revision);                                    // a refused push changes nothing
        Assert.Single(tight.Push(Alice, id, new[] { new ItemChange("a", 1, null) }).Accepted); // a delete always goes through
    }

    [Fact]
    public void Backup_and_restore_preserves_collections_items_and_receipts()
    {
        var s = Open();
        var id = s.Create(Alice, "BackupTest");
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);
        var pushRes = s.Push(Alice, id, [Put("req-1", 0, "http://x/1"), Put("req-2", 0, "http://x/2")], "key-1");
        Assert.Equal(2, pushRes.Accepted.Count);

        var tempFile = Path.Combine(Path.GetTempPath(), $"ghostman_backup_{Guid.NewGuid():N}.json");
        try
        {
            s.Backup(tempFile);
            Assert.True(File.Exists(tempFile));

            // Modify store state
            s.Push(Alice, id, [Put("req-1", 1, "http://x/modified")], "key-2");
            var pullBefore = s.Pull(Alice, id, 0);
            Assert.Equal(3, pullBefore.Revision);

            // Restore from backup
            s.Restore(tempFile);

            var list = s.List(Alice);
            var col = Assert.Single(list);
            Assert.Equal("BackupTest", col.Name);

            var members = s.Members(Alice, id);
            Assert.Equal(2, members.Count);

            var pullAfter = s.Pull(Alice, id, 0);
            Assert.Equal(2, pullAfter.Revision);
            Assert.Equal(2, pullAfter.Items.Count);

            var receipt = s.Receipt(Alice, id, "key-1");
            Assert.NotNull(receipt);
            Assert.Equal(2, receipt.Revision);

            var receipt2 = s.Receipt(Alice, id, "key-2");
            Assert.Null(receipt2);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Disaster_recovery_drill_restore_into_empty_store_preserves_invariants_and_data()
    {
        var (s1, id) = Shared();
        s1.Invite(Alice, id, Bob.Email);
        s1.Accept(Bob, id);

        var p1 = s1.Push(Alice, id, [Put("req-1", 0, "http://x/1"), Put("req-2", 0, "http://x/2")], "key-init");
        Assert.Equal(2, p1.Accepted.Count);
        var p2 = s1.Push(Bob, id, [Put("req-1", 1, "http://x/1-edited")], "key-edit");
        Assert.Single(p2.Accepted);

        var tempFile = Path.Combine(Path.GetTempPath(), $"ghostman_dr_drill_{Guid.NewGuid():N}.json");
        try
        {
            s1.Backup(tempFile);
            Assert.True(File.Exists(tempFile));

            var (s2, _) = Shared();
            s2.Restore(tempFile);

            var list = s2.List(Alice);
            var col = Assert.Single(list);
            Assert.Equal("API", col.Name);
            var members = s2.Members(Alice, id);
            Assert.Equal(2, members.Count);

            var pull = s2.Pull(Alice, id, 0);
            Assert.Equal(3, pull.Revision);
            Assert.Equal(2, pull.Items.Count);
            var req1 = pull.Items.Single(i => i.Id == "req-1");
            Assert.Equal("http://x/1-edited", req1.Request?.Url);

            var r1 = s2.Receipt(Alice, id, "key-init");
            Assert.NotNull(r1);
            Assert.Equal(2, r1.Revision);
            var r2 = s2.Receipt(Bob, id, "key-edit");
            Assert.NotNull(r2);
            Assert.Equal(3, r2.Revision);

            var conflict = s2.Push(Alice, id, [Put("req-1", 1, "http://x/stale")]);
            Assert.Single(conflict.Conflicts);

            var p3 = s2.Push(Alice, id, [Put("req-3", 0, "http://x/3")], "key-post-restore");
            Assert.Single(p3.Accepted);
            Assert.Equal(4, p3.Revision);
            Assert.Equal(4, s2.Pull(Alice, id, 0).Revision);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ExportAccount_returns_owned_collections_requests_and_folders()
    {
        var s = Open();
        var id1 = s.Create(Alice, "AliceCollection");
        s.Push(Alice, id1, [
            new ItemChange("f-1", 0, null, new Folder { Id = "f-1", Name = "Auth" }),
            Put("r-1", 0, "http://x/login")
        ]);

        var id2 = s.Create(Bob, "BobCollection");
        s.Invite(Bob, id2, Alice.Email);
        s.Accept(Alice, id2);

        var export = s.ExportAccount(Alice);
        Assert.Equal("alice@x.com", export.Email);
        var col = Assert.Single(export.Collections);
        Assert.Equal("AliceCollection", col.Name);
        Assert.Single(col.Folders);
        Assert.Equal("Auth", col.Folders[0].Name);
        Assert.Single(col.Requests);
        Assert.Equal("r-1", col.Requests[0].Id);
    }

    [Fact]
    public void DeleteAccount_transfers_ownership_when_other_members_exist()
    {
        var s = Open();
        var id = s.Create(Alice, "TeamWork");
        s.Invite(Alice, id, Bob.Email);
        s.Accept(Bob, id);
        s.Push(Alice, id, [Put("r-1", 0)]);

        s.DeleteAccount(Alice);

        // Alice has no collections left
        Assert.Empty(s.List(Alice));

        // Bob is now the owner of TeamWork
        var bobCols = s.List(Bob);
        var bobCol = Assert.Single(bobCols);
        Assert.Equal("TeamWork", bobCol.Name);
        Assert.Equal("owner", bobCol.Role);

        // Members list contains Bob as owner and no Alice
        var members = s.Members(Bob, id);
        var bobMember = Assert.Single(members);
        Assert.Equal("bob@x.com", bobMember.Email.ToLowerInvariant());
        Assert.Equal("owner", bobMember.Role);
    }

    [Fact]
    public void DeleteAccount_deletes_scope_when_no_other_members_exist()
    {
        var s = Open();
        var id = s.Create(Alice, "SoloWork");
        s.Push(Alice, id, [Put("r-1", 0)]);

        s.DeleteAccount(Alice);

        Assert.Empty(s.List(Alice));
        Assert.Throws<AccessDeniedException>(() => s.Pull(Alice, id, 0));
    }

    [Fact]
    public void DeleteAccount_removes_user_from_other_collections_and_invitations()
    {
        var s = Open();
        var bobCol = s.Create(Bob, "BobProject");
        s.Invite(Bob, bobCol, Alice.Email);
        s.Accept(Alice, bobCol);

        var eveCol = s.Create(Eve, "EveProject");
        s.Invite(Eve, eveCol, Alice.Email); // unaccepted invite

        Assert.Single(s.Invitations(Alice));

        s.DeleteAccount(Alice);

        // Alice is no longer in Bob's collection
        var bobMembers = s.Members(Bob, bobCol);
        Assert.DoesNotContain(bobMembers, m => m.Email.Equals("alice@x.com", StringComparison.OrdinalIgnoreCase));

        // Alice has no pending invitations
        Assert.Empty(s.Invitations(Alice));
    }

    [Fact]
    public void CompactTombstones_purges_tombstones_and_updates_compacted_revision()
    {
        var s = Open();
        var id = s.Create(Alice, "CompactionTest");

        s.Push(Alice, id, [Put("r-1", 0), Put("r-2", 0)]);
        s.Push(Alice, id, [new ItemChange("r-1", 1, null)]); // tombstone at rev 3

        var pullBefore = s.Pull(Alice, id, 1);
        Assert.False(pullBefore.FullResyncRequired);
        Assert.Equal(2, pullBefore.Items.Count);

        var pruned = s.CompactTombstones(TimeSpan.Zero);
        Assert.Equal(1, pruned);

        // since < compacted_revision (since=1, compacted_rev=3) -> triggers full resync
        var pullOutdated = s.Pull(Alice, id, 1);
        Assert.True(pullOutdated.FullResyncRequired);

        // since=0 (initial full pull) -> never full resync required, returns active items
        var pullZero = s.Pull(Alice, id, 0);
        Assert.False(pullZero.FullResyncRequired);
        Assert.Single(pullZero.Items);
        Assert.Equal("r-2", pullZero.Items[0].Id);

        // since=3 (up to date) -> no full resync, empty items
        var pullCurrent = s.Pull(Alice, id, 3);
        Assert.False(pullCurrent.FullResyncRequired);
        Assert.Empty(pullCurrent.Items);
    }

    [Fact]
    public void EnsurePersonalScope_creates_personal_scope_on_first_call_and_returns_existing_on_subsequent_calls()
    {
        var s = Open();
        var p1 = s.EnsurePersonalScope(Alice);
        Assert.NotNull(p1);
        Assert.False(string.IsNullOrEmpty(p1.Id));
        Assert.Equal("Personal Workspace", p1.Name);
        Assert.Equal(0, p1.Revision);

        var p2 = s.EnsurePersonalScope(Alice);
        Assert.Equal(p1.Id, p2.Id);
        Assert.Equal(p1.Name, p2.Name);
        Assert.Equal(p1.Revision, p2.Revision);

        // Personal scope is not listed as a shared collection
        Assert.Empty(s.List(Alice));
    }

    [Fact]
    public void EnsurePersonalScope_is_isolated_between_different_users()
    {
        var s = Open();
        var aliceScope = s.EnsurePersonalScope(Alice);
        var bobScope = s.EnsurePersonalScope(Bob);

        Assert.NotEqual(aliceScope.Id, bobScope.Id);

        // Alice cannot access Bob's personal scope
        Assert.Throws<AccessDeniedException>(() => s.Pull(Alice, bobScope.Id, 0));
        Assert.Throws<AccessDeniedException>(() => s.Push(Alice, bobScope.Id, [new ItemChange("c-1", 0, null)]));

        // Bob cannot access Alice's personal scope
        Assert.Throws<AccessDeniedException>(() => s.Pull(Bob, aliceScope.Id, 0));
        Assert.Throws<AccessDeniedException>(() => s.Push(Bob, aliceScope.Id, [new ItemChange("c-1", 0, null)]));
    }

    [Fact]
    public void Personal_scope_supports_pushing_and_pulling_collections_as_items()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        var colDef = new CollectionDef("col-1", "My API Collection", "a0", [new Variable { Key = "host", Value = "api.local" }]);
        var pushRes = s.Push(Alice, scope.Id, [new ItemChange("col-1", 0, null, null, colDef)]);
        Assert.Single(pushRes.Accepted);
        Assert.Equal(1, pushRes.Accepted[0].Revision);
        Assert.Equal(1, pushRes.Revision);

        // EnsurePersonalScope returns current revision
        var scopeNow = s.EnsurePersonalScope(Alice);
        Assert.Equal(1, scopeNow.Revision);

        // Pull returns the collection definition item
        var pull = s.Pull(Alice, scope.Id, 0);
        Assert.Equal(1, pull.Revision);
        var item = Assert.Single(pull.Items);
        Assert.Equal("col-1", item.Id);
        Assert.NotNull(item.Collection);
        Assert.Equal("My API Collection", item.Collection.Name);
        Assert.Equal("a0", item.Collection.OrderKey);
        Assert.NotNull(item.Collection.Variables);
        Assert.Single(item.Collection.Variables);
        Assert.Equal("host", item.Collection.Variables[0].Key);
        Assert.Equal("api.local", item.Collection.Variables[0].Value);

        // Updating the collection
        var colDef2 = new CollectionDef("col-1", "My Renamed Collection", "a1", [new Variable { Key = "host", Value = "api.prod" }]);
        var updateRes = s.Push(Alice, scope.Id, [new ItemChange("col-1", 1, null, null, colDef2)]);
        Assert.Single(updateRes.Accepted);
        Assert.Equal(2, updateRes.Accepted[0].Revision);

        // Deleting the collection leaves a tombstone
        var delRes = s.Push(Alice, scope.Id, [new ItemChange("col-1", 2, null, null, null)]);
        Assert.Single(delRes.Accepted);
        Assert.Equal(3, delRes.Accepted[0].Revision);

        var pullDel = s.Pull(Alice, scope.Id, 2);
        var tombstone = Assert.Single(pullDel.Items);
        Assert.Equal("col-1", tombstone.Id);
        Assert.Null(tombstone.Collection);
        Assert.Null(tombstone.Request);
        Assert.Null(tombstone.Folder);
    }

    [Fact]
    public void Personal_scope_supports_pushing_and_pulling_environments_and_globals()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        // 1. Push EnvironmentDef
        var envDef = new EnvironmentDef("env-1", "Staging", [new Variable { Key = "baseUrl", Value = "https://staging.api" }]);
        var pushEnv = s.Push(Alice, scope.Id, [new ItemChange("env-1", 0, null, null, null, envDef)]);
        Assert.Single(pushEnv.Accepted);
        Assert.Equal(1, pushEnv.Accepted[0].Revision);

        // 2. Push GlobalsDef
        var globDef = new GlobalsDef([new Variable { Key = "token", Value = "xyz123" }]);
        var pushGlob = s.Push(Alice, scope.Id, [new ItemChange("globals", 0, null, null, null, null, globDef)]);
        Assert.Single(pushGlob.Accepted);
        Assert.Equal(2, pushGlob.Accepted[0].Revision);

        // 3. Pull both
        var pull = s.Pull(Alice, scope.Id, 0);
        Assert.Equal(2, pull.Revision);
        var envItem = Assert.Single(pull.Items.Where(i => i.Id == "env-1"));
        Assert.NotNull(envItem.Environment);
        Assert.Equal("Staging", envItem.Environment.Name);
        Assert.Single(envItem.Environment.Variables!);
        Assert.Equal("baseUrl", envItem.Environment.Variables![0].Key);

        var globItem = Assert.Single(pull.Items.Where(i => i.Id == "globals"));
        Assert.NotNull(globItem.Globals);
        Assert.Single(globItem.Globals.Variables!);
        Assert.Equal("token", globItem.Globals.Variables![0].Key);

        // 4. Delete environment -> leaves tombstone
        var delEnv = s.Push(Alice, scope.Id, [new ItemChange("env-1", 1, null, null, null, null, null)]);
        Assert.Single(delEnv.Accepted);
        Assert.Equal(3, delEnv.Accepted[0].Revision);

        var pullDel = s.Pull(Alice, scope.Id, 2);
        var tombstone = Assert.Single(pullDel.Items);
        Assert.Equal("env-1", tombstone.Id);
        Assert.Null(tombstone.Environment);
        Assert.Null(tombstone.Globals);
    }

    [Fact]
    public void Pushing_environments_or_globals_to_shared_collection_scope_is_rejected()
    {
        var (s, sharedColId) = Shared();

        var envDef = new EnvironmentDef("env-1", "Production", []);
        var exEnv = Assert.Throws<InvalidInputException>(() =>
            s.Push(Alice, sharedColId, [new ItemChange("env-1", 0, null, null, null, envDef)]));
        Assert.Contains("personal workspace", exEnv.Message, StringComparison.OrdinalIgnoreCase);

        var globDef = new GlobalsDef([]);
        var exGlob = Assert.Throws<InvalidInputException>(() =>
            s.Push(Alice, sharedColId, [new ItemChange("globals", 0, null, null, null, null, globDef)]));
        Assert.Contains("personal workspace", exGlob.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Push_conflict_on_collection_returns_conflict_with_server_version()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        var first = s.Push(Alice, scope.Id, [new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Server Name", "a0", [new Variable { Key = "k1", Value = "v1" }]))]);
        Assert.Single(first.Accepted);
        Assert.Equal(1, first.Accepted[0].Revision);

        // Stale push on base rev 0
        var stale = s.Push(Alice, scope.Id, [new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Local Rename", "a1", []))]);
        Assert.Empty(stale.Accepted);
        var conflict = Assert.Single(stale.Conflicts);
        Assert.Equal("c-1", conflict.Id);
        Assert.Equal(1, conflict.Revision);
        Assert.NotNull(conflict.Collection);
        Assert.Equal("Server Name", conflict.Collection.Name);
        Assert.Equal("a0", conflict.Collection.OrderKey);
        Assert.Single(conflict.Collection.Variables!);
    }

    [Fact]
    public void Push_conflict_on_environment_returns_conflict_with_server_version()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        var first = s.Push(Alice, scope.Id, [new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Server Env", [new Variable { Key = "k2", Value = "v2" }]))]);
        Assert.Single(first.Accepted);
        Assert.Equal(1, first.Accepted[0].Revision);

        // Stale push on base rev 0
        var stale = s.Push(Alice, scope.Id, [new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Local Env", []))]);
        Assert.Empty(stale.Accepted);
        var conflict = Assert.Single(stale.Conflicts);
        Assert.Equal("e-1", conflict.Id);
        Assert.Equal(1, conflict.Revision);
        Assert.NotNull(conflict.Environment);
        Assert.Equal("Server Env", conflict.Environment.Name);
        Assert.Single(conflict.Environment.Variables!);
    }

    [Fact]
    public void Pull_personal_workspace_at_revision_zero_returns_full_snapshot_for_first_sync_preview()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        s.Push(Alice, scope.Id, [
            new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Col1", "a0", [])),
            new ItemChange("f-1", 0, null, new Folder { Id = "f-1", Name = "Folder1" }),
            new ItemChange("r-1", 0, new RequestDef { Id = "r-1", Name = "Req1", Method = "GET", Url = "https://example.com" }),
            new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Env1", [])),
            new ItemChange("globals", 0, null, null, null, null, new GlobalsDef([new Variable { Key = "g", Value = "1" }]))
        ]);

        var snapshot = s.Pull(Alice, scope.Id, 0);
        Assert.Equal(5, snapshot.Revision);
        Assert.False(snapshot.FullResyncRequired);
        Assert.Equal(5, snapshot.Items.Count);

        Assert.NotNull(Assert.Single(snapshot.Items.Where(i => i.Id == "c-1")).Collection);
        Assert.NotNull(Assert.Single(snapshot.Items.Where(i => i.Id == "f-1")).Folder);
        Assert.NotNull(Assert.Single(snapshot.Items.Where(i => i.Id == "r-1")).Request);
        Assert.NotNull(Assert.Single(snapshot.Items.Where(i => i.Id == "e-1")).Environment);
        Assert.NotNull(Assert.Single(snapshot.Items.Where(i => i.Id == "globals")).Globals);
    }

    [Fact]
    public void Push_receipt_records_strictly_omit_request_and_response_payload_bodies()
    {
        var s = Open();
        var scope = s.EnsurePersonalScope(Alice);

        var canarySecret = "CANARY_SECRET_IN_REQUEST_BODY_12345";
        var res = s.Push(Alice, scope.Id, [
            new ItemChange("r-sec", 0, new RequestDef
            {
                Id = "r-sec",
                Name = "ReqWithSecret",
                Body = canarySecret,
                Headers = [new KeyValue("X-Secret", canarySecret)]
            })
        ], "receipt-key-1");

        Assert.Single(res.Accepted);

        var receipt = s.Receipt(Alice, scope.Id, "receipt-key-1");
        Assert.NotNull(receipt);
        Assert.Single(receipt.Accepted);
        Assert.Equal("r-sec", receipt.Accepted[0].Id);
        // The accepted item in push receipt must strip all bodies and definitions (ADR 0049, ADR 0050)
        Assert.Null(receipt.Accepted[0].Request);
        Assert.Null(receipt.Accepted[0].Folder);
        Assert.Null(receipt.Accepted[0].Collection);
        Assert.Null(receipt.Accepted[0].Environment);
        Assert.Null(receipt.Accepted[0].Globals);

        // Serialize receipt to JSON string to assert canary string is completely absent
        var serializedReceipt = System.Text.Json.JsonSerializer.Serialize(receipt);
        Assert.DoesNotContain(canarySecret, serializedReceipt);
    }
}

/// <summary>The JSON-file store: the contract, plus what is about its file.</summary>
public class SharedStoreTests : SharedStoreContract
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-store-{Guid.NewGuid():N}");
    string File_ => Path.Combine(dir, "shared.json");

    protected override ISharedStore Open(StoreLimits? limits = null) => new SharedStore(File_, limits);
    protected override bool OneProcessOnly => true;

    public override void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    [Fact]
    public void A_store_from_before_issuers_binds_used_seats_to_the_legacy_issuer_and_turns_unused_ones_into_invites()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(File_, """
            {"c1":{"Id":"c1","Name":"Old","Revision":0,"Items":{},"People":[
              {"Email":"alice@x.com","Role":"owner","Oid":"oid-alice"},
              {"Email":"carol@x.com","Role":"editor","Oid":"oid-carol"},
              {"Email":"bob@x.com","Role":"editor","Oid":null}]}}
            """);
        var s = new SharedStore(File_, legacyIssuer: TestAuth.Issuer + "/"); // as configured, trailing slash and all

        Assert.Equal("owner", Assert.Single(s.List(Alice)).Role);
        Assert.Single(s.List(new User(TestAuth.Issuer, "oid-carol", "carol@x.com"))); // used: Carol syncs as before
        Assert.Empty(s.List(new User(TestAuth.Issuer, "oid-impostor", "carol@x.com")));
        Assert.Empty(s.List(Bob)); // never used: an invite Bob has to accept (ADR 0033, point 10)
        Assert.Equal("c1", Assert.Single(s.Invitations(Bob)).Id);

        s.Invite(Alice, "c1", Eve.Email); // a write persists the stamped seats
        Assert.DoesNotContain("Oid", File.ReadAllText(File_));
        Assert.Single(new SharedStore(File_).List(Alice)); // reopens without a legacy issuer
    }

    [Fact]
    public void A_store_with_seats_from_before_issuers_refuses_to_open_without_a_legacy_issuer()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(File_, """{"c1":{"Id":"c1","Name":"Old","People":[{"Email":"alice@x.com","Role":"owner","Oid":"oid-alice"}]}}""");
        Assert.Throws<InvalidOperationException>(() => new SharedStore(File_));
    }

    [Fact]
    public void A_failed_write_leaves_the_store_unchanged_and_a_retry_behaves_like_the_first_try()
    {
        var s = new SharedStore(File_);
        var id = s.Create(Alice, "API");
        Directory.CreateDirectory(File_ + ".tmp"); // the write can no longer create its temp file

        Assert.ThrowsAny<Exception>(() => s.Push(Alice, id, new[] { Put("a", 0) }));
        Assert.ThrowsAny<Exception>(() => s.Invite(Alice, id, Bob.Email));
        Assert.ThrowsAny<Exception>(() => s.Create(Alice, "second"));
        Assert.ThrowsAny<Exception>(() => s.Delete(Alice, id));

        Assert.Single(s.List(Alice));                                   // reads still work, nothing half-applied
        Assert.Empty(s.List(Bob));
        var pull = s.Pull(Alice, id, 0);
        Assert.Equal(0, pull.Revision);
        Assert.Empty(pull.Items);

        Directory.Delete(File_ + ".tmp");
        var retry = s.Push(Alice, id, new[] { Put("a", 0) });           // same push as before: accepted, not a bogus conflict
        Assert.Single(retry.Accepted);
        Assert.Empty(retry.Conflicts);
        Assert.Single(new SharedStore(File_).Pull(Alice, id, 0).Items); // and it really reached the disk
    }

    [Fact]
    public void A_refused_push_writes_nothing_to_the_file()
    {
        var roomy = new SharedStore(File_);
        var id = roomy.Create(Alice, "API");
        roomy.Push(Alice, id, new[] { Put("a", 0, "http://x/" + new string('a', 3_000)) });
        var tight = new SharedStore(File_, new(MaxRequestBytes: 10_000, MaxCollectionBytes: 2_000, MaxStoreBytes: 2_000));
        var before = File.ReadAllBytes(File_);

        Assert.Throws<TooLargeException>(() => tight.Push(Alice, id, new[] { Put("c", 0) }));

        Assert.Equal(before, File.ReadAllBytes(File_));
    }
}
