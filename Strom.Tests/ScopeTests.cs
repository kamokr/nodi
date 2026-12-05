using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A commit is refused if what its scope read has changed since (S1 to S5).</summary>
[TestClass]
public sealed class ScopeTests
{
    [TestMethod]
    public async Task An_update_cannot_get_lost()
    {
        var t = await StartAsync();
        var (one, other) = (t.Begin(), t.Begin());
        foreach (var s in new[] { one, other })
            s.Set(Id("ra"), Port, s.Get(Id("ra")).Get(Port) + 1);
        await one.CommitAsync();
        Assert.AreEqual("Strom.HasChanged", (await Fails(Why.Conflict, () => other.CommitAsync())).Name);
        Assert.AreEqual(8001, t.Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task What_a_scope_has_checked_still_holds_when_it_commits_so_two_cannot_take_the_last_free_name()
    {
        var t = await StartAsync();
        var (one, other) = (t.Begin(), t.Begin());
        foreach (var (s, id) in new[] { (one, "x1"), (other, "x2") })
            s.Create(Recorder, Id("A"), v => v.Set(Host, id), Id(id));   // both read the children of A to find a name
        await one.CommitAsync();
        await Fails(Why.Conflict, () => other.CommitAsync());
        await other.Renew().CommitAsync();
        Assert.AreEqual("Recorder 3", t.Read().Get(Id("x2")).Get(Core.Name));
    }

    [TestMethod]
    public async Task What_drivers_report_makes_no_edit_fail()
    {
        var t = await StartAsync();
        var edit = t.Begin("tom");
        edit.Set(Id("ra"), Host, edit.Get(Id("ra")).Get(Host) + "0");
        await t.Do(null, s => { s.Set(Id("ra"), Recording, true); s.Set(Id("ra"), Firmware, "5.1"); s.Set(Id("ra"), State, RecorderState.Online); });
        await t.Do("tom", s => s.Set(Id("ra"), Username, "root"));
        await edit.CommitAsync();
        Assert.AreEqual("10.0.0.A0", t.Read().Get(Id("ra")).Get(Host));
    }

    [TestMethod]
    public async Task A_permission_that_is_revoked_while_a_scope_is_open_stops_its_commit()
    {
        var t = await StartAsync();
        var (blind, reading) = (t.Begin("tom"), t.Begin("tom"));
        blind.Set(Id("ra"), Host, "h");
        reading.Set(Id("ra"), Host, reading.Get(Id("ra")).Get(Host) + "0");
        await t.Do(null, s => s.Remove(Id("technician"), Core.Permissions, Management.Name));
        await Fails(Why.NotFound, () => blind.CommitAsync());       // tom does not see ra any more
        await Fails(Why.Conflict, () => reading.CommitAsync());     // nor what it read there
    }

    [TestMethod]
    public async Task A_change_of_access_is_a_change_of_what_was_read()
    {
        var t = await StartAsync();
        var s = t.Begin("olga");
        Assert.IsNull(s.Get(Id("ra")).Get(Host));
        s.Put(Id("a1"), Core.Tags, "Seen", new Tag("no host"));
        await t.Do(null, o => o.Put(Id("operator"), Core.Permissions, DeviceInfo.Name, true));
        await Fails(Why.Conflict, () => s.CommitAsync());
    }

    [TestMethod]
    public async Task What_an_account_may_do_on_a_node_is_read_like_a_fact()
    {
        var t = await StartAsync();
        var s = t.Begin("olga");
        Assert.DoesNotContain(Ptz, s.Get(Id("a1")).May);
        s.Put(Id("a1"), Core.Tags, "Turns", new Tag("not here"));
        await t.Do(null, o => o.Put(Id("operator"), Core.Permissions, DeviceInfo.Name, true));   // which does nothing on channels, unlike Playback, which names them in exports
        await s.CommitAsync();

        s = t.Begin("olga");
        Assert.DoesNotContain(Ptz, s.Get(Id("a1")).May);
        s.Put(Id("a1"), Core.Tags, "Turns", new Tag("not yet"));
        await t.Do(null, o => o.Put(Id("operator"), Core.Permissions, Ptz.Name, true));
        await Fails(Why.Conflict, () => s.CommitAsync());
    }

    [TestMethod]
    public async Task What_an_account_does_not_see_changes_nothing_it_has_read()
    {
        var t = await StartAsync();
        var s = t.Begin("olga");
        Assert.AreEqual("a2 a1", Names(s.Get(Id("ga")).Get(Channels)));
        Assert.AreEqual("ga", Names(s.Where(Channels, Id("a1"))));
        Assert.AreEqual("a1 a2", Names(s.Get(Id("ra")).Children));
        s.Put(Id("a1"), Core.Tags, "Seen", new Tag("both"));
        await t.Do(null, o =>
        {
            o.Put(Id("ga"), Channels, Id("b1"), after: Id("a2"));
            o.Create(Group, Id("B"), v => v.Set(Core.Name, "Elsewhere").Put(Channels, Id("a1")));
            o.Set(Id("ra"), Host, "other");
            o.Set(Id("ra"), Firmware, "6.0");
        });
        await s.CommitAsync();
    }

    [TestMethod]
    public async Task What_is_as_it_was_again_has_not_changed()
    {
        var t = await StartAsync();
        var s = t.Begin("tom");
        s.Set(Id("ra"), Port, s.Get(Id("ra")).Get(Port) + 1);
        await t.Do(null, o => o.Set(Id("ra"), Port, 9000));
        await t.Do(null, o => o.Set(Id("ra"), Port, 8000));
        await s.CommitAsync();
        Assert.AreEqual(8001, t.Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task What_a_scope_has_only_written_or_read_of_its_own_writes_it_has_not_read()
    {
        var t = await StartAsync();
        var s = t.Begin("tom");
        s.Set(Id("ra"), Host, "mine");
        Assert.AreEqual("mine", s.Get(Id("ra")).Get(Host));
        s.Create(Channel, Id("ra"), v => v.Set(Core.Name, "Channel 3"), Id("a3"));
        Assert.AreEqual("Channel 3", s.Get(Id("a3")).Get(Core.Name));
        await t.Do(null, o => o.Set(Id("ra"), Host, "theirs"));
        await s.CommitAsync();
        Assert.AreEqual("mine", t.Read().Get(Id("ra")).Get(Host));
    }

    [TestMethod]
    public async Task A_scope_reads_the_world_there_was_when_it_began_with_its_own_writes_on_top()
    {
        var t = await StartAsync();
        var s = t.Begin();
        await t.Do(null, o => { o.Set(Id("ra"), Port, 1); o.Delete(Id("a2")); });
        Assert.AreEqual(8000, s.Get(Id("ra")).Get(Port));
        Assert.IsNotNull(s.Find(Id("a2")));
        s.Delete(Id("a1"));
        Assert.IsNull(s.Find(Id("a1")));
        Assert.AreEqual("a2", Names(s.Get(Id("ga")).Get(Channels)));
        Assert.AreEqual(1, t.Read().Get(Id("ra")).Get(Port));
        Assert.IsTrue(t.Exists("a1"));
    }

    [TestMethod]
    public async Task Two_can_arrange_a_list_at_the_same_time_and_neither_moves_what_they_do_not_see()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Create(Channel, Id("ra"), v => v.Set(Core.Name, "3"), Id("a3"));
            s.Create(Channel, Id("ra"), v => v.Set(Core.Name, "4"), Id("a4"));
            s.Put(Id("ga"), Channels, Id("b1"));
        });
        var (tom, ada) = (t.Begin("tom"), t.Begin("ada"));
        tom.Put(Id("ga"), Channels, Id("a3"), before: Id("a2"));
        ada.Put(Id("ga"), Channels, Id("a4"), after: Id("a2"));
        await tom.CommitAsync();
        await ada.CommitAsync();
        Assert.AreEqual("a3 a2 a4 a1 b1", Names(t.Read().Get(Id("ga")).Get(Channels)));

        await t.Do("ada", s => s.Put(Id("ga"), Channels, Id("a1"), before: Id("a3")));   // moves
        Assert.AreEqual("a1 a3 a2 a4 b1", Names(t.Read().Get(Id("ga")).Get(Channels)));
        await t.Do("ada", s => s.Put(Id("ga"), Channels, Id("a3")));                   // at the end of what ada sees
        Assert.AreEqual("a1 a2 a4 a3", Names(t.Read("ada").Get(Id("ga")).Get(Channels)));
        Assert.AreEqual("Strom.NotInList", (await t.Fails(Why.Conflict, "ada", s => s.Put(Id("ga"), Channels, Id("a3"), after: Id("b1")))).Name);   // not for ada
        Assert.ThrowsExactly<ArgumentException>(() => t.Begin().Put(Id("ga"), Channels, Id("a3"), before: Id("a1"), after: Id("a2")));
    }

    [TestMethod]
    public async Task Edits_of_different_tags_are_both_kept()
    {
        var t = await StartAsync();
        var (tom, ada) = (t.Begin("tom"), t.Begin("ada"));
        tom.Put(Id("ra"), Core.Tags, "Entrance", new Tag("Main door"));
        ada.Put(Id("ra"), Core.Tags, "AssetNumber", new Tag("10-4471"));
        await tom.CommitAsync();
        await ada.CommitAsync();
        Assert.AreEqual("AssetNumber Entrance", string.Join(" ", t.Read().Get(Id("ra")).Get(Core.Tags).Keys.Order(StringComparer.Ordinal)));
        Assert.AreEqual("ra", Names(t.Read().Where(Core.Tags, "Entrance")));
    }

    [TestMethod]
    public async Task An_edit_says_what_its_user_saw_and_is_refused_if_that_is_not_so_any_more_and_only_then()
    {
        var t = await StartAsync();
        Task<long> Edit(string? was, string now) => t.Do("tom", s => { s.Expect(Id("ra"), Host, was); s.Set(Id("ra"), Host, now); });
        await Edit("10.0.0.A", "h1");
        Assert.AreEqual("Strom.NotAsSeen", (await Fails(Why.Conflict, () => Edit("10.0.0.A", "h2"))).Name);
        await t.Do(null, s => s.Set(Id("ra"), Username, "root"));
        await Edit("h1", "h2");
        await Fails(Why.Conflict, () => Edit(null, "h3"));

        await t.Do("tom", s => { s.ExpectNothing(Id("ra"), Firmware); s.Expect(Id("ra"), Port, 8000); s.Expect(Id("ga"), Channels, Id("a1"), true); s.Expect(Id("ga"), Channels, Id("b1"), false); });
        await t.Do("tom", s => s.Expect(Id("ra"), Password, Secret.Withheld));
        await Fails(Why.Conflict, () => t.Do("tom", s => s.Expect(Id("ra"), Core.Tags, "Entrance", new Tag("x"))));
        await t.Do("tom", s => s.Expect(Id("ra"), Core.Tags, "Entrance", null));

        Assert.AreEqual("Strom.NotAsSeen", (await Fails(Why.Conflict, () => t.Do("tom", s => s.ExpectNothing(Id("ra"), Port)))).Name);
        var edit = t.Begin("tom");
        edit.ExpectNothing(Id("ra"), Firmware);
        edit.Set(Id("ra"), Port, 8001);
        await t.Do(null, s => s.Set(Id("ra"), Firmware, "2.0"));
        await Fails(Why.Conflict, () => edit.CommitAsync());
    }

    [TestMethod]
    public async Task A_scope_that_read_a_map_whole_is_refused_if_one_of_its_elements_holds_something_else()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("ra"), Core.Tags, "Entrance", new Tag("door")));
        var s = t.Begin("tom");
        Assert.AreEqual("door", s.Get(Id("ra")).Get(Core.Tags)["Entrance"].Value);
        s.Set(Id("ra"), Port, 8001);
        await t.Do(null, o => o.Put(Id("ra"), Core.Tags, "Entrance", new Tag("gate")));
        await Fails(Why.Conflict, () => s.CommitAsync());
    }

    [TestMethod]
    public async Task A_scope_that_could_not_read_a_property_is_refused_once_its_account_can()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Create(Group, Id("A"), v => v.Set(Core.Name, "Outer").Put(Channels, Id("a1")), Id("go"));
            s.Create(Group, Id("go"), v => v.Set(Core.Name, "Inner"), Id("gi"));
            AddAccount(s, "north", "watcher", "wes", ["gi", "a1"], LiveView.Name);
        });
        var s = t.Begin("wes");
        Assert.IsEmpty(s.Get(Id("go")).Get(Channels));   // it is on the way to gi, and wes may not read there
        s.Put(Id("a1"), Core.Tags, "Turns", new Tag("left"));
        await t.Do(null, o => o.Put(Id("watcher"), Core.Nodes, Id("go")));
        await Fails(Why.Conflict, () => s.CommitAsync());
    }

    [TestMethod]
    public async Task An_account_that_is_disabled_or_deleted_after_its_scope_began_commits_nothing()
    {
        var t = await StartAsync();
        var s = Olga();
        await t.Do(null, o => o.Set(Id("olga"), Core.Enabled, false));
        Assert.AreEqual("Strom.Disabled", (await Fails(Why.Forbidden, () => s.CommitAsync())).Name);

        await t.Do(null, o => o.Set(Id("olga"), Core.Enabled, true));
        s = Olga();
        await t.Do(null, o => o.Delete(Id("olga")));
        Assert.AreEqual("Strom.Disabled", (await Fails(Why.Forbidden, () => s.CommitAsync())).Name);

        Scope Olga()
        {
            var scope = t.Begin("olga");
            scope.Put(Id("a1"), Core.Tags, "Turns", new Tag("left"));
            return scope;
        }
    }

    [TestMethod]
    public async Task Nodes_put_into_a_list_where_others_are_that_the_account_does_not_see_keep_the_order_they_were_put_in()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "north", "watcher", "wes", ["ga", "a1", "b1"], Management.Name));

        // ga holds a2 and a1, and wes sees only a1: b1 goes to the place of a2, before or after it
        await t.Do("wes", s => s.Put(Id("ga"), Channels, Id("b1"), before: Id("a1")));
        var order = t.Read().Get(Id("ga")).Get(Channels);
        Assert.AreEqual(Id("a1"), order[2]);
        await t.Do(null, s => s.Put(Id("ga"), Channels, Id("b2"), after: order[0]));
        CollectionAssert.AreEqual(new[] { order[0], Id("b2"), order[1], Id("a1") }, t.Read().Get(Id("ga")).Get(Channels).ToList());
    }

    [TestMethod]
    public async Task Work_that_only_reads_and_writes_nodes_is_done_again_when_what_it_read_has_changed()
    {
        var t = await StartAsync();
        var times = 0;
        await t.Engine.DoAsync(s =>
        {
            var port = s.Get(Id("ra")).Get(Port);
            if (times++ == 0)
                t.Do(null, o => o.Set(Id("ra"), Port, 9000)).GetAwaiter().GetResult();
            s.Set(Id("ra"), Port, port + 1);
        });
        Assert.AreEqual(2, times);
        Assert.AreEqual(9001, t.Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task A_renewed_scope_has_the_same_writes_on_the_world_as_it_is_now_with_initial_values_computed_anew()
    {
        var t = await StartAsync();
        var s = t.Begin("tom");
        s.Create(Recorder, Id("A"), v => v.Set(Host, "h2"), Id("r2"));
        s.Set(Id("ra"), Port, s.Get(Id("ra")).Get(Port) + 1);
        s.Send(Id("a1"), Motion, v => v.Set(At, t.Time.Now));
        Assert.AreEqual("Recorder 2", s.Get(Id("r2")).Get(Core.Name));
        await t.Do(null, o => { o.Create(Recorder, Id("A"), v => v.Set(Host, "h3"), Id("r3")); o.Set(Id("ra"), Port, 9000); });
        await Fails(Why.Conflict, () => s.CommitAsync());

        var renewed = s.Renew();
        Assert.AreEqual("Recorder 3", renewed.Get(Id("r2")).Get(Core.Name));
        Assert.AreEqual(8001, renewed.Get(Id("ra")).Get(Port));   // a write, which is not done again
        var follower = t.Follow("olga");
        follower.Next();
        await renewed.CommitAsync();
        Assert.AreEqual("Recorder 3", t.Read().Get(Id("r2")).Get(Core.Name));
        Assert.HasCount(1, follower.Next()!.Signals);
    }

    [TestMethod]
    public async Task A_form_is_a_scope_that_shows_initial_values_and_says_what_would_be_refused()
    {
        var t = await StartAsync();
        var form = t.Begin("tom");
        form.Create(Recorder, Id("A"), id: Id("new"));
        Assert.AreEqual("Recorder 2", form.Get(Id("new")).Get(Core.Name));
        Assert.AreEqual(8000, form.Get(Id("new")).Get(Port));
        Assert.IsTrue(form.Problems() is [{ Name: "Strom.Required", Property: "Cctv.Host" }], string.Join(" | ", form.Problems()));
        form.Set(Id("new"), Host, "10.0.0.A");
        Assert.IsTrue(form.Problems() is [{ Name: "Cctv.OwnHost" }, { Name: "Cctv.OwnHost" }], string.Join(" | ", form.Problems()));
        form.Set(Id("new"), Port, 70_000);
        Assert.IsTrue(form.Problems() is [{ Name: "Strom.Max", Property: "Cctv.Port" }], string.Join(" | ", form.Problems()));
        form.Set(Id("new"), Port, 8001);
        Assert.IsEmpty(form.Problems());
        Assert.IsFalse(t.Exists("new"));

        var other = t.Begin("olga");
        other.Create(Recorder, Id("A"), v => v.Set(Host, "h"));
        Assert.IsTrue(other.Problems() is [{ Why: Why.Forbidden }], string.Join(" | ", other.Problems()));
    }

    [TestMethod]
    public async Task A_scope_as_the_server_for_an_account_sees_everything_and_needs_no_permission_but_does_no_more_than_the_account_can()
    {
        var t = await StartAsync();
        var s = t.Engine.Begin(Id("olga"), asServer: true);
        Assert.AreEqual("10.0.0.B", s.Get(Id("rb")).Get(Host));
        Assert.AreEqual("device", s.Get(Id("rb")).Get(Password)!.Value);
        s.Set(Id("ra"), Firmware, "6.0");
        await s.CommitAsync();
        Assert.AreEqual("Strom.DoesMore", (await Fails(Why.Forbidden, () => { var o = t.Engine.Begin(Id("olga"), asServer: true); o.Put(Id("olga"), Core.Roles, Id("admin")); return o.CommitAsync(); })).Name);
        await Fails(Why.Forbidden, () => { var o = t.Engine.Begin(Id("max"), asServer: true); o.Set(Id("ada"), Core.Enabled, false); return o.CommitAsync(); });
    }

    [TestMethod]
    public async Task A_scope_is_committed_once()
    {
        var t = await StartAsync();
        var s = t.Begin();
        s.Set(Id("ra"), Port, 1);
        await s.CommitAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => s.CommitAsync());
        Assert.ThrowsExactly<InvalidOperationException>(() => s.Set(Id("ra"), Port, 2));
        var nothing = t.Begin();
        Assert.AreEqual(t.Engine.Sequence, await nothing.CommitAsync());
    }

    [TestMethod]
    public async Task The_facts_that_every_node_has_are_written_by_creating_deleting_and_restoring_only()
    {
        var t = await StartAsync();
        var refused = await t.Fails(Why.Invalid, null, s => s.Create(Core.Ambit, Id("A"), v => v.Set(new Property<string>("Strom.Type"), "Cctv.Recorder")));
        Assert.AreEqual("Strom.NoProperty", refused.Name);
    }
}
