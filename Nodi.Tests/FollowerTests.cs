using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>A follower delivers the difference between what its messages have described and what there is now (D1, D2).</summary>
[TestClass]
public sealed class FollowerTests
{
    private static Copy Apply(Copy copy, Change? change)
    {
        if (change is not null)
            copy.Apply(change);
        return copy;
    }

    [TestMethod]
    public async Task An_account_that_gets_a_role_is_sent_what_it_sees_now_by_the_same_message_as_any_change()
    {
        var t = await StartAsync();
        var (follower, copy) = (t.Follow("gus"), t.NewCopy());
        Apply(copy, follower.Next());
        Assert.IsTrue(copy.Read().Find(Id("a1")) is not null && copy.Read().Find(Id("b1")) is null);
        await t.Do(null, s => s.Put(Id("guard"), Core.Nodes, Id("B")));
        Apply(copy, follower.Next());
        Assert.IsNotNull(copy.Read().Find(Id("b1")));
        await t.Do(null, s => s.Remove(Id("gus"), Core.Roles, Id("guard")));
        Apply(copy, follower.Next());
        Assert.IsTrue(copy.Read().Find(Id("a1")) is null && copy.Read().Find(Id("gus")) is not null);
    }

    [TestMethod]
    public async Task A_deleted_ambit_is_one_entry_and_references_to_what_was_in_it_go_in_the_same_message()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Group, Id("B"), v => v.Set(Core.Name, "x").Put(Channels, Id("a1")), Id("gb")));
        var follower = t.Follow("boss");
        follower.Next();
        await t.Do(null, s => s.Delete(Id("A")));
        var change = follower.Next()!;
        Assert.AreEqual("A", Names(change.Gone));
        Assert.AreEqual("gb:Cctv.Channels guard:Nodi.Nodes", string.Join(" ", change.Facts.Select(f => $"{NameOf(f.Node)}:{f.Property}").Order(StringComparer.Ordinal)));
        Assert.IsTrue(change.Facts.All(f => f.Json is null && f.Key == Id("a1").ToString()));
    }

    [TestMethod]
    public async Task An_account_is_told_nothing_of_what_it_may_not_read()
    {
        var t = await StartAsync();
        var follower = t.Follow("olga");
        follower.Next();
        await t.Do(null, s => { s.Set(Id("ra"), Host, "other"); s.Set(Id("ra"), Recording, true); s.Set(Id("rb"), State, RecorderState.Online); s.Set(Id("max"), Core.Name, "x"); });
        Assert.IsNull(follower.Next());
        Assert.AreEqual(t.Engine.Sequence, follower.Sequence);
    }

    [TestMethod]
    public async Task The_copy_of_a_disabled_account_empties()
    {
        var t = await StartAsync();
        var (follower, copy) = (t.Follow("olga"), t.NewCopy());
        Apply(copy, follower.Next());
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, false));
        Apply(copy, follower.Next());
        Assert.IsEmpty(copy.Read().OfType(Channel));
        Assert.IsNull(copy.Read().Find(Core.RootId));
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, true));
        Apply(copy, follower.Next());
        Assert.HasCount(2, copy.Read().OfType(Channel));
    }

    [TestMethod]
    public async Task A_signal_reaches_who_holds_its_permission_with_the_state_of_its_commit_and_its_payload_through_the_view()
    {
        var t = await StartAsync();
        var (ada, olga) = (t.Follow("ada"), t.Follow("olga"));
        ada.Next();
        olga.Next();
        await t.Do(null, s => { s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now).Put(Interrupted, Id("a1")).Put(Interrupted, Id("b1"))); s.Set(Id("a1"), State, RecorderState.Online); });
        var change = ada.Next()!;
        Assert.HasCount(1, change.Signals);
        Assert.HasCount(1, change.Facts);
        Assert.IsTrue(olga.Next() is { Signals.Count: 0, Facts.Count: 1 });   // olga sees ra, but does not hold DeviceInfo
        Assert.AreEqual("a1", Names(change.Signals[0].Values.Get(Interrupted)));   // ada does not see b1
        Assert.AreEqual(t.Time.Now, change.Signals[0].Values.Get(At));
    }

    [TestMethod]
    public async Task A_signal_is_not_for_everyone_who_sees_the_node()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "A", "mover", "mia", ["A"], Ptz.Name));
        var mia = t.Follow("mia");
        Assert.IsTrue(mia.Next()!.Facts.Any(f => f.Node == Id("ra")));
        await t.Do(null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now)));
        Assert.IsNull(mia.Next());
    }

    [TestMethod]
    public async Task The_server_follows_the_whole_world_secrets_included()
    {
        var t = await StartAsync();
        var service = t.Engine.Follow(null);
        var first = service.Next()!;
        Assert.AreEqual("\"device\"", first.Facts.Single(f => f.Node == Id("ra") && f.Property == Password.Name).Json);
        Assert.IsTrue(first.Facts.Any(f => f.Node == Id("max")) && first.Facts.Any(f => f.Node == Id("b1")));
        await t.Do("tom", s => s.Set(Id("ra"), Username, "root"));
        Assert.IsTrue(service.Next()!.Facts is [{ Property: "Cctv.Username", Json: "\"root\"" }]);
        await t.Do("tom", s => s.Set(Id("ra"), Host, "h"));
        Assert.IsTrue(service.Next()!.Facts is [{ Property: "Cctv.Host", Json: "\"h\"" }]);
        await t.Do("tom", s => s.Set(Id("ra"), Password, new Secret("other")));
        Assert.IsTrue(service.Next()!.Facts is [{ Property: "Cctv.Password", Json: "\"other\"" }]);
    }

    [TestMethod]
    public async Task Of_a_secret_an_account_is_sent_only_that_it_is_set()
    {
        var t = await StartAsync();
        var follower = t.Follow("tom");
        Assert.AreEqual("true", follower.Next()!.Facts.Single(f => f.Node == Id("ra") && f.Property == Password.Name).Json);
        await t.Do("tom", s => s.Set(Id("ra"), Password, new Secret("other")));
        Assert.IsNull(follower.Next());
        await t.Do("tom", s => s.Clear(Id("ra"), Password));
        Assert.IsTrue(follower.Next()!.Facts is [{ Property: "Cctv.Password", Json: null }]);
    }

    [TestMethod]
    public async Task A_follower_is_sent_the_whole_view_every_node_that_the_account_sees_with_all_that_it_reads()
    {
        var compared = 0;
        for (var seed = 0; seed < 20; seed++)
        {
            var random = new Random(900 + seed);
            var t = await StartAsync();
            for (var i = 0; i < 40; i++)
                await Randomly.Try(t.Engine, null, s => Randomly.Writes(random, t.Engine.Read(), s));
            var (server, world) = (t.Engine.Read(), t.Engine.Read().World);
            foreach (var account in Randomly.Accounts(server).Where(a => t.Engine.TryLook(a, out _, out _)).Select(a => (Uuid?)a).Append(null))
            {
                // as the core says, without the follower's walk: every node there is, as the view finds it
                var view = t.Engine.Read(account);
                var expected = world.Nodes.Select(n => view.Find(n.Key)).OfType<Node>().SelectMany(n => n.Facts()).Select(Randomly.Text).ToList();
                var change = t.Engine.Follow(account).Next()!;
                var sent = change.Facts.Select(Randomly.Text).ToList();
                CollectionAssert.AreEquivalent(expected, sent, $"seed {seed}, {Randomly.Who(account)}");

                // a copy that applies it gives back the same facts, Nodi.May included
                var copy = t.NewCopy();
                copy.Apply(change);
                var held = copy.Read();
                CollectionAssert.AreEquivalent(sent, held.World.Nodes.Select(n => held.Get(n.Key)).SelectMany(n => n.Facts()).Select(Randomly.Text).ToList(), $"seed {seed}, {Randomly.Who(account)}: the copy");
                compared++;
            }
        }
        Assert.IsGreaterThan(100, compared);
    }

    [TestMethod]
    public async Task A_follower_that_is_far_behind_still_gets_the_exact_difference_and_is_told_that_it_has_missed_signals()
    {
        var t = await StartAsync(logLength: 3);
        var (follower, copy) = (t.Follow("olga"), t.NewCopy());
        Apply(copy, follower.Next());
        await t.Do(null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now)));
        for (var i = 0; i < 5; i++)
            await t.Do(null, s => s.Set(Id("a1"), Core.Name, $"{i}"));
        var change = follower.Next()!;
        Apply(copy, change);
        Assert.IsTrue(change is { SignalsLost: true, Signals.Count: 0 });
        Assert.AreEqual("4", copy.Read().Get(Id("a1")).Get(Core.Name));
        Assert.AreEqual(t.Engine.Sequence, copy.Sequence);
    }

    [TestMethod]
    public async Task What_comes_into_the_view_is_sent_in_the_next_message()
    {
        var t = await StartAsync();
        var follower = t.Follow("gus");
        follower.Next();
        await t.Do("tom", s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h"), Id("r2")));
        Assert.IsNull(follower.Next());   // gus sees one channel, and the path to it
        await t.Do(null, s => { s.Create(Channel, Id("r2"), v => v.Set(Core.Name, "x"), Id("c")); s.Put(Id("guard"), Core.Nodes, Id("c")); });
        Assert.AreEqual("c r2", Sorted(follower.Next()!.Facts.Select(f => f.Node).Distinct()));
    }

    [TestMethod]
    public async Task A_client_reads_its_copy_like_the_server_reads_its_view()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("ga"), Channels, Id("b1")));
        var copy = Apply(t.NewCopy(), t.Follow("tom").Next());
        var (mine, view) = (copy.Read(), t.Read("tom"));
        Assert.AreEqual(view.Get(Id("ga")).Get(Core.Name), mine.Get(Id("ga")).Get(Core.Name));
        Assert.AreEqual("a2 a1 b1", Names(mine.Get(Id("ga")).Get(Channels)));
        Assert.AreEqual(Names(view.Get(Id("ra")).Children), Names(mine.Get(Id("ra")).Children));
        Assert.AreEqual("ra", Names(mine.Where(Host, "10.0.0.A")));
        Assert.AreEqual(Secret.Withheld, mine.Get(Id("ra")).Get(Password));
        CollectionAssert.AreEquivalent(view.Get(Id("A")).May.ToList(), mine.Get(Id("A")).May.ToList());
        Assert.AreEqual("A", Names([mine.Get(Id("ra")).Parent!]));
        Assert.IsNull(mine.Find(Id("max")));
    }

    [TestMethod]
    public async Task Messages_come_as_soon_as_something_is_different_and_not_before()
    {
        var t = await StartAsync();
        using var stop = new CancellationTokenSource(Machine.More(TimeSpan.FromSeconds(30)));
        var follower = t.Follow("olga");
        await using var messages = follower.ReadAllAsync(stop.Token).GetAsyncEnumerator();
        Assert.IsTrue(await messages.MoveNextAsync());
        var next = messages.MoveNextAsync().AsTask();
        await t.Do(null, s => s.Set(Id("rb"), Host, "hidden"));
        await Task.Delay(50);
        Assert.IsFalse(next.IsCompleted);
        await t.Do(null, s => s.Set(Id("a1"), Core.Name, "seen"));
        Assert.IsTrue(await next);
        Assert.IsTrue(messages.Current.Facts is [{ Json: "\"seen\"" }]);

        next = messages.MoveNextAsync().AsTask();
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => next);
    }
}
