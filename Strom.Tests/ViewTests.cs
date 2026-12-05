using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What an account does not see is not there for it (V1 to V5, N5).</summary>
[TestClass]
public sealed class ViewTests
{
    [TestMethod]
    public async Task An_operator_sees_no_roles_and_accounts_and_whoever_manages_access_does()
    {
        var t = await StartAsync();
        foreach (var node in new[] { "north", "A", "ra", "a1", "a2", "ga" })
            Assert.IsTrue(t.Sees("olga", node), node);
        foreach (var node in new[] { "operator", "manager", "max", "B", "rb", "b1", "boss", "super" })
            Assert.IsFalse(t.Sees("olga", node), node);
        Assert.IsTrue(new[] { "operator", "manager", "olga" }.All(n => t.Sees("max", n)) && !t.Sees("max", "boss"));
    }

    [TestMethod]
    public async Task A_role_whose_permissions_do_nothing_on_its_nodes_shows_nothing_not_even_the_way_there()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "north", "useless", "una", ["ga"], Ptz.Name));   // groups have nothing to move
        Assert.IsFalse(t.Sees("una", "ga") || t.Sees("una", "A"));
        Assert.IsTrue(t.Sees("una", "north"));                                             // the way to the account
        await t.Do(null, s => s.Put(Id("useless"), Core.Permissions, LiveView.Name, true));
        Assert.IsTrue(t.Sees("una", "ga") && t.Sees("una", "A"));
    }

    [TestMethod]
    public async Task Only_the_administrators_of_the_server_see_them()
    {
        var t = await StartAsync();
        Assert.IsTrue(t.Sees("boss", "boss"));
        foreach (var account in new[] { "ada", "tom", "max", "gus" })
            Assert.IsFalse(t.Sees(account, "boss"), account);
    }

    [TestMethod]
    public async Task The_way_to_a_listed_node_shows_what_anyone_reads_and_gives_no_permission()
    {
        var t = await StartAsync();
        var gus = t.Read("gus");
        Assert.AreEqual("Recorder 1", gus.Get(Id("ra")).Get(Core.Name));
        Assert.IsNull(gus.Get(Id("ra")).Get(Host));
        Assert.AreEqual(RecorderState.Unknown, gus.Get(Id("ra")).Get(State));
        Assert.IsNull(gus.Find(Id("a2")));
        Assert.IsEmpty(gus.Get(Id("ra")).May);
        CollectionAssert.AreEqual(new[] { LiveView }, gus.Get(Id("a1")).May.ToList());
        await t.Fails(Why.Forbidden, "gus", s => s.Set(Id("a1"), Core.Name, "x"));
        await t.Do("gus", s => s.Put(Id("a1"), Core.Tags, "Entrance", new Tag("Main door")));
    }

    [TestMethod]
    public async Task What_an_account_may_do_on_a_node_creating_under_it_included()
    {
        var t = await StartAsync();
        Assert.AreEqual("Cctv.LiveView", May("olga", "a1"));
        Assert.AreEqual("", May("olga", "ra"));                                             // LiveView does nothing on a recorder
        Assert.AreEqual("", May("gus", "A"));
        Assert.AreEqual("Strom.Self", May("gus", "gus"));
        Assert.AreEqual("Cctv.LiveView Cctv.Management Cctv.Playback Cctv.Ptz", May("boss", "a1"));   // Playback: to be exported
        Assert.AreEqual("Cctv.DeviceInfo Cctv.Management Strom.ManageAmbits", May("tom", "A"));          // recorders, ambits; not roles and accounts

        string May(string account, string node) => string.Join(" ", t.Read(account).Get(Id(node)).May.Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [TestMethod]
    public async Task What_may_be_created_under_a_node_is_in_what_an_account_may_do_there()
    {
        var (p, q) = (new Permission("X.P"), new Permission("X.Q"));
        NodeType parent = null!;
        var child = new NodeType("X.Child") { Under = () => [parent], Manage = q };
        parent = new NodeType("X.Parent") { Under = () => [Core.Ambit], Manage = p };
        var t = await StartAsync(s => s.Load(new Module("X") { Permissions = [p, q], Types = [parent, child] }));
        await t.Do(null, s => { s.Create(parent, Id("A"), id: Id("x1")); AddAccount(s, "A", "xs", "xena", ["A"], q.Name); });
        CollectionAssert.AreEqual(new[] { q }, t.Read("xena").Get(Id("x1")).May.ToList());
        await t.Do("xena", s => s.Create(child, Id("x1"), id: Id("x2")));
        await t.Fails(Why.Forbidden, "xena", s => s.Delete(Id("x1")));
    }

    [TestMethod]
    public async Task Hidden_references_are_left_out_and_of_a_secret_an_account_reads_only_that_it_is_set()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("guard"), Core.Nodes, Id("ga")));
        Assert.AreEqual("a1", Names(t.Read("gus").Get(Id("ga")).Get(Channels)));
        Assert.AreEqual("a1", Names(t.Read("gus").Get(Id("ga")).Targets(Channels).Select(n => n.Id)));
        Assert.AreEqual(Secret.Withheld, t.Read("tom").Get(Id("ra")).Get(Password));
        Assert.IsTrue(t.Read("tom").Get(Id("ra")).Get(Password)!.IsWithheld);
        Assert.IsNull(t.Read("olga").Get(Id("ra")).Get(Password));
        Assert.AreEqual("device", t.Read().Get(Id("ra")).Get(Password)!.Value);
    }

    [TestMethod]
    public async Task A_search_finds_only_by_what_the_account_reads_and_never_by_a_secret()
    {
        var t = await StartAsync();
        Assert.AreEqual("ra rb", Names(t.Read("tom").Where(Username, "admin")));
        Assert.AreEqual("ra", Names(t.Read("ada").Where(Username, "admin")));
        Assert.AreEqual("", Names(t.Read("olga").Where(Username, "admin")));
        Assert.AreEqual("a1", Names(t.Read("olga").Where(Core.Name, "Channel 1")));
        Assert.AreEqual("ga", Names(t.Read("olga").Where(Channels, Id("a1"))));
        Assert.AreEqual("", Names(t.Read("gus").Where(Channels, Id("a1"))));   // gus does not see the group
        Assert.AreEqual("Strom.NotLookedUp", Assert.ThrowsExactly<Refused>(() => t.Read().Where(Password, new Secret("device"))).Name);
        Assert.AreEqual("Strom.NotLookedUp", Assert.ThrowsExactly<Refused>(() => t.Read().Where(new Property<Tag>("X.Tag"), new Tag("x"))).Name);
    }

    [TestMethod]
    public async Task An_element_that_is_not_there_for_an_account_is_not_there_to_take_out_either()
    {
        var t = await StartAsync();
        await t.Do(null, s => { AddRole(s, "north", "editor", ["ga"], Management.Name); s.Put(Id("gus"), Core.Roles, Id("editor")); });
        await t.Do("gus", s => { s.Remove(Id("ga"), Channels, Id("a2")); s.Remove(Id("ga"), Channels, Id("nothing")); });   // gus sees a1 only
        Assert.AreEqual("a2 a1", Names(t.Read().Get(Id("ga")).Get(Channels)));
        await t.Do("gus", s => s.Remove(Id("ga"), Channels, Id("a1")));
        Assert.AreEqual("a2", Names(t.Read().Get(Id("ga")).Get(Channels)));
        await t.Fails(Why.Forbidden, "olga", s => s.Remove(Id("ga"), Channels, Id("a2")));
        await t.Do(null, s => s.Delete(Id("a2")));
        await t.Do("tom", s => s.Remove(Id("ga"), Channels, Id("a2")));       // not there: nothing changes
        await t.Do(null, s => s.Restore(Id("a2")));
        Assert.AreEqual("a2", Names(t.Read().Get(Id("ga")).Get(Channels)));
        await t.Do("tom", s => { s.Remove(Id("ga"), Channels, Id("a2")); s.Delete(Id("a2")); });
        await t.Do(null, s => s.Restore(Id("a2")));
        Assert.AreEqual("", Names(t.Read().Get(Id("ga")).Get(Channels)));
    }

    [TestMethod]
    public async Task Another_node_in_a_single_reference_replaces_what_it_held_seen_or_not()
    {
        var main = new Ref("X.Main") { To = () => [Channel] };
        var t = await StartAsync(s => s.Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = LiveView, Properties = [main] }] }));
        await t.Do("boss", s => s.Set(Id("A"), main, Id("b1")));
        Assert.IsNull(t.Read("olga").Get(Id("A")).Get(main));
        await t.Do("olga", s => s.Clear(Id("A"), main));                     // nothing for olga
        Assert.AreEqual(Id("b1"), t.Read().Get(Id("A")).Get(main));
        await t.Do("olga", s => s.Set(Id("A"), main, Id("a1")));
        Assert.AreEqual(Id("a1"), t.Read().Get(Id("A")).Get(main));
        await t.Do("olga", s => s.Clear(Id("A"), main));
        Assert.IsNull(t.Read().Get(Id("A")).Get(main));
    }

    [TestMethod]
    public async Task A_node_that_is_hidden_and_one_that_never_was_are_refused_alike_also_as_targets()
    {
        var t = await StartAsync();
        await t.Do(null, s => { AddRole(s, "north", "editor", ["ga"], Management.Name); s.Put(Id("gus"), Core.Roles, Id("editor")); });
        foreach (var target in new[] { "b1", "nothing" })
        {
            var refusals = new[]
            {
                await t.Fails(Why.NotFound, "gus", s => s.Put(Id("ga"), Channels, Id(target))),
                await t.Fails(Why.NotFound, "gus", s => s.Set(Id(target), Core.Name, "x")),
                await Fails(Why.NotFound, () => t.Invoke("gus", target, Move)),
                await Fails(Why.NotFound, () => Task.FromResult(t.Read("gus").Get(Id(target)))),
            };
            Assert.IsTrue(refusals.All(r => r.Message == $"There is no node {Id(target)}."), string.Join(" | ", refusals.Select(r => r.Message)));
        }
    }

    [TestMethod]
    public async Task A_rule_broken_on_a_node_an_account_does_not_see_does_not_say_which()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Create(Group, Id("B"), v => v.Set(Core.Name, "Wall"), Id("gb"));
            s.Create(Tile, Id("gb"), v => v.Set(Core.Name, "Tile").Set(Shown, Id("a1")));
            s.Put(Id("operator"), Core.Permissions, Management.Name, true);
        });
        var hidden = await t.Fails(Why.Conflict, "olga", s => s.Delete(Id("a1")));   // the tile is in ambit B
        Assert.IsTrue(hidden is { Name: "Strom.InTheWay", Problems: [{ Node: null, Property: null }] }, hidden.Message);
        Assert.AreEqual("Strom.Required", (await t.Fails(Why.Invalid, "tom", s => s.Delete(Id("a1")))).Name);
    }

    [TestMethod]
    public async Task A_property_names_the_permission_that_writes_it_and_no_other_does()
    {
        var t = await StartAsync();
        await t.Fails(Why.Forbidden, "tom", s => s.Set(Id("ra"), Firmware, "mine"));   // only the server
        await t.Fails(Why.Forbidden, "boss", s => s.Set(Id("ra"), Firmware, "mine"));
        await t.Fails(Why.Forbidden, "boss", s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h").Set(Firmware, "mine")));
        await t.Do("olga", s => s.Put(Id("a1"), Core.Tags, "Entrance", new Tag("Main door")));   // on channels, whoever sees them live
        await t.Fails(Why.Forbidden, "olga", s => s.Set(Id("a1"), Core.Name, "x"));
        await t.Do(null, s =>
        {
            s.Remove(Id("technician"), Core.Nodes, Id("north"));
            s.Put(Id("technician"), Core.Nodes, Id("b1"));
            s.Remove(Id("technician"), Core.Permissions, Management.Name);
            s.Put(Id("technician"), Core.Permissions, Ptz.Name, true);
        });
        await t.Fails(Why.Forbidden, "tom", s => s.Put(Id("b1"), Core.Tags, "Entrance", new Tag("Main door")));
    }

    [TestMethod]
    public async Task Anyone_is_whoever_sees_the_node_so_no_one_creates_what_they_would_not_see()
    {
        var p = new Permission("X.P");
        var note = new NodeType("X.Note") { Under = () => [Core.Ambit], Read = p, Manage = Permission.Anyone, Properties = [new Property<string>("X.Text")] };
        var t = await StartAsync(s => s.Load(new Module("X") { Permissions = [p], Types = [note] }));
        await t.Do(null, s => AddAccount(s, "A", "xs", "xena", ["A"], p.Name));
        await t.Do("xena", s => s.Create(note, Id("A"), id: Id("n1")));
        await t.Fails(Why.Forbidden, "olga", s => s.Create(note, Id("A")));          // sees the ambit, and no notes
        await t.Fails(Why.NotFound, "olga", s => s.Delete(Id("n1")));
        await t.Do("xena", s => s.Delete(Id("n1")));
    }

    [TestMethod]
    public async Task Everyone_keeps_nodes_of_their_own_which_name_only_what_their_owner_may_use()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine").Put(Favourites, Id("a1")), Id("mine")));
        Assert.IsTrue(t.Sees("olga", "mine") && !t.Sees("max", "mine") && t.Sees("max", "olga") && t.Sees("boss", "mine"));
        await t.Fails(Why.Forbidden, "max", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "x")));
        await t.Do(null, s => { s.Remove(Id("operator"), Core.Permissions, LiveView.Name); s.Put(Id("operator"), Core.Permissions, Ptz.Name, true); });
        await t.Fails(Why.Forbidden, "olga", s => s.Put(Id("mine"), Favourites, Id("a2")));   // sees it, but not live
        await t.Do("olga", s => s.Remove(Id("mine"), Favourites, Id("a1")));                 // taking out needs nothing on the target
    }

    [TestMethod]
    public async Task References_with_a_value_each_leave_out_what_is_hidden()
    {
        var positions = new Refs<string>("X.Positions") { To = () => [Channel] };
        var wall = new NodeType("X.Wall") { Under = () => [Core.Ambit], Read = LiveView, Manage = LiveView, Properties = [positions] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [wall] }));
        await t.Do("boss", s => { s.Create(wall, Id("A"), id: Id("w")); s.Put(Id("w"), positions, Id("a1"), "0,0"); s.Put(Id("w"), positions, Id("b1"), "1,0"); });
        Assert.AreEqual("0,0", t.Read("olga").Get(Id("w")).Get(positions).Single(p => p.Key == Id("a1")).Value);
        Assert.HasCount(1, t.Read("olga").Get(Id("w")).Get(positions));
        Assert.HasCount(2, t.Read("boss").Get(Id("w")).Get(positions));
    }

    [TestMethod]
    public async Task Nodes_are_found_in_an_order_that_tells_nothing_about_others()
    {
        var t = await StartAsync();
        var all = t.Read().OfType(Channel).Select(n => n.Id).ToList();
        CollectionAssert.AreEqual(all.Order().ToList(), all);
        var children = t.Read("olga").Get(Id("A")).Children.Select(n => n.Id).ToList();
        CollectionAssert.AreEqual(children.Order().ToList(), children);
    }

    [TestMethod]
    public async Task A_disabled_or_deleted_account_sees_nothing_and_does_nothing()
    {
        var t = await StartAsync();
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, false));
        Assert.AreEqual("Strom.Disabled", Assert.ThrowsExactly<Refused>(() => t.Read("olga")).Name);
        await t.Fails(Why.Forbidden, "olga", s => s.Put(Id("a1"), Core.Tags, "x", new Tag("y")));
        await Fails(Why.Forbidden, () => t.Invoke("olga", "olga", Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret("x")).Set(Core.NewPassword, new Secret("y"))));
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, true));
        Assert.IsTrue(t.Sees("olga", "a1"));
        await t.Do("ada", s => s.Delete(Id("olga")));
        Assert.AreEqual("Strom.Disabled", Assert.ThrowsExactly<Refused>(() => t.Read("olga")).Name);
        Assert.AreEqual("Strom.Disabled", Assert.ThrowsExactly<Refused>(() => t.Read("a1")).Name);   // no account
    }
}
