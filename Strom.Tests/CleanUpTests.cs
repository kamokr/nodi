using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What is taken out for good changes nothing that anyone sees (N6).</summary>
[TestClass]
public sealed class CleanUpTests
{
    [TestMethod]
    public async Task Cleanup_takes_out_what_was_deleted_30_days_ago_with_what_needs_it_and_no_view_changes()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Create(Bookmark, Id("B"), v => v.Set(Core.Name, "x").Set(Of, Id("a1")), Id("bm"));
            s.Create(Group, Id("B"), v => v.Set(Core.Name, "x").Put(Channels, Id("a1")).Put(Channels, Id("b1")), Id("gb"));
        });
        await t.Do(null, s => s.Delete(Id("ra")));
        var follower = t.Follow("boss");
        follower.Next();

        t.Time.Now += TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1);
        Assert.AreEqual(0, await t.Engine.CleanUpAsync());
        await t.Do(null, s => s.Delete(Id("rb")));
        follower.Next();
        t.Time.Now += TimeSpan.FromSeconds(1);
        Assert.AreEqual(4, await t.Engine.CleanUpAsync());   // ra, a1, a2, bm
        Assert.IsNull(follower.Next());
        Assert.IsFalse(t.Store.Facts.Any(f => f.Node == Id("bm") || f.Node == Id("a2") || f.Key == Id("a1").ToString()));
        await t.Fails(Why.NotFound, "boss", s => s.Restore(Id("ra")));
        await t.Do(null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("ra")));   // the id is free again
        Assert.AreEqual("Recorder 1", t.Read().Get(Id("ra")).Get(Core.Name));

        t.Time.Now += TimeSpan.FromDays(30);
        Assert.AreEqual(3, await t.Engine.CleanUpAsync());   // rb, b1, b2
        Assert.AreEqual("", Names(t.Read().Get(Id("gb")).Get(Channels)));
    }

    [TestMethod]
    public async Task How_long_a_delete_can_be_undone_is_a_setting()
    {
        var store = new MemoryStore();
        var time = new TestTime();
        var engine = await new Server(store) { Time = time, KeepDeleted = TimeSpan.FromHours(1) }.StartAsync();
        await engine.DoAsync(s => s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "x"), Id("x")));
        await engine.DoAsync(s => s.Delete(Id("x")));
        time.Now += TimeSpan.FromHours(1);
        Assert.AreEqual(1, await engine.CleanUpAsync());
    }

    [TestMethod]
    public async Task A_node_created_again_with_an_id_that_a_cleanup_has_freed_is_as_it_was_to_a_scope_that_read_it_before()
    {
        var t = await StartAsync();
        var s = t.Begin("tom");
        Assert.AreEqual(Id("ra"), s.Where(Host, "10.0.0.A").Single().Id);
        s.Set(Id("rb"), Port, 8001);

        await t.Do(null, o => o.Delete(Id("ra")));
        t.Time.Now += TimeSpan.FromDays(30);
        Assert.AreEqual(3, await t.Engine.CleanUpAsync());   // ra, a1, a2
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
