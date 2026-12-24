using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>A node exists as long as everything it depends on exists (N1 to N5).</summary>
[TestClass]
public sealed class NodeTests
{
    [TestMethod]
    public async Task Deleting_an_ambit_is_one_write_and_everything_in_it_is_gone()
    {
        var t = await StartAsync();
        var s = t.Begin();
        s.Delete(Id("A"));
        Assert.HasCount(1, s.Writes);
        await s.CommitAsync();

        foreach (var gone in new[] { "A", "ra", "a1", "a2", "ga", "olga", "operator" })
            Assert.IsFalse(t.Exists(gone), gone);
        Assert.IsTrue(t.Exists("b1"));
    }

    [TestMethod]
    public async Task A_deleted_node_leaves_the_lists_that_name_it()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Delete(Id("a2")));
        Assert.AreEqual("a1", Names(t.Read().Get(Id("ga")).Get(Channels)));
        Assert.IsFalse(t.Store.Facts.Any(f => f.Key == Id("a2").ToString()));
    }

    [TestMethod]
    public async Task What_a_node_requires_cannot_be_deleted_unless_that_node_goes_too()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Create(Group, Id("B"), v => v.Set(Core.Name, "Wall"), Id("gb"));
            s.Create(Tile, Id("gb"), v => v.Set(Core.Name, "Tile").Set(Shown, Id("a1")), Id("t"));
        });
        foreach (var node in new[] { "a1", "ra", "A" })
            Assert.AreEqual("Nodi.Required", (await t.Fails(Why.Invalid, null, s => s.Delete(Id(node)))).Name);

        await t.Do(null, s => { s.Delete(Id("a1")); s.Delete(Id("t")); });
        Assert.IsFalse(t.Exists("a1") || t.Exists("t"));
        await t.Do(null, s => s.Create(Tile, Id("gb"), v => v.Set(Core.Name, "Tile").Set(Shown, Id("a2")), Id("t2")));
        await t.Fails(Why.Invalid, null, s => s.Delete(Id("a2")));
        await t.Do(null, s => s.Delete(Id("north")));   // the tile goes with it
    }

    [TestMethod]
    public async Task What_is_essential_takes_the_node_with_it()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "Bookmark").Set(Of, Id("a1")), Id("bm")));
        await t.Do(null, s => s.Delete(Id("A")));
        Assert.IsFalse(t.Exists("bm"));
        Assert.IsFalse(t.Store.Facts.Any(f => f.Node == Id("bm")));
    }

    [TestMethod]
    public async Task What_roles_elsewhere_grant_in_a_deleted_ambit_goes_with_it_and_does_not_come_back_with_its_ids()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Delete(Id("A")));
        Assert.IsFalse(t.Sees("gus", "a1") || t.Sees("gus", "A"));
        Assert.IsEmpty(t.Read().Get(Id("guard")).Get(Core.Nodes));
        await t.Do(null, s =>
        {
            s.Create(Core.Ambit, Id("north"), v => v.Set(Core.Name, "Site A"), Id("A"));
            s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("ra"));
            s.Create(Channel, Id("ra"), v => v.Set(Core.Name, "Channel 1"), Id("a1"));
        });
        Assert.IsFalse(t.Sees("gus", "a1"));
    }

    [TestMethod]
    public async Task Nodes_of_a_module_that_is_not_loaded_are_not_there_until_it_is_loaded_again()
    {
        var sample = await StartAsync();
        var t = await sample.RestartAsync(_ => { });
        Assert.IsFalse(t.Exists("ra") || t.Exists("a1") || t.Sees("boss", "ra"));
        Assert.IsTrue(t.Exists("A") && t.Exists("olga"));
        Assert.IsFalse(t.Sees("gus", "A"), "a role that lists a node that is not there shows no path to it");
        await t.Do(null, s => s.Set(Id("guard"), Core.Name, "can still be written"));
        await t.Do(null, s => s.Create(Core.Ambit, Id("north"), v => v.Set(Core.Name, "Site C"), Id("C")));

        var again = await t.RestartAsync(s => LoadInto(s));
        Assert.IsTrue(again.Sees("gus", "a1"));
        Assert.AreEqual("a2 a1", Names(again.Read().Get(Id("ga")).Get(Channels)));
        Assert.AreEqual(30, again.Read().Get(Id("C")).Get(Retention));
        await again.Do(null, s => s.Create(Recorder, Id("C"), v => v.Set(Host, "10.0.0.9")));
    }

    [TestMethod]
    public async Task A_node_under_a_parent_it_may_not_be_under_any_more_is_not_there()
    {
        var t = await StartAsync();
        var other = await t.RestartAsync(s => LoadInto(s, WithGroup(underAmbits: false, Channels)));
        Assert.IsFalse(other.Exists("ga"));
        await other.Fails(Why.NotFound, null, s => s.Set(Id("ga"), Core.Name, "x"));          // not even for the server (N3)
        await other.Fails(Why.NotFound, null, s => s.Put(Id("guard"), Core.Nodes, Id("ga")));
        await other.Fails(Why.NotFound, null, s => s.Delete(Id("ga")));
        Assert.AreEqual("Nodi.IsTaken", (await other.Fails(Why.Conflict, null, s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "x"), Id("ga")))).Name);    // N1
        Assert.IsTrue((await other.RestartAsync(s => LoadInto(s))).Exists("ga"));
    }

    [TestMethod]
    public async Task A_reference_to_a_node_of_a_type_it_may_not_name_any_more_is_not_there()
    {
        var t = await StartAsync();
        var other = await t.RestartAsync(s => LoadInto(s, WithGroup(underAmbits: true, Channels with { To = () => [Recorder] })));
        Assert.IsEmpty(other.Read().Get(Id("ga")).Get(Channels));
        Assert.HasCount(2, (await other.RestartAsync(s => LoadInto(s))).Read().Get(Id("ga")).Get(Channels));
    }

    [TestMethod]
    public async Task A_node_whose_essential_reference_names_a_node_of_a_type_it_may_not_name_any_more_is_not_there()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Bookmark, Id("A"), v => v.Set(Core.Name, "door").Set(Of, Id("a1")), Id("bm")));
        var bookmark = new NodeType(Bookmark.Name) { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Of with { To = () => [Recorder] }] };
        var other = await t.RestartAsync(s => LoadInto(s, new Module("Cctv") { Permissions = Cctv.Module.Permissions, Types = [.. Cctv.Module.Types.Select(t => t == Bookmark ? bookmark : t)], Extensions = Cctv.Module.Extensions }));
        Assert.IsFalse(other.Exists("bm"));
        Assert.IsTrue(other.Exists("a1"));
        Assert.IsTrue((await other.RestartAsync(s => LoadInto(s))).Exists("bm"));
    }

    /// <summary>The sample module with another version of groups.</summary>
    private static Module WithGroup(bool underAmbits, Refs channels)
    {
        NodeType group = null!;
        group = new NodeType(Group.Name) { Under = () => underAmbits ? [Core.Ambit, group] : [group], Read = LiveView, Manage = Management, Properties = [Core.Name, channels] };
        var tile = new NodeType(Tile.Name) { Under = () => [group], Read = LiveView, Manage = Management, Properties = Tile.Properties };
        return new Module("Cctv") { Permissions = Cctv.Module.Permissions, Types = [.. Cctv.Module.Types.Select(t => t == Group ? group : t == Tile ? tile : t)], Extensions = Cctv.Module.Extensions };
    }

    [TestMethod]
    public async Task What_has_gone_cannot_be_written_named_or_told_of_by_the_server_either()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Delete(Id("ra")));
        await t.Fails(Why.NotFound, null, s => s.Set(Id("a1"), State, RecorderState.Online));
        await t.Fails(Why.NotFound, null, s => s.Put(Id("ga"), Channels, Id("a1")));
        await t.Fails(Why.NotFound, null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, default)));
        await t.Fails(Why.NotFound, null, s => s.Delete(Id("a1")));
        await t.Fails(Why.NotFound, null, s => s.Set(Id("nothing"), Core.Name, "x"));
        await t.Do(null, s =>
        {
            if (s.Find(Id("a1")) is { } there)
                s.Set(there.Id, State, RecorderState.Online);
        });
    }

    [TestMethod]
    public async Task What_the_types_do_not_have_cannot_be_written_or_named()
    {
        var t = await StartAsync();
        Assert.AreEqual("Nodi.WrongTarget", (await t.Fails(Why.Invalid, null, s => s.Put(Id("ga"), Channels, Id("rb")))).Name);
        Assert.AreEqual("Nodi.NoProperty", (await t.Fails(Why.Invalid, null, s => s.Set(Id("A"), Host, "h"))).Name);
        Assert.AreEqual("Nodi.NoProperty", (await t.Fails(Why.Invalid, null, s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "x").Set(Host, "h")))).Name);
        Assert.AreEqual("Nodi.NoSignal", (await t.Fails(Why.Invalid, null, s => s.Send(Id("b1"), Restarted, v => v.Set(At, default)))).Name);
        Assert.AreEqual("Nodi.Required", (await t.Fails(Why.Invalid, null, s => s.Send(Id("rb"), Restarted))).Name);
        Assert.AreEqual("Nodi.NoType", (await t.Fails(Why.Invalid, null, s => s.Create(new NodeType("Cctv.Other") { Under = () => [], Manage = LiveView }, Id("A")))).Name);
    }

    [TestMethod]
    public async Task What_a_commit_creates_exists_after_it_with_all_that_it_needs()
    {
        var t = await StartAsync();
        Assert.AreEqual("Nodi.WouldNotExist", (await t.Fails(Why.Invalid, null, s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x")))).Name);
        Assert.AreEqual("Nodi.WrongTarget", (await t.Fails(Why.Invalid, null, s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("ra"))))).Name);
        Assert.AreEqual("Nodi.WrongParent", (await t.Fails(Why.Invalid, null, s => s.Create(Channel, Id("A"), v => v.Set(Core.Name, "x")))).Name);
        await t.Fails(Why.NotFound, null, s => s.Create(Channel, Id("nothing"), v => v.Set(Core.Name, "x")));
        await t.Fails(Why.NotFound, "tom", s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("nothing"))));
        Assert.AreEqual("Nodi.WouldNotExist", (await t.Fails(Why.Invalid, "tom", s => { s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "x"), Id("C")); s.Delete(Id("C")); })).Name);
    }

    [TestMethod]
    public async Task An_essential_reference_is_not_cleared_and_changes_only_to_a_node_that_exists()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("a1")), Id("bm")));
        Assert.AreEqual("Nodi.Essential", (await t.Fails(Why.Invalid, null, s => s.Clear(Id("bm"), Of))).Name);
        Assert.AreEqual("Nodi.Essential", (await t.Fails(Why.Invalid, "tom", s => s.Set(Id("bm"), Of, null))).Name);
        await t.Fails(Why.NotFound, null, s => { s.Set(Id("bm"), Of, Id("a2")); s.Delete(Id("a2")); });
        await t.Do(null, s => s.Set(Id("bm"), Of, Id("b1")));
        await t.Do(null, s => s.Delete(Id("A")));
        Assert.IsTrue(t.Exists("bm"));
    }

    [TestMethod]
    public async Task A_reference_that_is_an_initial_value_needs_no_permission_of_the_creator()
    {
        var to = new Ref("X.To") { To = () => [Channel], Needs = Management, InitialFrom = _ => Id("a1") };
        var pointer = new NodeType("X.Pointer") { Under = () => [Core.Ambit], Read = LiveView, Manage = LiveView, Properties = [Core.Name, to] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [pointer] }));
        await t.Do("olga", s => s.Create(pointer, Id("A"), v => v.Set(Core.Name, "x"), Id("p")));
        Assert.AreEqual(Id("a1"), t.Read("olga").Get(Id("p")).Get(to));
        await t.Fails(Why.Forbidden, "olga", s => s.Create(pointer, Id("A"), v => v.Set(Core.Name, "x").Set(to, Id("a1")), Id("q")));   // but a write of the creator does
    }

    [TestMethod]
    public async Task Nodes_that_need_only_each_other_hold_each_other_up_and_go_together()
    {
        var t = await StartAsync();
        await t.Do(null, Circle);
        Assert.IsTrue(t.Exists("m1") && t.Exists("m2") && t.Exists("m3"));
        await t.Do(null, s => s.Delete(Id("m1")));
        Assert.IsFalse(t.Exists("m1") || t.Exists("m2") || t.Exists("m3"));

        await t.Do(null, Circle);   // the ids are free again
        await t.Do(null, s => s.Set(Id("m1"), Of, Id("a1")));
        await t.Do(null, s => s.Delete(Id("a1")));
        Assert.IsFalse(t.Exists("m1") || t.Exists("m2") || t.Exists("m3"));

        static void Circle(Scope s)
        {
            s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("m2")), Id("m1"));
            s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("m1")), Id("m2"));
            s.Create(Bookmark, Id("A"), v => v.Set(Core.Name, "x").Set(Of, Id("m1")), Id("m3"));
        }
    }

    [TestMethod]
    public async Task A_long_chain_of_nodes_that_need_each_other_goes_as_a_whole()
    {
        const int length = 20_000;
        var t = await StartAsync();
        await t.Do(null, s => Chain(s, "a1"));
        Assert.HasCount(length, t.Read().OfType(Bookmark));
        await t.Do(null, s => s.Delete(Id("a1")));
        Assert.IsEmpty(t.Read().OfType(Bookmark));
        Assert.IsFalse(t.Store.Facts.Any(f => f.Property == Of.Name));

        await t.Do(null, s => Chain(s, "a2"));   // the ids are free again
        await t.Do(null, s => s.Set(Id("m0"), Of, Id($"m{length - 1}")));   // a circle
        await t.Do(null, s => s.Delete(Id("a2")));
        Assert.HasCount(length, t.Read().OfType(Bookmark));
        await t.Do(null, s => s.Delete(Id($"m{length / 2}")));
        Assert.IsEmpty(t.Read().OfType(Bookmark));

        static void Chain(Scope s, string first)
        {
            for (var i = 0; i < length; i++)
                s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id(i == 0 ? first : $"m{i - 1}")), Id($"m{i}"));
        }
    }

    [TestMethod]
    public async Task The_tree_is_100_levels_deep_at_most()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            for (var i = 2; i <= 100; i++)
                s.Create(Core.Ambit, Id(i == 2 ? "north" : $"d{i - 1}"), v => v.Set(Core.Name, "x"), Id($"d{i}"));
        });
        Assert.AreEqual("Nodi.TooDeep", (await t.Fails(Why.Invalid, null, s => s.Create(Core.Ambit, Id("d100"), v => v.Set(Core.Name, "x")))).Name);
        Assert.AreEqual("Nodi.TooDeep", (await t.Fails(Why.Invalid, "boss", s => s.Create(Core.Ambit, Id("d100"), v => v.Set(Core.Name, "x")))).Name);
    }

    [TestMethod]
    public async Task The_root_is_always_there_and_there_is_one()
    {
        var t = await StartAsync();
        Assert.AreEqual("Nodi.IsRoot", (await t.Fails(Why.Invalid, "boss", s => s.Delete(Core.RootId))).Name);
        Assert.AreEqual("Nodi.IsRoot", (await t.Fails(Why.Invalid, null, s => s.Delete(Core.RootId))).Name);
        await t.Fails(Why.Forbidden, "olga", s => s.Delete(Core.RootId));
        Assert.AreEqual("Nodi.WrongParent", (await t.Fails(Why.Invalid, "boss", s => s.Create(Core.Root, Id("A"), v => v.Set(Core.Name, "x")))).Name);
        Assert.AreEqual("Root", t.Read().Get(Core.RootId).Get(Core.Name));
        Assert.IsNull(t.Read().Get(Core.RootId).Parent);
    }

    [TestMethod]
    public async Task A_creation_can_be_repeated_as_the_id_is_taken_then_and_a_delete_frees_it()
    {
        var t = await StartAsync();
        static void Create(Scope s) => s.Create(Recorder, Id("A"), v => v.Set(Core.Name, "Gate").Set(Host, "h2"), Id("r2"));
        await t.Do("tom", Create);
        var refused = await t.Fails(Why.Conflict, "tom", Create);
        Assert.IsTrue(refused is { Name: "Nodi.IsTaken", Problems: [{ Node: { } id }] } && id == Id("r2"));
        await t.Do("tom", s => s.Delete(Id("r2")));
        await t.Do("tom", Create);   // a delete leaves nothing of the node, its id included
        Assert.AreEqual("Nodi.IsTaken", (await t.Fails(Why.Conflict, null, s => { s.Create(Core.Ambit, Id("A"), id: Id("x")); s.Create(Core.Ambit, Id("A"), id: Id("x")); })).Name);
    }

    [TestMethod]
    public async Task An_id_is_random()
    {
        var t = await StartAsync();
        foreach (var id in new[] { Uuid.Empty, Core.RootId, Uuid.Parse("1111111111111111111112") })
            Assert.AreEqual("Nodi.NotRandom", (await t.Fails(Why.Invalid, null, s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "x"), id))).Name);
        Assert.IsTrue(Uuid.NewRandom().IsRandom);
    }

    [TestMethod]
    public async Task A_node_in_use_cannot_be_deleted_and_a_restart_ends_the_use()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Session, Id("B"), v => v.Set(Recorded, Id("ra")), Id("session")));
        await t.Fails(Why.Invalid, "tom", s => s.Delete(Id("ra")));
        await t.Fails(Why.Forbidden, "tom", s => s.Delete(Id("session")));
        t = await t.RestartAsync();
        Assert.IsFalse(t.Exists("session"));
        Assert.IsTrue(t.Store.Facts.All(f => f.Node != Id("session")));
        await t.Do("tom", s => s.Delete(Id("ra")));
    }
}
