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

    async Task<(ISharedStore, string)> Shared()
    {
        var s = Open();
        return (s, await s.Create(Alice, "API"));
    }

    [Fact]
    public async Task Creator_is_owner_and_sees_the_collection()
    {
        var (s, _) = await Shared();
        var c = Assert.Single(await s.List(Alice));
        Assert.Equal(("API", "owner"), (c.Name, c.Role));
    }

    [Fact]
    public async Task Collection_is_invisible_until_invited()
    {
        var (s, id) = await Shared();
        Assert.Empty(await s.List(Bob));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Bob, id, 0));
    }

    [Fact]
    public async Task Invited_user_gets_access_after_accepting_matching_the_email_case_insensitively()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, " BOB@x.com ");

        await s.Accept(Bob, id);

        Assert.Equal("editor", Assert.Single(await s.List(Bob)).Role);
        Assert.Contains(await s.Members(Bob, id), m => m.Email == "bob@x.com");
    }

    [Fact]
    public async Task An_invite_gives_nothing_until_accepted()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);

        Assert.Empty(await s.List(Bob));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Bob, id, 0));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Push(Bob, id, new[] { Put("a", 0) }));
        Assert.Equal(new Invitation(id, "API", "alice@x.com"), Assert.Single(await s.Invitations(Bob)));
        Assert.Equal("invited", Assert.Single(await s.Members(Alice, id), m => m.Email == "bob@x.com").Role);
    }

    [Fact]
    public async Task Declining_removes_the_invite_and_the_owner_can_invite_again()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);

        await s.Decline(Bob, id);

        Assert.Empty(await s.Invitations(Bob));
        Assert.DoesNotContain(await s.Members(Alice, id), m => m.Email == "bob@x.com");
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Accept(Bob, id));
        await s.Invite(Alice, id, Bob.Email);
        Assert.Single(await s.Invitations(Bob));
    }

    [Fact]
    public async Task Only_the_invited_verified_address_can_answer_an_invite()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        var unverified = Bob with { Subject = "oid-unverified", EmailVerified = false };

        Assert.Empty(await s.Invitations(Eve));
        Assert.Empty(await s.Invitations(unverified));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Accept(Eve, id));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Accept(unverified, id));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Decline(unverified, id));
        Assert.Single(await s.Invitations(Bob)); // still open for the verified owner of the address
    }

    [Fact]
    public async Task Accepting_twice_or_as_a_member_changes_nothing()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);

        await s.Accept(Bob, id);
        await s.Accept(Alice, id);

        Assert.Equal(2, (await s.Members(Alice, id)).Count);
        Assert.Empty(await s.Invitations(Bob));
    }

    [Fact]
    public async Task Answering_an_invite_to_a_collection_that_does_not_exist_is_no_such_invite()
    {
        var s = Open();
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Accept(Bob, "nope"));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Decline(Bob, Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public async Task Only_the_owner_can_invite_remove_or_delete()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);

        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Invite(Bob, id, Eve.Email));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.RemoveMember(Bob, id, Alice.Email));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Delete(Bob, id));
    }

    [Fact]
    public async Task Same_email_with_another_object_id_cannot_take_an_invite()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id); // binds the seat to Bob's issuer and subject

        var impostor = new User(TestAuth.Issuer, "oid-other", Bob.Email);

        Assert.Empty(await s.List(impostor));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(impostor, id, 0));
    }

    [Fact]
    public async Task The_same_subject_from_another_issuer_is_another_user()
    {
        var (s, id) = await Shared();
        var lookalike = Alice with { Issuer = "https://other.test" };

        Assert.Empty(await s.List(lookalike));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(lookalike, id, 0));
    }

    [Fact]
    public async Task A_member_keeps_the_seat_when_the_address_changes_and_the_old_address_claims_nothing()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        var renamed = Bob with { Email = "robert@x.com" };

        Assert.Single(await s.List(renamed));
        var newOwnerOfOldAddress = new User(TestAuth.Issuer, "oid-new-owner-of-old-address", Bob.Email);
        Assert.Empty(await s.List(newOwnerOfOldAddress));
        Assert.Empty(await s.Invitations(newOwnerOfOldAddress));

        await s.RemoveMember(renamed, id, null); // leaving needs no address
        Assert.Empty(await s.List(renamed));
    }

    [Fact]
    public async Task Removed_member_loses_access_and_the_owner_cannot_be_removed()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);

        await s.RemoveMember(Alice, id, Bob.Email);

        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Bob, id, 0));
        await Assert.ThrowsAsync<InvalidInputException>(() => s.RemoveMember(Alice, id, Alice.Email));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nobody")]
    public async Task Invite_rejects_a_bad_address(string email)
    {
        var (s, id) = await Shared();
        await Assert.ThrowsAsync<InvalidInputException>(() => s.Invite(Alice, id, email));
    }

    [Fact]
    public async Task Create_rejects_an_empty_name()
    {
        await Assert.ThrowsAsync<InvalidInputException>(() => Open().Create(Alice, "  "));
    }

    [Fact]
    public async Task Push_then_pull_returns_only_what_changed_since()
    {
        var (s, id) = await Shared();
        var r1 = await s.Push(Alice, id, new[] { Put("a", 0), Put("b", 0) });
        Assert.Equal(2, r1.Accepted.Count);

        await s.Push(Alice, id, new[] { Put("a", r1.Accepted[0].Revision, "http://new") });
        var pull = await s.Pull(Alice, id, r1.Revision);

        Assert.Equal("http://new", Assert.Single(pull.Items).Request!.Url);
        Assert.Equal(3, pull.Revision);
    }

    [Fact]
    public async Task A_pulled_item_carries_its_content_and_who_pushed_it()
    {
        var (s, id) = await Shared();
        var folder = new Folder { Id = "f", Name = "auth", PreRequestScript = "gm.environment.set('a', 1)" };
        await s.Push(Alice, id, new[] { new ItemChange("r", 0, new RequestDef { Id = "r", Name = "login", Method = "POST", Url = "http://x", FolderId = "f" }),
                                  new ItemChange("f", 0, null, folder) });

        var items = (await s.Pull(Alice, id, 0)).Items.ToDictionary(i => i.Id);

        Assert.Equal(("login", "POST", "f"), (items["r"].Request!.Name, items["r"].Request!.Method, items["r"].Request!.FolderId));
        Assert.Equal(folder.ContentHash(), items["f"].Folder!.ContentHash());
        Assert.All(items.Values, i => Assert.Equal("alice@x.com", i.UpdatedBy));
    }

    [Fact]
    public async Task Push_on_a_stale_base_is_a_conflict_carrying_the_server_version()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        var first = await s.Push(Alice, id, new[] { Put("a", 0) });
        await s.Push(Bob, id, new[] { Put("a", first.Accepted[0].Revision, "http://bob") });

        var late = await s.Push(Alice, id, new[] { Put("a", first.Accepted[0].Revision, "http://alice") });

        Assert.Empty(late.Accepted);
        Assert.Equal("http://bob", Assert.Single(late.Conflicts).Request!.Url);
    }

    [Fact]
    public async Task Delete_leaves_a_tombstone_other_clients_can_pull()
    {
        var (s, id) = await Shared();
        var r = await s.Push(Alice, id, new[] { Put("a", 0) });
        await s.Push(Alice, id, new[] { new ItemChange("a", r.Accepted[0].Revision, null) });

        var pull = await s.Pull(Alice, id, r.Revision);

        Assert.Null(Assert.Single(pull.Items).Request);
    }

    [Fact]
    public async Task Push_rejects_a_change_whose_request_id_differs()
    {
        var (s, id) = await Shared();
        await Assert.ThrowsAsync<InvalidInputException>(() => s.Push(Alice, id, new[] { new ItemChange("a", 0, Req("other")) }));
    }

    [Fact]
    public async Task Stale_base_on_an_unknown_request_conflicts_instead_of_crashing()
    {
        var (s, id) = await Shared();
        var r = await s.Push(Alice, id, new[] { Put("ghost", 5) });
        Assert.Null(Assert.Single(r.Conflicts).Request);
    }

    [Fact]
    public async Task Data_survives_a_restart()
    {
        var a = Open();
        var id = await a.Create(Alice, "API");
        await a.Invite(Alice, id, Bob.Email);
        await a.Accept(Bob, id);
        await a.Push(Alice, id, new[] { Put("a", 0) });

        var b = Open();

        Assert.Equal("a", Assert.Single((await b.Pull(Bob, id, 0)).Items).Id);
    }

    [Fact]
    public async Task An_all_conflict_push_changes_nothing()
    {
        var (s, id) = await Shared();
        var first = await s.Push(Alice, id, new[] { Put("a", 0) });

        var late = await s.Push(Alice, id, new[] { Put("a", 0, "http://x/late") });

        Assert.Empty(late.Accepted);
        Assert.Equal(first.Revision, late.Revision);
    }

    [Fact]
    public async Task Deleted_collection_is_gone_for_everyone()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        await s.Delete(Alice, id);
        Assert.Empty(await s.List(Alice));
        Assert.Empty(await s.List(Bob));
    }

    [Fact]
    public async Task Parallel_pushes_to_one_collection_keep_revisions_strict_and_lose_nothing()
    {
        var (s, id) = await Shared();
        var stores = OneProcessOnly ? [s] : Enumerable.Range(0, 4).Select(_ => Open()).ToArray(); // like four server processes on one database

        var results = await Task.WhenAll(Enumerable.Range(0, 40)
            .Select(i => Task.Run(() => stores[i % stores.Length].Push(Alice, id, new[] { Put($"r{i}", 0) }))));

        var revisions = results.SelectMany(r => r.Accepted).Select(a => a.Revision).Order().ToList();
        Assert.Equal(Enumerable.Range(1, 40).Select(i => (long)i), revisions);  // each push its own revision, none reused
        var pulled = await Open().Pull(Alice, id, 0);
        Assert.Equal(40, pulled.Revision);
        Assert.Equal(40, pulled.Items.Count);
    }

    [Fact]
    public async Task Push_with_same_key_is_idempotent_and_returns_first_answer_without_reapplying()
    {
        var (s, id) = await Shared();
        var r1 = await s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        Assert.Single(r1.Accepted);
        Assert.Equal(1, r1.Revision);

        // Sent again with same key: returns same result, no duplicate item or new revision
        var r2 = await s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        Assert.Single(r2.Accepted);
        Assert.Equal(1, r2.Revision);

        var pull = await s.Pull(Alice, id, 0);
        Assert.Equal(1, pull.Revision);
        Assert.Single(pull.Items);
    }

    [Fact]
    public async Task Receipt_returns_stored_result_for_members_and_throws_for_non_members()
    {
        var (s, id) = await Shared();
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);

        var r = await s.Push(Alice, id, new[] { Put("a", 0) }, "k1");
        var receiptAlice = await s.Receipt(Alice, id, "k1");
        Assert.NotNull(receiptAlice);
        Assert.Equal(r.Revision, receiptAlice.Revision);
        Assert.Single(receiptAlice.Accepted);

        var receiptBob = await s.Receipt(Bob, id, "k1");
        Assert.NotNull(receiptBob);
        Assert.Equal(r.Revision, receiptBob.Revision);

        Assert.Null(await s.Receipt(Alice, id, "unknown-key"));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Receipt(Eve, id, "k1"));
    }

    [Fact]
    public async Task An_all_conflict_push_does_not_create_a_receipt()
    {
        var (s, id) = await Shared();
        await s.Push(Alice, id, new[] { Put("a", 0) });

        var conflict = await s.Push(Alice, id, new[] { Put("a", 0, "http://x/stale") }, "k-conflict");
        Assert.Empty(conflict.Accepted);
        Assert.Single(conflict.Conflicts);

        Assert.Null(await s.Receipt(Alice, id, "k-conflict"));
    }

    // ---- size caps (#68) ----

    static ItemChange Sized(string id, int chars, long baseRev = 0) => Put(id, baseRev, "http://x/" + new string('a', chars));

    [Fact]
    public async Task A_request_over_the_cap_is_refused_and_the_whole_push_changes_nothing()
    {
        var s = Open(new(MaxRequestBytes: 1_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000));
        var id = await s.Create(Alice, "API");

        var e = await Assert.ThrowsAsync<TooLargeException>(() => s.Push(Alice, id, new[] { Put("small", 0), Sized("big", 2_000) }));

        Assert.Contains("big", e.Message);
        Assert.Empty((await s.Pull(Alice, id, 0)).Items);
    }

    [Fact]
    public async Task A_push_that_takes_a_collection_over_its_cap_is_refused_and_other_collections_are_unaffected()
    {
        var s = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 5_000, MaxStoreBytes: 1_000_000));
        var full = await s.Create(Alice, "Full");
        var other = await s.Create(Alice, "Other");
        await s.Push(Alice, full, new[] { Sized("a", 3_000) });

        var e = await Assert.ThrowsAsync<TooLargeException>(() => s.Push(Alice, full, new[] { Sized("b", 3_000) }));

        Assert.Contains("\"Full\"", e.Message);
        Assert.Single((await s.Pull(Alice, full, 0)).Items);
        Assert.Equal(1, (await s.Pull(Alice, full, 0)).Revision);
        Assert.Single((await s.Push(Alice, other, new[] { Sized("c", 3_000) })).Accepted);
    }

    [Fact]
    public async Task A_push_that_takes_the_whole_store_over_its_cap_is_refused()
    {
        var s = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 10_000, MaxStoreBytes: 6_000));
        var one = await s.Create(Alice, "One");
        var two = await s.Create(Alice, "Two");
        await s.Push(Alice, one, new[] { Sized("a", 3_000) });

        await Assert.ThrowsAsync<TooLargeException>(() => s.Push(Alice, two, new[] { Sized("b", 3_000) }));

        Assert.Empty((await s.Pull(Alice, two, 0)).Items);
    }

    [Fact]
    public async Task A_collection_over_a_lowered_cap_can_still_shrink_but_not_grow()
    {
        var roomy = Open();
        var id = await roomy.Create(Alice, "API");
        await roomy.Push(Alice, id, new[] { Sized("a", 3_000), Sized("b", 3_000) });
        var tight = Open(new(MaxRequestBytes: 10_000, MaxCollectionBytes: 2_000, MaxStoreBytes: 2_000));

        await Assert.ThrowsAsync<TooLargeException>(() => tight.Push(Alice, id, new[] { Put("c", 0) }));
        Assert.Equal(2, (await tight.Pull(Alice, id, 0)).Revision);                                    // a refused push changes nothing
        Assert.Single((await tight.Push(Alice, id, new[] { new ItemChange("a", 1, null) })).Accepted); // a delete always goes through
    }

    // ---- field lengths and per-user caps (#230) ----

    static StoreLimits Counts(int owned = 50, int seats = 50, int openPerAddress = 20, long ownerBytes = 200_000_000) =>
        new(MaxRequestBytes: 10_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000, ownerBytes, owned, seats, openPerAddress);

    [Fact]
    public async Task Create_rejects_a_name_over_200_characters_and_stores_nothing()
    {
        var s = Open();

        var e = await Assert.ThrowsAsync<InvalidInputException>(() => s.Create(Alice, new string('n', 201)));

        Assert.Contains("200", e.Message);
        Assert.Empty(await s.List(Alice));
        Assert.NotEmpty(await s.Create(Alice, new string('n', 200)));
    }

    [Fact]
    public async Task Invite_rejects_an_address_over_254_characters()
    {
        var (s, id) = await Shared();

        await Assert.ThrowsAsync<InvalidInputException>(() => s.Invite(Alice, id, new string('a', 250) + "@x.com"));

        Assert.Single(await s.Members(Alice, id));
    }

    [Fact]
    public async Task Push_rejects_an_item_id_over_64_characters_and_changes_nothing()
    {
        var (s, id) = await Shared();
        var longId = new string('i', 65);

        await Assert.ThrowsAsync<InvalidInputException>(() => s.Push(Alice, id, new[] { Put("ok", 0), Put(longId, 0) }));

        Assert.Empty((await s.Pull(Alice, id, 0)).Items);
    }

    [Fact]
    public async Task Push_and_receipt_reject_an_idempotency_key_over_128_characters()
    {
        var (s, id) = await Shared();
        var key = new string('k', 129);

        await Assert.ThrowsAsync<InvalidInputException>(() => s.Push(Alice, id, new[] { Put("a", 0) }, key));
        await Assert.ThrowsAsync<InvalidInputException>(() => s.Receipt(Alice, id, key));

        Assert.Empty((await s.Pull(Alice, id, 0)).Items);
        Assert.Single((await s.Push(Alice, id, new[] { Put("a", 0) }, new string('k', 128))).Accepted);
    }

    [Fact]
    public async Task Create_over_the_owned_collections_cap_is_refused_and_deleting_one_makes_room()
    {
        var s = Open(Counts(owned: 2));
        var first = await s.Create(Alice, "One");
        await s.Create(Alice, "Two");
        await s.EnsurePersonalScope(Alice); // the personal workspace does not count

        var e = await Assert.ThrowsAsync<InvalidInputException>(() => s.Create(Alice, "Three"));

        Assert.Contains("2 shared collections", e.Message);
        Assert.Equal(2, (await s.List(Alice)).Count);
        await s.Create(Bob, "Bob's"); // the cap is per owner
        await s.Delete(Alice, first);
        await s.Create(Alice, "Three");
    }

    [Fact]
    public async Task Invite_over_the_seats_cap_is_refused_but_inviting_a_present_address_again_is_not()
    {
        var s = Open(Counts(seats: 2));
        var id = await s.Create(Alice, "API");
        await s.Invite(Alice, id, Bob.Email); // owner + bob = 2 seats

        var e = await Assert.ThrowsAsync<InvalidInputException>(() => s.Invite(Alice, id, Eve.Email));

        Assert.Contains("2 members and invites", e.Message);
        await s.Invite(Alice, id, Bob.Email); // already there: nothing to refuse
        Assert.Equal(2, (await s.Members(Alice, id)).Count);
        await s.RemoveMember(Alice, id, Bob.Email);
        await s.Invite(Alice, id, Eve.Email);
    }

    [Fact]
    public async Task Invite_over_the_open_invites_per_address_cap_is_refused_and_answering_one_makes_room()
    {
        var s = Open(Counts(openPerAddress: 2));
        var one = await s.Create(Alice, "One");
        await s.Invite(Alice, one, Bob.Email);
        await s.Invite(Alice, await s.Create(Alice, "Two"), Bob.Email);
        var three = await s.Create(Alice, "Three");

        await Assert.ThrowsAsync<InvalidInputException>(() => s.Invite(Alice, three, Bob.Email));

        Assert.Equal(2, (await s.Invitations(Bob)).Count);
        await s.Invite(Alice, three, Eve.Email); // other addresses are not affected
        await s.Accept(Bob, one);
        await s.Invite(Alice, three, Bob.Email);
        Assert.Equal(2, (await s.Invitations(Bob)).Count);
    }

    [Fact]
    public async Task A_push_over_the_owner_cap_is_refused_and_other_owners_are_unaffected()
    {
        var s = Open(Counts(ownerBytes: 6_000));
        var one = await s.Create(Alice, "One");
        var two = await s.Create(Alice, "Two");
        await s.Push(Alice, one, new[] { Sized("a", 3_000) });

        var e = await Assert.ThrowsAsync<TooLargeException>(() => s.Push(Alice, two, new[] { Sized("b", 3_000) }));

        Assert.Contains("per owner", e.Message);
        Assert.Empty((await s.Pull(Alice, two, 0)).Items);
        Assert.Single((await s.Push(Alice, one, new[] { new ItemChange("a", 1, null) })).Accepted); // shrinking always goes through
        Assert.Single((await s.Push(Bob, await s.Create(Bob, "Bob's"), new[] { Sized("c", 3_000) })).Accepted);
    }

    [Fact]
    public async Task Backup_and_restore_preserves_collections_items_and_receipts()
    {
        var s = Open();
        var id = await s.Create(Alice, "BackupTest");
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        var pushRes = await s.Push(Alice, id, [Put("req-1", 0, "http://x/1"), Put("req-2", 0, "http://x/2")], "key-1");
        Assert.Equal(2, pushRes.Accepted.Count);

        var tempFile = Path.Combine(Path.GetTempPath(), $"ghostman_backup_{Guid.NewGuid():N}.json");
        try
        {
            await s.Backup(tempFile);
            Assert.True(File.Exists(tempFile));

            // Modify store state
            await s.Push(Alice, id, [Put("req-1", 1, "http://x/modified")], "key-2");
            var pullBefore = await s.Pull(Alice, id, 0);
            Assert.Equal(3, pullBefore.Revision);

            // Restore from backup
            await s.Restore(tempFile);

            var list = await s.List(Alice);
            var col = Assert.Single(list);
            Assert.Equal("BackupTest", col.Name);

            var members = await s.Members(Alice, id);
            Assert.Equal(2, members.Count);

            var pullAfter = await s.Pull(Alice, id, 0);
            Assert.Equal(2, pullAfter.Revision);
            Assert.Equal(2, pullAfter.Items.Count);

            var receipt = await s.Receipt(Alice, id, "key-1");
            Assert.NotNull(receipt);
            Assert.Equal(2, receipt.Revision);

            var receipt2 = await s.Receipt(Alice, id, "key-2");
            Assert.Null(receipt2);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task Disaster_recovery_drill_restore_into_empty_store_preserves_invariants_and_data()
    {
        var (s1, id) = await Shared();
        await s1.Invite(Alice, id, Bob.Email);
        await s1.Accept(Bob, id);

        var p1 = await s1.Push(Alice, id, [Put("req-1", 0, "http://x/1"), Put("req-2", 0, "http://x/2")], "key-init");
        Assert.Equal(2, p1.Accepted.Count);
        var p2 = await s1.Push(Bob, id, [Put("req-1", 1, "http://x/1-edited")], "key-edit");
        Assert.Single(p2.Accepted);

        var tempFile = Path.Combine(Path.GetTempPath(), $"ghostman_dr_drill_{Guid.NewGuid():N}.json");
        try
        {
            await s1.Backup(tempFile);
            Assert.True(File.Exists(tempFile));

            var (s2, _) = await Shared();
            await s2.Restore(tempFile);

            var list = await s2.List(Alice);
            var col = Assert.Single(list);
            Assert.Equal("API", col.Name);
            var members = await s2.Members(Alice, id);
            Assert.Equal(2, members.Count);

            var pull = await s2.Pull(Alice, id, 0);
            Assert.Equal(3, pull.Revision);
            Assert.Equal(2, pull.Items.Count);
            var req1 = pull.Items.Single(i => i.Id == "req-1");
            Assert.Equal("http://x/1-edited", req1.Request?.Url);

            var r1 = await s2.Receipt(Alice, id, "key-init");
            Assert.NotNull(r1);
            Assert.Equal(2, r1.Revision);
            var r2 = await s2.Receipt(Bob, id, "key-edit");
            Assert.NotNull(r2);
            Assert.Equal(3, r2.Revision);

            var conflict = await s2.Push(Alice, id, [Put("req-1", 1, "http://x/stale")]);
            Assert.Single(conflict.Conflicts);

            var p3 = await s2.Push(Alice, id, [Put("req-3", 0, "http://x/3")], "key-post-restore");
            Assert.Single(p3.Accepted);
            Assert.Equal(4, p3.Revision);
            Assert.Equal(4, (await s2.Pull(Alice, id, 0)).Revision);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportAccount_returns_owned_collections_requests_and_folders()
    {
        var s = Open();
        var id1 = await s.Create(Alice, "AliceCollection");
        await s.Push(Alice, id1, [
            new ItemChange("f-1", 0, null, new Folder { Id = "f-1", Name = "Auth" }),
            Put("r-1", 0, "http://x/login")
        ]);

        var id2 = await s.Create(Bob, "BobCollection");
        await s.Invite(Bob, id2, Alice.Email);
        await s.Accept(Alice, id2);

        var export = await s.ExportAccount(Alice);
        Assert.Equal("alice@x.com", export.Email);
        var col = Assert.Single(export.Collections);
        Assert.Equal("AliceCollection", col.Name);
        Assert.Single(col.Folders);
        Assert.Equal("Auth", col.Folders[0].Name);
        Assert.Single(col.Requests);
        Assert.Equal("r-1", col.Requests[0].Id);
    }

    [Fact]
    public async Task DeleteAccount_transfers_ownership_when_other_members_exist()
    {
        var s = Open();
        var id = await s.Create(Alice, "TeamWork");
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        await s.Push(Alice, id, [Put("r-1", 0)]);

        await s.DeleteAccount(Alice);

        // Alice has no collections left
        Assert.Empty(await s.List(Alice));

        // Bob is now the owner of TeamWork
        var bobCols = await s.List(Bob);
        var bobCol = Assert.Single(bobCols);
        Assert.Equal("TeamWork", bobCol.Name);
        Assert.Equal("owner", bobCol.Role);

        // Members list contains Bob as owner and no Alice
        var members = await s.Members(Bob, id);
        var bobMember = Assert.Single(members);
        Assert.Equal("bob@x.com", bobMember.Email.ToLowerInvariant());
        Assert.Equal("owner", bobMember.Role);
    }

    [Fact]
    public async Task DeleteAccount_deletes_scope_when_no_other_members_exist()
    {
        var s = Open();
        var id = await s.Create(Alice, "SoloWork");
        await s.Push(Alice, id, [Put("r-1", 0)]);

        await s.DeleteAccount(Alice);

        Assert.Empty(await s.List(Alice));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Alice, id, 0));
    }

    [Fact]
    public async Task DeleteAccount_removes_user_from_other_collections_and_invitations()
    {
        var s = Open();
        var bobCol = await s.Create(Bob, "BobProject");
        await s.Invite(Bob, bobCol, Alice.Email);
        await s.Accept(Alice, bobCol);

        var eveCol = await s.Create(Eve, "EveProject");
        await s.Invite(Eve, eveCol, Alice.Email); // unaccepted invite

        Assert.Single(await s.Invitations(Alice));

        await s.DeleteAccount(Alice);

        // Alice is no longer in Bob's collection
        var bobMembers = await s.Members(Bob, bobCol);
        Assert.DoesNotContain(bobMembers, m => m.Email.Equals("alice@x.com", StringComparison.OrdinalIgnoreCase));

        // Alice has no pending invitations
        Assert.Empty(await s.Invitations(Alice));
    }

    [Fact]
    public async Task DeleteAccount_owner_with_only_an_open_invite_deletes_the_collection_and_never_makes_the_invitee_owner()
    {
        var s = Open();
        var id = await s.Create(Alice, "Invited");
        await s.Invite(Alice, id, Bob.Email); // Bob has not accepted: the seat is unbound

        await s.DeleteAccount(Alice);

        Assert.Empty(await s.Invitations(Bob));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Accept(Bob, id));
        Assert.Empty(await s.List(Bob));
    }

    [Fact]
    public async Task DeleteAccount_passes_ownership_to_a_bound_editor_and_an_earlier_open_invite_stays_an_editor_invite()
    {
        var s = Open();
        var id = await s.Create(Alice, "Team");
        await s.Invite(Alice, id, Eve.Email); // open invite, added first
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);

        await s.DeleteAccount(Alice);

        Assert.Equal("owner", Assert.Single(await s.List(Bob)).Role);
        await s.Accept(Eve, id);
        Assert.Equal("editor", Assert.Single(await s.List(Eve)).Role);
    }

    [Fact]
    public async Task CompactTombstones_purges_tombstones_and_updates_compacted_revision()
    {
        var s = Open();
        var id = await s.Create(Alice, "CompactionTest");

        await s.Push(Alice, id, [Put("r-1", 0), Put("r-2", 0)]);
        await s.Push(Alice, id, [new ItemChange("r-1", 1, null)]); // tombstone at rev 3

        var pullBefore = await s.Pull(Alice, id, 1);
        Assert.False(pullBefore.FullResyncRequired);
        Assert.Equal(2, pullBefore.Items.Count);

        var pruned = await s.CompactTombstones(TimeSpan.Zero);
        Assert.Equal(1, pruned);

        // since < compacted_revision (since=1, compacted_rev=3) -> triggers full resync
        var pullOutdated = await s.Pull(Alice, id, 1);
        Assert.True(pullOutdated.FullResyncRequired);

        // since=0 (initial full pull) -> never full resync required, returns active items
        var pullZero = await s.Pull(Alice, id, 0);
        Assert.False(pullZero.FullResyncRequired);
        Assert.Single(pullZero.Items);
        Assert.Equal("r-2", pullZero.Items[0].Id);

        // since=3 (up to date) -> no full resync, empty items
        var pullCurrent = await s.Pull(Alice, id, 3);
        Assert.False(pullCurrent.FullResyncRequired);
        Assert.Empty(pullCurrent.Items);
    }

    [Fact]
    public async Task EnsurePersonalScope_creates_personal_scope_on_first_call_and_returns_existing_on_subsequent_calls()
    {
        var s = Open();
        var p1 = await s.EnsurePersonalScope(Alice);
        Assert.NotNull(p1);
        Assert.False(string.IsNullOrEmpty(p1.Id));
        Assert.Equal("Personal Workspace", p1.Name);
        Assert.Equal(0, p1.Revision);

        var p2 = await s.EnsurePersonalScope(Alice);
        Assert.Equal(p1.Id, p2.Id);
        Assert.Equal(p1.Name, p2.Name);
        Assert.Equal(p1.Revision, p2.Revision);

        // Personal scope is not listed as a shared collection
        Assert.Empty(await s.List(Alice));
    }

    [Fact]
    public async Task EnsurePersonalScope_is_isolated_between_different_users()
    {
        var s = Open();
        var aliceScope = await s.EnsurePersonalScope(Alice);
        var bobScope = await s.EnsurePersonalScope(Bob);

        Assert.NotEqual(aliceScope.Id, bobScope.Id);

        // Alice cannot access Bob's personal scope
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Alice, bobScope.Id, 0));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Push(Alice, bobScope.Id, [new ItemChange("c-1", 0, null)]));

        // Bob cannot access Alice's personal scope
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Bob, aliceScope.Id, 0));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.Push(Bob, aliceScope.Id, [new ItemChange("c-1", 0, null)]));
    }

    [Fact]
    public async Task Personal_scope_supports_pushing_and_pulling_collections_as_items()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        var colDef = new CollectionDef("col-1", "My API Collection", "a0", [new Variable { Key = "host", Value = "api.local" }]);
        var pushRes = await s.Push(Alice, scope.Id, [new ItemChange("col-1", 0, null, null, colDef)]);
        Assert.Single(pushRes.Accepted);
        Assert.Equal(1, pushRes.Accepted[0].Revision);
        Assert.Equal(1, pushRes.Revision);

        // EnsurePersonalScope returns current revision
        var scopeNow = await s.EnsurePersonalScope(Alice);
        Assert.Equal(1, scopeNow.Revision);

        // Pull returns the collection definition item
        var pull = await s.Pull(Alice, scope.Id, 0);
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
        var updateRes = await s.Push(Alice, scope.Id, [new ItemChange("col-1", 1, null, null, colDef2)]);
        Assert.Single(updateRes.Accepted);
        Assert.Equal(2, updateRes.Accepted[0].Revision);

        // Deleting the collection leaves a tombstone
        var delRes = await s.Push(Alice, scope.Id, [new ItemChange("col-1", 2, null, null, null)]);
        Assert.Single(delRes.Accepted);
        Assert.Equal(3, delRes.Accepted[0].Revision);

        var pullDel = await s.Pull(Alice, scope.Id, 2);
        var tombstone = Assert.Single(pullDel.Items);
        Assert.Equal("col-1", tombstone.Id);
        Assert.Null(tombstone.Collection);
        Assert.Null(tombstone.Request);
        Assert.Null(tombstone.Folder);
    }

    [Fact]
    public async Task Personal_scope_supports_pushing_and_pulling_environments_and_globals()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        // 1. Push EnvironmentDef
        var envDef = new EnvironmentDef("env-1", "Staging", [new Variable { Key = "baseUrl", Value = "https://staging.api" }]);
        var pushEnv = await s.Push(Alice, scope.Id, [new ItemChange("env-1", 0, null, null, null, envDef)]);
        Assert.Single(pushEnv.Accepted);
        Assert.Equal(1, pushEnv.Accepted[0].Revision);

        // 2. Push GlobalsDef
        var globDef = new GlobalsDef([new Variable { Key = "token", Value = "xyz123" }]);
        var pushGlob = await s.Push(Alice, scope.Id, [new ItemChange("globals", 0, null, null, null, null, globDef)]);
        Assert.Single(pushGlob.Accepted);
        Assert.Equal(2, pushGlob.Accepted[0].Revision);

        // 3. Pull both
        var pull = await s.Pull(Alice, scope.Id, 0);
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
        var delEnv = await s.Push(Alice, scope.Id, [new ItemChange("env-1", 1, null, null, null, null, null)]);
        Assert.Single(delEnv.Accepted);
        Assert.Equal(3, delEnv.Accepted[0].Revision);

        var pullDel = await s.Pull(Alice, scope.Id, 2);
        var tombstone = Assert.Single(pullDel.Items);
        Assert.Equal("env-1", tombstone.Id);
        Assert.Null(tombstone.Environment);
        Assert.Null(tombstone.Globals);
    }

    [Fact]
    public async Task Pushing_environments_or_globals_to_shared_collection_scope_is_rejected()
    {
        var (s, sharedColId) = await Shared();

        var envDef = new EnvironmentDef("env-1", "Production", []);
        var exEnv = await Assert.ThrowsAsync<InvalidInputException>(() =>
            s.Push(Alice, sharedColId, [new ItemChange("env-1", 0, null, null, null, envDef)]));
        Assert.Contains("personal workspace", exEnv.Message, StringComparison.OrdinalIgnoreCase);

        var globDef = new GlobalsDef([]);
        var exGlob = await Assert.ThrowsAsync<InvalidInputException>(() =>
            s.Push(Alice, sharedColId, [new ItemChange("globals", 0, null, null, null, null, globDef)]));
        Assert.Contains("personal workspace", exGlob.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Push_conflict_on_collection_returns_conflict_with_server_version()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        var first = await s.Push(Alice, scope.Id, [new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Server Name", "a0", [new Variable { Key = "k1", Value = "v1" }]))]);
        Assert.Single(first.Accepted);
        Assert.Equal(1, first.Accepted[0].Revision);

        // Stale push on base rev 0
        var stale = await s.Push(Alice, scope.Id, [new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Local Rename", "a1", []))]);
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
    public async Task Push_conflict_on_environment_returns_conflict_with_server_version()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        var first = await s.Push(Alice, scope.Id, [new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Server Env", [new Variable { Key = "k2", Value = "v2" }]))]);
        Assert.Single(first.Accepted);
        Assert.Equal(1, first.Accepted[0].Revision);

        // Stale push on base rev 0
        var stale = await s.Push(Alice, scope.Id, [new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Local Env", []))]);
        Assert.Empty(stale.Accepted);
        var conflict = Assert.Single(stale.Conflicts);
        Assert.Equal("e-1", conflict.Id);
        Assert.Equal(1, conflict.Revision);
        Assert.NotNull(conflict.Environment);
        Assert.Equal("Server Env", conflict.Environment.Name);
        Assert.Single(conflict.Environment.Variables!);
    }

    [Fact]
    public async Task Pull_personal_workspace_at_revision_zero_returns_full_snapshot_for_first_sync_preview()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        await s.Push(Alice, scope.Id, [
            new ItemChange("c-1", 0, null, null, new CollectionDef("c-1", "Col1", "a0", [])),
            new ItemChange("f-1", 0, null, new Folder { Id = "f-1", Name = "Folder1" }),
            new ItemChange("r-1", 0, new RequestDef { Id = "r-1", Name = "Req1", Method = "GET", Url = "https://example.com" }),
            new ItemChange("e-1", 0, null, null, null, new EnvironmentDef("e-1", "Env1", [])),
            new ItemChange("globals", 0, null, null, null, null, new GlobalsDef([new Variable { Key = "g", Value = "1" }]))
        ]);

        var snapshot = await s.Pull(Alice, scope.Id, 0);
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
    public async Task Push_receipt_records_strictly_omit_request_and_response_payload_bodies()
    {
        var s = Open();
        var scope = await s.EnsurePersonalScope(Alice);

        var canarySecret = "CANARY_SECRET_IN_REQUEST_BODY_12345";
        var res = await s.Push(Alice, scope.Id, [
            new ItemChange("r-sec", 0, new RequestDef
            {
                Id = "r-sec",
                Name = "ReqWithSecret",
                Body = canarySecret,
                Headers = [new KeyValue("X-Secret", canarySecret)]
            })
        ], "receipt-key-1");

        Assert.Single(res.Accepted);

        var receipt = await s.Receipt(Alice, scope.Id, "receipt-key-1");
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
    public async Task A_store_from_before_issuers_binds_used_seats_to_the_legacy_issuer_and_turns_unused_ones_into_invites()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(File_, """
            {"c1":{"Id":"c1","Name":"Old","Revision":0,"Items":{},"People":[
              {"Email":"alice@x.com","Role":"owner","Oid":"oid-alice"},
              {"Email":"carol@x.com","Role":"editor","Oid":"oid-carol"},
              {"Email":"bob@x.com","Role":"editor","Oid":null}]}}
            """);
        var s = new SharedStore(File_, legacyIssuer: TestAuth.Issuer + "/"); // as configured, trailing slash and all

        Assert.Equal("owner", Assert.Single(await s.List(Alice)).Role);
        Assert.Single(await s.List(new User(TestAuth.Issuer, "oid-carol", "carol@x.com"))); // used: Carol syncs as before
        Assert.Empty(await s.List(new User(TestAuth.Issuer, "oid-impostor", "carol@x.com")));
        Assert.Empty(await s.List(Bob)); // never used: an invite Bob has to accept (ADR 0033, point 10)
        Assert.Equal("c1", Assert.Single(await s.Invitations(Bob)).Id);

        await s.Invite(Alice, "c1", Eve.Email); // a write persists the stamped seats
        Assert.DoesNotContain("Oid", File.ReadAllText(File_));
        Assert.Single(await new SharedStore(File_).List(Alice)); // reopens without a legacy issuer
    }

    [Fact]
    public void A_store_with_seats_from_before_issuers_refuses_to_open_without_a_legacy_issuer()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(File_, """{"c1":{"Id":"c1","Name":"Old","People":[{"Email":"alice@x.com","Role":"owner","Oid":"oid-alice"}]}}""");
        Assert.Throws<InvalidOperationException>(() => new SharedStore(File_));
    }

    [Fact]
    public async Task A_failed_write_leaves_the_store_unchanged_and_a_retry_behaves_like_the_first_try()
    {
        var s = new SharedStore(File_);
        var id = await s.Create(Alice, "API");
        Directory.CreateDirectory(File_ + ".tmp"); // the write can no longer create its temp file

        await Assert.ThrowsAnyAsync<Exception>(() => s.Push(Alice, id, new[] { Put("a", 0) }));
        await Assert.ThrowsAnyAsync<Exception>(() => s.Invite(Alice, id, Bob.Email));
        await Assert.ThrowsAnyAsync<Exception>(() => s.Create(Alice, "second"));
        await Assert.ThrowsAnyAsync<Exception>(() => s.Delete(Alice, id));

        Assert.Single(await s.List(Alice));                                   // reads still work, nothing half-applied
        Assert.Empty(await s.List(Bob));
        var pull = await s.Pull(Alice, id, 0);
        Assert.Equal(0, pull.Revision);
        Assert.Empty(pull.Items);

        Directory.Delete(File_ + ".tmp");
        var retry = await s.Push(Alice, id, new[] { Put("a", 0) });           // same push as before: accepted, not a bogus conflict
        Assert.Single(retry.Accepted);
        Assert.Empty(retry.Conflicts);
        Assert.Single((await new SharedStore(File_).Pull(Alice, id, 0)).Items); // and it really reached the disk
    }

    [Fact]
    public async Task DeleteAccount_failed_write_leaves_ownership_and_membership_unchanged()
    {
        var s = new SharedStore(File_);
        var id = await s.Create(Alice, "API");
        await s.Invite(Alice, id, Bob.Email);
        await s.Accept(Bob, id);
        Directory.CreateDirectory(File_ + ".tmp"); // the write can no longer create its temp file

        await Assert.ThrowsAnyAsync<Exception>(() => s.DeleteAccount(Alice));

        Assert.Equal("owner", Assert.Single(await s.List(Alice)).Role);
        Assert.Equal("editor", Assert.Single(await s.List(Bob)).Role);
    }

    [Fact]
    public async Task CompactTombstones_failed_write_keeps_the_tombstones_in_memory()
    {
        var s = new SharedStore(File_);
        var id = await s.Create(Alice, "API");
        await s.Push(Alice, id, [Put("r-1", 0)]);
        await s.Push(Alice, id, [new ItemChange("r-1", 1, null)]); // tombstone at rev 2
        Directory.CreateDirectory(File_ + ".tmp");

        await Assert.ThrowsAnyAsync<Exception>(() => s.CompactTombstones(TimeSpan.Zero));

        var pull = await s.Pull(Alice, id, 1);
        Assert.False(pull.FullResyncRequired);
        Assert.Equal("r-1", Assert.Single(pull.Items).Id);
    }

    [Fact]
    public async Task A_refused_push_writes_nothing_to_the_file()
    {
        var roomy = new SharedStore(File_);
        var id = await roomy.Create(Alice, "API");
        await roomy.Push(Alice, id, new[] { Put("a", 0, "http://x/" + new string('a', 3_000)) });
        var tight = new SharedStore(File_, new(MaxRequestBytes: 10_000, MaxCollectionBytes: 2_000, MaxStoreBytes: 2_000));
        var before = File.ReadAllBytes(File_);

        await Assert.ThrowsAsync<TooLargeException>(() => tight.Push(Alice, id, new[] { Put("c", 0) }));

        Assert.Equal(before, File.ReadAllBytes(File_));
    }
}
