using static Strom.Tests.Cctv;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The laws themselves, against random commits: the table "Testing the laws" of doc/strom_core_reference.md.</summary>
[TestClass]
public sealed class LawTests
{
    private static readonly string[] Places = ["root", "north", "A", "B", "ra", "ga", "olga"];
    private static readonly string[] Recorders = ["ra", "rb"];
    private static readonly NodeAction[] Actions = [GetDeviceInfo, Export, Move, Identify];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task A_copy_is_always_the_view_however_seldom_it_is_sent_the_difference_and_a_cleanup_changes_no_view_and_no_rule()
    {
        var (accepted, compared, cleaned) = (0, 0, 0);
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            var t = await StartAsync(logLength: seed % 2 == 0 ? 100_000 : 4);
            var part = new Following(Id("A"), Id("ra"), Id("b1"), Id("gus")) { Depth = 1, Properties = [Core.Name, Channels, State] };
            var clients = new (string? Account, Following What)[]
                {
                    ("boss", new(Core.RootId)), ("olga", new(Core.RootId)), ("max", new(Core.RootId)), ("ada", new(Id("A"))), ("gus", new(Core.RootId)), ("tom", new(Id("north"))),
                    ("tom", new(Id("B"))), (null, new(Core.RootId)), ("boss", part), ("gus", part), ("tom", new(Core.RootId) { Depth = 3 }),
                }
                .Select(c => (Account: c.Account is null ? (Uuid?)null : Id(c.Account), c.What))
                .Select(c => (c.Account, Follower: t.Engine.Follow(c.Account, c.What), Copy: new Copy(t.Engine.Schema)))
                .ToList();
            HashSet<string>[] Seen() => [.. clients.Select(c => Fresh(t.Engine, c.Account, c.Follower.What))];

            for (var i = 0; i < 400; i++)
            {
                t.Time.Now += TimeSpan.FromHours(random.Next(48));
                accepted += await Try(t.Engine, null, s => Writes(random, t.Engine.Read(), s)) ? 1 : 0;
                if (random.Next(25) == 0)
                {
                    var (seen, broken) = (Seen(), Broken(t.Engine));
                    cleaned += await t.Engine.CleanUpAsync();
                    foreach (var (now, then) in Seen().Zip(seen))
                        Assert.IsTrue(now.SetEquals(then), $"seed {seed}, commit {i}: a cleanup changed a view. {Difference(now, then)}");
                    Assert.IsTrue(Same(broken, Broken(t.Engine)), $"seed {seed}, commit {i}: a cleanup changed what is broken");
                }
                foreach (var (account, follower, copy) in clients.Where(_ => random.Next(6) == 0))
                {
                    if (random.Next(8) == 0)
                    {
                        var tops = Enumerable.Range(0, random.Next(1, 4)).Select(_ => Pick(random, Tops(t.Engine.Read(), random))).ToArray();
                        follower.What = new Following(tops) { Depth = random.Next(5) is var depth and < 4 ? depth : Bounds.Depth, Properties = random.Next(3) == 0 ? [Core.Name, Channels] : null };
                    }
                    if (follower.Next() is { } change)
                        copy.Apply(change);
                    var (mine, fresh) = (Facts(copy), Fresh(t.Engine, account, follower.What));
                    Assert.IsTrue(mine.SetEquals(fresh), $"seed {seed}, commit {i}: the copy of {Who(account)} is not the view. {Difference(mine, fresh)}");
                    compared++;
                }
            }
        }
        TestContext.WriteLine($"{accepted} commits accepted, {compared} copies compared, {cleaned} nodes taken out by cleanups");
        Assert.IsGreaterThan(4000, accepted);
        Assert.IsGreaterThan(100, cleaned);

        static List<Uuid> Tops(Reader server, Random random) => [.. server.World.Having(EveryNode.Parent, Id(Pick(random, Places))), Id("A"), Core.RootId];
    }

    [TestMethod]
    public async Task A_client_reads_its_copy_like_the_server_reads_its_view()
    {
        var (compared, searched) = (0, 0);
        for (var seed = 0; seed < 30; seed++)
        {
            var random = new Random(500 + seed);
            var t = await StartAsync();
            for (var i = 0; i < 80; i++)
                await Try(t.Engine, null, s => Writes(random, t.Engine.Read(), s));
            var server = t.Engine.Read();
            foreach (var account in Accounts(server).Where(a => t.Engine.TryLook(a, out _, out _)))
            {
                var (view, copy) = (t.Engine.Read(account), new Copy(t.Engine.Schema));
                copy.Apply(t.Engine.Follow(account, new Following(Core.RootId)).Next()!);
                var mine = copy.Read();
                foreach (var id in Nodes(server))
                {
                    Assert.AreEqual(Told(view, id), Told(mine, id), $"seed {seed}: {NameOf(account)} reads {NameOf(id)}");
                    compared++;
                }
                foreach (var (property, key) in Searches(server.World))
                {
                    Assert.AreEqual(Names(view.Found(property, key).Select(n => n.Id)), Names(mine.Found(property, key).Select(n => n.Id)), $"seed {seed}: {NameOf(account)} finds by {property} = {key}");
                    searched++;
                }
            }
        }
        TestContext.WriteLine($"{compared} nodes compared, {searched} searches");

        static string Told(Reader reader, Uuid id) => reader.Find(id) is not { } node ? "nothing" :
            $"{node.Type.Name} under {(node.Parent is { } parent ? NameOf(parent.Id) : "nothing")}, with {Names(node.Children.Select(c => c.Id))}; may {string.Join(" ", node.May.Select(p => p.Name).Order())}; "
            + string.Join(", ", node.Members.Properties.Select(p => $"{p.Name}=" + (p.HasElements
                ? string.Join(" ", reader.ElementsOf(node, p).Select(e => $"{e.Key}:{e.Value.ToJson()}"))
                : reader.HeldIn(node, p)?.ToJson())));
    }

    [TestMethod]
    public async Task No_commit_makes_a_rule_or_a_limit_more_broken_also_where_the_data_broke_them_before()
    {
        var (accepted, byRules) = (0, 0);
        for (var seed = 0; seed < 30; seed++)
        {
            var random = new Random(1000 + seed);
            var t = seed % 2 == 0 ? await StartAsync() : await BreakingRulesAsync();
            var before = Broken(t.Engine);
            for (var i = 0; i < 200; i++)
            {
                if (await Commit(t.Engine, null, s => Writes(random, t.Engine.Read(), s)) is { } refused)
                {
                    byRules += refused.Problems.Any(p => p.Text.StartsWith("Not so any more")) ? 1 : 0;
                    continue;
                }
                accepted++;
                var now = Broken(t.Engine);
                foreach (var (what, broken) in now)
                    Assert.IsLessThanOrEqualTo(before.GetValueOrDefault(what), broken, $"seed {seed}, commit {i}: {what} is broken {broken} times, and was {before.GetValueOrDefault(what)} times");
                before = now;
            }
            Assert.IsEmpty(t.Faults);
        }
        TestContext.WriteLine($"{accepted} commits accepted, {byRules} refused by rules");
        Assert.IsGreaterThan(50, byRules);
    }

    /// <summary>The sample, after a server that had neither the rules nor the limits has written what breaks them.</summary>
    private static async Task<TestServer> BreakingRulesAsync()
    {
        var t = await StartAsync();
        Fact[] Like(string node, string other, params string[] properties)
            => [.. t.Store.Facts.Where(f => f.Node == Id(node) && properties.Contains(f.Property)).Select(f => f with { Node = Id(other) })];
        await t.Store.SaveAsync(new StoredCommit(t.Engine.Sequence + 1, t.Time.Now, null, false, null,
        [
            .. Like("ra", "r2", EveryNode.Type, EveryNode.Parent, Host.Name, Port.Name),       // the host and port of ra
            .. Like("olga", "olga2", EveryNode.Type, EveryNode.Parent, Core.Login.Name),     // the login of olga, and no name
            new(Id("rb"), Port.Name, null, "0"),
            new(Id("b1"), Core.Name.Name, null, null),
        ], [], [], new HashSet<string>()));
        var broken = await t.RestartAsync();
        Assert.AreEqual("b1 Strom.Required Strom.Name, olga Strom.OwnLogin, olga2 Strom.OwnLogin, olga2 Strom.Required Strom.Name, r2 Cctv.OwnHost, ra Cctv.OwnHost, rb Strom.Min Cctv.Port",
            string.Join(", ", Broken(broken.Engine).Keys.Order(StringComparer.Ordinal)));
        return broken;
    }

    [TestMethod]
    public async Task Someone_who_takes_over_every_account_they_can_never_can_do_more_than_the_first_could()
    {
        var (taken, accepted, attackers) = (0, 0, 0);
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(2000 + seed);
            var t = await StartAsync();
            for (var i = 0; i < 30; i++)
                await Try(t.Engine, null, s => Writes(random, t.Engine.Read(), s));   // somebody's server, with whatever roles
            var start = Pick(random, Accounts(t.Engine.Read()).Where(a => a != Id("boss")));
            if (!t.Engine.TryLook(start, out _, out _))
                continue;   // disabled or deleted
            attackers++;
            var had = new Access(t.Engine.Read(), start, ever: true);
            List<Uuid> controlled = [start];
            for (var i = 0; i < 150; i++)
            {
                if (random.Next(10) == 0)
                    await Try(t.Engine, null, s => s.Restore(Pick(random, Deleted(t.Engine.Read()))));   // an administrator undoes a delete
                var actor = Pick(random, controlled);
                if (random.Next(4) == 0)
                {
                    var victim = Pick(random, Accounts(t.Engine.Read()));
                    if (await Try(t.Engine, actor, s => s.Set(victim, Core.Password, new Secret($"{i}"))) && !controlled.Contains(victim))
                    {
                        controlled.Add(victim);
                        taken++;
                    }
                }
                else if (await Try(t.Engine, actor, s => Writes(random, t.Engine.Read(), s)))
                {
                    accepted++;
                }

                var server = t.Engine.Read();
                foreach (var account in controlled)
                    Assert.IsTrue(had.HoldsAllOf(server, account), $"seed {seed}, step {i}: {NameOf(start)} got more through {NameOf(account)}");
            }
        }
        TestContext.WriteLine($"{attackers} attackers, {taken} accounts taken over, {accepted} other commits of attackers accepted");
        Assert.IsGreaterThan(20, taken);
        Assert.IsGreaterThan(1000, accepted);
    }

    [TestMethod]
    public async Task Scopes_that_overlap_have_the_result_of_the_same_work_done_one_after_another()
    {
        var (committed, conflicts, refused) = (0, 0, 0);
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(3000 + seed);
            var (t, serial) = (await StartAsync(), await StartAsync());
            List<(Scope Scope, Uuid? Account, Action<Scope> Work)> open = [];
            for (var i = 0; i < 120; i++)
            {
                if (open.Count < 5 && random.Next(2) == 0)
                {
                    var (name, work) = Work(random);
                    var account = name is null ? (Uuid?)null : Id(name);
                    try
                    {
                        var scope = t.Engine.Begin(account);
                        work(scope);
                        open.Add((scope, account, work));
                    }
                    catch (Refused)
                    {
                        // it could not do its work
                    }
                }
                else if (open.Count > 0)
                {
                    var at = random.Next(open.Count);
                    var (scope, account, work) = open[at];
                    open.RemoveAt(at);
                    var outcome = Outcome(await Committed(scope));
                    if (outcome == "Conflict")
                    {
                        conflicts++;
                        continue;
                    }
                    (committed, refused) = outcome == "done" ? (committed + 1, refused) : (committed, refused + 1);
                    Assert.AreEqual(outcome, Outcome(await Commit(serial.Engine, account, work)), $"seed {seed}, step {i}");
                    var (concurrent, alone) = (Fresh(t.Engine, null, new(Core.RootId)), Fresh(serial.Engine, null, new(Core.RootId)));
                    Assert.IsTrue(concurrent.SetEquals(alone), $"seed {seed}, step {i}: not serializable. {Difference(concurrent, alone)}");
                }
            }
        }
        TestContext.WriteLine($"{committed} committed, {refused} refused but for conflicts, {conflicts} conflicts");
        Assert.IsGreaterThan(1000, conflicts);
        Assert.IsGreaterThan(5000, committed);

        static string Outcome(Refused? refused) => refused is null ? "done" : refused.Why == Why.Conflict ? "Conflict" : $"{refused.Why}: {string.Join(" ", refused.Problems.Select(p => p.Name))}";

        static async Task<Refused?> Committed(Scope scope)
        {
            try
            {
                await scope.CommitAsync();
                return null;
            }
            catch (Refused refused)
            {
                return refused;
            }
        }
    }

    /// <summary>Work that reads what others write: values, searches, children, and what an account sees. Whatever it picks, it picks now.</summary>
    private static (string? Account, Action<Scope> Work) Work(Random random)
    {
        var (from, to, id) = (Id(Pick(random, Recorders)), Id(Pick(random, Recorders)), Id($"w{random.Next()}"));
        return random.Next(13) switch
        {
            0 => (null, s => s.Set(to, Port, s.Get(from).Get(Port) * 3 % 1009 + 1)),
            1 => (null, s => s.Set(to, Core.Name, $"{s.Get(from).Get(Core.Name)}+")),
            2 => (null, s => s.Set(to, Host, s.Where(Host, "h").Count() % 2 == 0 ? "h" : "k")),
            3 => (null, s => s.Set(to, Port, 1 + s.Get(to).Children.Count())),
            4 => (null, s => s.Create(Channel, from, v => v.Set(Core.Name, "c"), id)),
            5 => (null, s => s.Create(Recorder, s.Get(from).Parent!.Id, v => v.Set(Host, "h").Set(Port, 2), id)),
            6 => (null, s =>
            {
                if (s.Where(Host, "h").FirstOrDefault(n => n.Id != Id("ra") && n.Id != Id("rb")) is { } found)
                    s.Delete(found.Id);
            }),
            7 => (null, s =>
            {
                s.Remove(Id("technician"), Core.Nodes, Id("north"));
                s.Put(Id("technician"), Core.Nodes, Id("A"));
            }),
            8 => (null, s =>
            {
                s.Remove(Id("technician"), Core.Nodes, Id("A"));
                s.Put(Id("technician"), Core.Nodes, Id("north"));
            }),
            9 => ("tom", s => s.Set(to, Port, 1 + s.OfType(Recorder).Count())),           // what tom sees depends on his role
            10 => ("tom", s => s.Set(to, Host, $"t{s.OfType(Channel).Count()}")),
            11 => ("max", s =>
            {
                if (s.Get(Id("olga")).Get(Core.Roles).Contains(Id("manager")))
                    s.Remove(Id("olga"), Core.Roles, Id("manager"));
                else
                    s.Put(Id("olga"), Core.Roles, Id("manager"));
            }),
            _ => ("olga", s =>                                                              // what olga sees depends on her roles
            {
                var accounts = s.OfType(Core.Account).Count();
                s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, $"{accounts} accounts"), id);
            }),
        };
    }

    [TestMethod]
    public async Task Nothing_an_account_tries_tells_apart_two_worlds_that_differ_only_in_what_it_does_not_see()
    {
        var (pairs, differing, searches, tries, accepted, byRule, byRestore) = (0, 0, 0, 0, 0, 0, 0);
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(4000 + seed);
            var t = await StartAsync();
            for (var i = 0; i < 30; i++)
                await Try(t.Engine, null, s => Writes(random, t.Engine.Read(), s));
            var account = Pick(random, Accounts(t.Engine.Read()));
            if (!t.Engine.TryLook(account, out _, out _))
                continue;   // disabled or deleted
            var (one, other) = (await t.RestartAsync(), await t.RestartAsync());
            HashSet<string> Seen(TestServer server) => Fresh(server.Engine, account, new Following(Core.RootId));

            // the other one changes where the account does not see it
            for (var i = 0; i < 12; i++)
            {
                var next = await other.RestartAsync();
                if (await Try(next.Engine, null, s => Writes(random, next.Engine.Read(), s)) && Seen(next).SetEquals(Seen(one)))
                    other = next;
            }
            Assert.IsTrue(Seen(one).SetEquals(Seen(other)), $"seed {seed}: they do not look the same");
            pairs++;
            differing += Fresh(one.Engine, null, new(Core.RootId)).SetEquals(Fresh(other.Engine, null, new(Core.RootId))) ? 0 : 1;

            foreach (var (property, key) in Searches(one.Engine.Read().World).Union(Searches(other.Engine.Read().World)))
            {
                searches++;
                Assert.AreEqual(Found(one), Found(other), $"seed {seed}: {NameOf(account)} finds by {property} = {key}");
                string Found(TestServer server) => Names(server.Engine.Read(account).Found(property, key).Select(n => n.Id));
            }

            for (var i = 0; i < 60; i++)
            {
                tries++;
                var (choice, from, restores) = (random.Next(), (random.Next(2) == 0 ? one : other).Engine.Read(), false);
                var (a, b) = (await Outcome(one), await Outcome(other));
                var same = Seen(one).SetEquals(Seen(other));
                if (restores && (a != b || !same))
                {
                    byRestore++;   // what was deleted is not seen, so what a restore brings back may differ
                    break;
                }
                if (a != b)
                {
                    // rules, and whether one can do more, look at everything: their authors decide what a refusal tells
                    Assert.IsTrue(new[] { a, b }.Any(o => o.Contains("Not so any more") || o.Contains("Strom.InTheWay") || o.Contains("Strom.DoesMore")), $"seed {seed}: {NameOf(account)} gets '{a}' or '{b}'");
                    byRule++;
                    break;
                }
                accepted += a.StartsWith("done") ? 1 : 0;
                Assert.IsTrue(same, $"seed {seed}: after the same ({a}), {NameOf(account)} sees different things. {Difference(Seen(one), Seen(other))}");

                // the same try in both: what it names is picked from one of the worlds, seen or not
                async Task<string> Outcome(TestServer server)
                {
                    var r = new Random(choice);
                    try
                    {
                        if (r.Next(3) > 0)
                        {
                            var s = server.Engine.Begin(account);
                            Writes(r, from, s);
                            restores |= s.Writes.Any(w => w.Key.Property == EveryNode.Deleted && w.Value is null && server.Engine.Read().World.Find(w.Key.Node) is { IsDeleted: true });
                            await s.CommitAsync();
                            return "done";
                        }
                        var all = Nodes(from);
                        var (node, action, first, second) = (Pick(r, all), Pick(r, Actions), Pick(r, all), Pick(r, all));
                        var answer = await server.Engine.InvokeAsync(account, node, action, action == Export ? v => v.Put(Exported, first).Put(Exported, second) : null);
                        return $"done: {(action == Export ? $"{answer.Results.Get(Count)}" : action == Move ? answer.Results.Get(Moved) : answer.Results.Get(Firmware))}";
                    }
                    catch (Refused refused)
                    {
                        return $"{refused.Why}: {string.Join(" ", refused.Problems.Select(p => $"{p.Name} {p.Text}"))}";
                    }
                }
            }
        }
        TestContext.WriteLine($"{pairs} pairs of worlds, {differing} of which differ; {searches} searches, {tries} tries ({accepted} accepted); {byRule} told apart by a rule or A3, {byRestore} by what a restore brought back");
        Assert.IsGreaterThan(50, differing);
        Assert.IsGreaterThan(500, accepted);
    }

    [TestMethod]
    public void There_is_always_a_rank_between_two_others()
    {
        var random = new Random(1);
        List<string> ranks = [];
        for (var i = 0; i < 3000; i++)
        {
            var at = i % 3 == 0 ? 0 : random.Next(ranks.Count + 1);
            ranks.Insert(at, Rank.For(Id($"e{i}"), at > 0 ? ranks[at - 1] : null, at < ranks.Count ? ranks[at] : null));
        }
        Assert.IsTrue(ranks.Zip(ranks.Skip(1)).All(p => string.CompareOrdinal(p.First, p.Second) < 0));
        Assert.IsTrue(ranks.All(r => r[^1] != '0'));
        TestContext.WriteLine($"the longest rank has {ranks.Max(r => r.Length)} characters");
    }

    [TestMethod]
    public async Task Nodes_put_at_random_places_of_a_list_stay_in_that_order()
    {
        var (t, random) = (await StartAsync(), new Random(2));
        var channels = Enumerable.Range(0, 100).Select(i => Id($"c{i}")).ToList();
        await t.Do(null, s => channels.ForEach(c => s.Create(Channel, Id("ra"), v => v.Set(Core.Name, NameOf(c)), c)));
        List<Uuid> expected = [.. t.Read().Get(Id("ga")).Get(Channels)];
        for (var i = 0; i < 1000; i++)
        {
            var target = Pick(random, channels);
            if (random.Next(8) == 0)
            {
                await t.Do(null, s => s.Remove(Id("ga"), Channels, target));
                expected.Remove(target);
            }
            else
            {
                var (other, before) = (random.Next(5) > 0 ? Pick(random, expected.Where(e => e != target)) : (Uuid?)null, random.Next(2) == 0);
                await t.Do(null, s => s.Put(Id("ga"), Channels, target, before ? other : null, before ? null : other));
                expected.Remove(target);
                expected.Insert(other is { } o ? expected.IndexOf(o) + (before ? 0 : 1) : expected.Count, target);
            }
            CollectionAssert.AreEqual(expected, t.Read().Get(Id("ga")).Get(Channels).ToList(), $"step {i}");
        }
    }
}
