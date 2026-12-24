using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What is removed is removed permanently: what a delete removes with the node (N4), and what a module that is not loaded has left, which no one sees (N6).</summary>
[TestClass]
public sealed class TakingOutTests
{
    [TestMethod]
    public async Task A_delete_takes_out_for_good_what_cannot_exist_without_the_node_and_the_references_to_all_of_it()
    {
        var to = new Ref("X.To") { To = () => [Channel] };
        var pointer = new NodeType("X.Pointer") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, to] };
        var holder = new NodeType("X.Holder") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, to with { Essential = true }] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [pointer, holder] }));
        await t.Do(null, s =>
        {
            s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("a1")), Id("bm"));
            s.Create(Group, Id("B"), v => v.Set(Core.Name, "x").Put(Channels, Id("a1")).Put(Channels, Id("b1")), Id("gb"));
            s.Create(pointer, Id("B"), v => v.Set(Core.Name, "x").Set(to, Id("a2")), Id("p"));
            s.Create(holder, Id("B"), v => v.Set(Core.Name, "x").Set(to, Id("a2")), Id("h"));   // the same property, which only the holder cannot exist without
        });
        await t.Do(null, s => s.Delete(Id("ra")));

        Uuid[] gone = [Id("ra"), Id("a1"), Id("a2"), Id("bm"), Id("h")];
        string[] named = [Id("a1").ToString(), Id("a2").ToString()];
        Assert.IsFalse(t.Read().World.Nodes.Any(n => gone.Contains(n.Key)));
        Assert.IsFalse(t.Store.Facts.Any(f => gone.Contains(f.Node) || named.Contains(f.Key)));
        Assert.AreEqual("b1", Names(t.Read().Get(Id("gb")).Get(Channels)));
        Assert.AreEqual("", Names(t.Read().Get(Id("ga")).Get(Channels)));
        Assert.IsEmpty(t.Read().Get(Id("guard")).Get(Core.Nodes));
        Assert.IsNotNull(t.Read().Find(Id("p")));
        Assert.IsFalse(t.Store.Facts.Any(f => f.Property == to.Name));

        await t.Do(null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("ra")));   // the id is free again
        Assert.AreEqual("Recorder 1", t.Read().Get(Id("ra")).Get(Core.Name));
        Assert.IsEmpty(t.Read().Get(Id("ra")).Children);
    }

    [TestMethod]
    public async Task A_delete_takes_out_what_there_is_when_it_commits()
    {
        var t = await StartAsync();
        var s = t.Begin();
        s.Delete(Id("ra"));
        Assert.IsNull(s.Find(Id("a1")));   // in the scope, it is not there from now on
        await t.Do(null, o => { o.Create(Channel, Id("ra"), v => v.Set(Core.Name, "new"), Id("a3")); o.Put(Id("ga"), Channels, Id("a3")); });
        await s.CommitAsync();
        Assert.IsNull(t.Read().World.Find(Id("a3")));
        Assert.AreEqual("", Names(t.Read().Get(Id("ga")).Get(Channels)));
    }

    [TestMethod]
    public async Task A_delete_also_takes_out_what_its_own_scope_has_written()
    {
        foreach (var isFirst in new[] { true, false })
        {
            var t = await StartAsync();
            var s = t.Begin();
            if (!isFirst)
                s.Delete(Id("ra"));
            s.Set(Id("ra"), Port, 8001);
            s.Set(Id("a1"), State, RecorderState.Online);   // a1 is under ra
            if (isFirst)
                s.Delete(Id("ra"));
            await s.CommitAsync();
            Assert.IsNull(t.Read().World.Find(Id("ra")));
            Assert.IsNull(t.Read().World.Find(Id("a1")));
            Assert.IsFalse(t.Store.Facts.Any(f => f.Node == Id("ra") || f.Node == Id("a1")));
        }
    }

    [TestMethod]
    public async Task A_node_whose_essential_reference_the_scope_changes_stays_when_what_it_referred_to_is_deleted()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("a1")), Id("bm")));
        var s = t.Begin();
        s.Set(Id("bm"), Of, Id("b1"));
        s.Delete(Id("a1"));
        Assert.IsNotNull(s.Find(Id("bm")));
        await s.CommitAsync();
        Assert.AreEqual(Id("b1"), t.Read().Get(Id("bm")).Get(Of));
    }

    [TestMethod]
    public async Task A_scope_that_creates_a_node_under_one_that_it_deletes_is_refused()
    {
        var t = await StartAsync();
        foreach (var account in new[] { null, "tom" })
        {
            var under = await t.Fails(Why.NotFound, account, s => { s.Create(Channel, Id("ra"), v => v.Set(Core.Name, "new"), Id("a3")); s.Delete(Id("ra")); });
            Assert.AreEqual((Id("ra"), $"There is no node {Id("ra")}."), (under.Problems[0].Node, under.Problems[0].Text));
            var needing = await t.Fails(Why.NotFound, account, s => { s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("a1")), Id("bm")); s.Delete(Id("a1")); });
            Assert.AreEqual((Of.Name, $"There is no node {Id("a1")}."), (needing.Problems[0].Property, needing.Problems[0].Text));
        }
        Assert.IsTrue(t.Exists("ra") && t.Exists("a1"));
    }

    [TestMethod]
    public async Task A_node_created_again_with_the_id_of_a_deleted_one_is_as_it_was_to_a_scope_that_read_it_before()
    {
        var t = await StartAsync();
        var s = t.Begin("tom");
        Assert.AreEqual(Id("ra"), s.Where(Host, "10.0.0.A").Single().Id);
        s.Set(Id("rb"), Port, 8001);

        await t.Do(null, o => o.Delete(Id("ra")));
        await t.Do(null, o => o.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("ra")));
        await s.CommitAsync();   // S2: what is as it was again has not changed
    }

    [TestMethod]
    public async Task What_a_module_that_is_not_loaded_has_left_can_be_taken_out_for_good_and_no_view_changes()
    {
        var sample = await StartAsync();
        Assert.AreEqual(Why.Invalid, (await Assert.ThrowsExactlyAsync<Refused>(() => sample.Engine.ForgetAsync("Cctv"))).Why);
        await sample.Do("olga", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine").Put(Favourites, Id("a1")), Id("mine")));
        await sample.Do(null, s => s.Put(Id("operator"), Core.Nodes, Id("a1")));

        var t = await sample.RestartAsync(_ => { });
        var follower = t.Follow("boss");
        var before = follower.Next()!.Facts.Count;
        Assert.AreEqual(8, await t.Engine.ForgetAsync("Cctv"));   // ra a1 a2 rb b1 b2 ga mine
        Assert.IsNull(follower.Next());
        Assert.IsFalse(t.Store.Facts.Any(f => f.Property.StartsWith("Cctv.") || (f.Json?.Contains("Cctv.") ?? false) || f.Key == Id("a1").ToString()));
        Assert.HasCount(before, t.Follow("boss").Next()!.Facts);
        Assert.IsTrue((await t.RestartAsync()).Sees("gus", "gus"));
        Assert.IsEmpty((await t.RestartAsync(s => LoadInto(s))).Read().OfType(Recorder));
    }
}
