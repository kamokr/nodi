using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A follower is sent the difference between what it has and what there is now (D1, D2).</summary>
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
        var (follower, copy) = (t.Follow("gus"), new Copy(t.Engine.Schema));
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
        Assert.AreEqual("gb:Cctv.Channels guard:Strom.Nodes", string.Join(" ", change.Facts.Select(f => $"{NameOf(f.Node)}:{f.Property}").Order(StringComparer.Ordinal)));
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
        var (follower, copy) = (t.Follow("olga"), new Copy(t.Engine.Schema));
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
        var (olga, tom) = (t.Follow("olga"), t.Follow("tom", "B"));
        olga.Next();
        tom.Next();
        await t.Do(null, s => { s.Send(Id("a1"), Motion, v => v.Set(At, t.Time.Now).Put(SeenBy, Id("a1")).Put(SeenBy, Id("b1"))); s.Set(Id("a1"), State, RecorderState.Online); });
        var change = olga.Next()!;
        Assert.HasCount(1, change.Signals);
        Assert.HasCount(1, change.Facts);
        Assert.IsNull(tom.Next());
        Assert.AreEqual("a1", Names(change.Signals[0].Values.Get(SeenBy)));   // olga does not see b1
        Assert.AreEqual(t.Time.Now, change.Signals[0].Values.Get(At));
    }

    [TestMethod]
    public async Task A_signal_is_not_for_everyone_who_sees_the_node()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "A", "mover", "mia", ["A"], Ptz.Name));
        var mia = t.Follow("mia");
        Assert.IsTrue(mia.Next()!.Facts.Any(f => f.Node == Id("a1")));
        await t.Do(null, s => s.Send(Id("a1"), Motion, v => v.Set(At, t.Time.Now)));
        Assert.IsNull(mia.Next());
    }

    [TestMethod]
    public async Task The_server_follows_everything_secrets_included()
    {
        var t = await StartAsync();
        var drivers = t.Engine.Follow(null, new Part(Id("A")) { Properties = [Host, Password] });
        Assert.AreEqual("\"device\"", drivers.Next()!.Facts.Single(f => f.Node == Id("ra") && f.Property == Password.Name).Json);
        await t.Do("tom", s => s.Set(Id("ra"), Username, "root"));
        Assert.IsNull(drivers.Next());
        await t.Do("tom", s => s.Set(Id("ra"), Host, "h"));
        Assert.IsTrue(drivers.Next()!.Facts is [{ Property: "Cctv.Host", Json: "\"h\"" }]);
        await t.Do("tom", s => s.Set(Id("ra"), Password, new Secret("other")));
        Assert.IsTrue(drivers.Next()!.Facts is [{ Property: "Cctv.Password", Json: "\"other\"" }]);
    }

    [TestMethod]
    public async Task Of_a_secret_an_account_is_sent_only_that_it_is_set()
    {
        var t = await StartAsync();
        var follower = t.Follow("tom", "A");
        Assert.AreEqual("true", follower.Next()!.Facts.Single(f => f.Node == Id("ra") && f.Property == Password.Name).Json);
        await t.Do("tom", s => s.Set(Id("ra"), Password, new Secret("other")));
        Assert.IsNull(follower.Next());
        await t.Do("tom", s => s.Clear(Id("ra"), Password));
        Assert.IsTrue(follower.Next()!.Facts is [{ Property: "Cctv.Password", Json: null }]);
    }

    [TestMethod]
    public async Task A_follower_of_some_properties_so_deep()
    {
        var t = await StartAsync();
        var tree = t.Engine.Follow(Id("boss"), new Part(Core.RootId) { Depth = 2, Properties = [Core.Name] });
        var first = tree.Next()!;
        Assert.IsTrue(first.Facts.Any(f => f.Node == Id("A") && f.Property == Core.Name.Name));
        Assert.IsFalse(first.Facts.Any(f => f.Node == Id("ra") || f.Property == Retention.Name));
        await t.Do(null, s => { s.Set(Id("ra"), Host, "h"); s.Set(Id("A"), Retention, 5); });
        Assert.IsNull(tree.Next());
    }

    [TestMethod]
    public async Task A_node_that_parts_cover_is_sent_once_with_the_properties_that_they_list()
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
                Part[] parts = [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => new Part(Randomly.Pick(random, Randomly.Nodes(server)))
                {
                    Depth = random.Next(4),
                    Properties = random.Next(4) switch { 0 => null, 1 => [Core.Name], 2 => [], _ => [Host, Channels, Core.Name] },
                })];
                var all = t.Engine.Follow(account, new Part(Core.RootId)).Next()!.Facts;
                var sent = t.Engine.Follow(account, parts).Next()!.Facts;
                CollectionAssert.AreEquivalent(all.Where(Covered).Select(Randomly.Text).ToList(), sent.Select(Randomly.Text).ToList(), $"seed {seed}, {Randomly.Who(account)}: {string.Join("; ", parts.Select(p => p.ToString()))}");
                compared++;

                // as the core says, without the follower's index
                bool Covered(Fact fact)
                {
                    var (covered, all, listed) = (false, false, new HashSet<string>());
                    var at = fact.Node;
                    for (var level = 0; !at.IsEmpty; level++, at = world.Find(at)?.Parent ?? default)
                    {
                        foreach (var part in parts.Where(p => p.Node == at && p.Depth >= level))
                        {
                            covered = true;
                            all |= part.Properties is null;
                            listed.UnionWith(part.Properties?.Select(p => p.Name) ?? []);
                        }
                    }
                    return covered && (fact.Property is "Strom.Type" or "Strom.Parent" or "Strom.May" || all || listed.Contains(fact.Property));
                }
            }
        }
        Assert.IsGreaterThan(100, compared);
    }

    [TestMethod]
    public void A_part_reaches_from_none_to_all_levels_under_its_node()
    {
        Assert.AreEqual(0, new Part(Core.RootId) { Depth = 0 }.Depth);
        Assert.AreEqual(Bounds.Depth, new Part(Core.RootId).Depth);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new Part(Core.RootId) { Depth = -1 });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new Part(Core.RootId) { Depth = Bounds.Depth + 1 });
    }

    [TestMethod]
    public async Task What_is_followed_can_change_and_the_next_message_is_the_difference_then_too()
    {
        var t = await StartAsync();
        var (follower, copy) = (t.Engine.Follow(Id("boss"), new Part(Id("A")) { Depth = 1 }), new Copy(t.Engine.Schema));
        Apply(copy, follower.Next());
        Assert.IsTrue(copy.Read().Find(Id("ra")) is not null && copy.Read().Find(Id("a1")) is null);
        follower.What = [new Part(Id("A")) { Depth = 1 }, new Part(Id("ra")) { Depth = 1 }];   // opens ra
        var opened = follower.Next()!;
        Apply(copy, opened);
        Assert.AreEqual("a1 a2", Sorted(opened.Facts.Select(f => f.Node).Distinct()));   // and nothing again
        follower.What = [new Part(Id("ra")) { Depth = 1 }];
        Apply(copy, follower.Next());
        Assert.IsTrue(copy.Read().Find(Id("A")) is null && copy.Read().Find(Id("ra")) is not null && copy.Read().Find(Id("a1")) is not null);
    }

    [TestMethod]
    public async Task A_follower_that_is_far_behind_still_gets_the_exact_difference_and_is_told_that_it_has_missed_signals()
    {
        var t = await StartAsync(logLength: 3);
        var (follower, copy) = (t.Follow("olga"), new Copy(t.Engine.Schema));
        Apply(copy, follower.Next());
        await t.Do(null, s => s.Send(Id("a1"), Motion, v => v.Set(At, t.Time.Now)));
        for (var i = 0; i < 5; i++)
            await t.Do(null, s => s.Set(Id("a1"), Core.Name, $"{i}"));
        var change = follower.Next()!;
        Apply(copy, change);
        Assert.IsTrue(change is { SignalsLost: true, Signals.Count: 0 });
        Assert.AreEqual("4", copy.Read().Get(Id("a1")).Get(Core.Name));
        Assert.AreEqual(t.Engine.Sequence, copy.Sequence);
    }

    [TestMethod]
    public async Task Following_what_is_not_there_is_no_mistake_and_it_is_sent_when_it_is_there()
    {
        var t = await StartAsync();
        var follower = t.Follow("gus", "r2");
        Assert.IsTrue(follower.Next() is { Facts.Count: 0, Gone.Count: 0 });
        await t.Do("tom", s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h"), Id("r2")));
        Assert.IsNull(follower.Next());   // gus sees one channel, and the way to it
        await t.Do(null, s => { s.Create(Channel, Id("r2"), v => v.Set(Core.Name, "x"), Id("c")); s.Put(Id("guard"), Core.Nodes, Id("c")); });
        Assert.AreEqual("c r2", Sorted(follower.Next()!.Facts.Select(f => f.Node).Distinct()));
    }

    [TestMethod]
    public async Task A_client_reads_its_copy_like_the_server_reads_its_view()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("ga"), Channels, Id("b1")));
        var copy = Apply(new Copy(t.Engine.Schema), t.Follow("tom").Next());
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
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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
        follower.What = [new Part(Id("ra"))];
        Assert.IsTrue(await next);
        Assert.AreEqual("root", Names(messages.Current.Gone));   // with all under it, and ra comes anew

        next = messages.MoveNextAsync().AsTask();
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => next);
    }
}
