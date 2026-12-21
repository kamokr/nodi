using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The permission <c>Strom.Audit</c> (V2, V3): it reads everything on its nodes, and does nothing.</summary>
[TestClass]
public sealed class AuditorTests
{
    private static readonly Property<string> Internal = new("X.Internal") { Read = Permission.Nobody, Write = LiveView };
    private static readonly Module Extra = new("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = LiveView, Properties = [Internal] }] };

    [TestMethod]
    public async Task An_auditor_reads_everything_on_their_nodes_except_secrets_and_what_no_one_reads_and_does_nothing_there()
    {
        var t = await StartAsync(s => s.Load(Extra));
        await t.Do(null, s =>
        {
            AddAccount(s, "north", "auditor", "amy", ["A"], Core.Audit.Name);
            s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine").Put(Favourites, Id("a1")), Id("mine"));
            s.Create(Session, Id("A"), v => v.Set(Recorded, Id("ra")), Id("session"));
            s.Set(Id("a1"), Internal, "for the server");
        });
        var amy = t.Read("amy");
        Assert.AreEqual(("10.0.0.A", "admin", Id("ra")), (amy.Get(Id("ra")).Get(Host), amy.Get(Id("ra")).Get(Username), amy.Get(Id("session")).Get(Recorded)));
        Assert.AreEqual(Secret.Withheld, amy.Get(Id("ra")).Get(Password));
        Assert.AreEqual("a1", Names(amy.Get(Id("mine")).Get(Favourites)), "the personal nodes of others");
        Assert.AreEqual("a2 a1", Names(amy.Get(Id("ga")).Get(Channels)));
        Assert.AreEqual("admin", amy.Get(Id("admin")).Get(Core.Name), "a role");
        Assert.IsNull(amy.Get(Id("a1")).Get(Internal));
        Assert.AreEqual("for the server", t.Read().Get(Id("a1")).Get(Internal));
        Assert.AreEqual("ra", Names(amy.Where(Username, "admin")), "nothing of site B is found");
        Assert.IsFalse(new[] { "B", "rb", "b1", "tom", "boss" }.Any(n => t.Sees("amy", n)));
        foreach (var node in new[] { "A", "ra", "a1", "ga", "olga", "operator", "mine", "session" })
            CollectionAssert.AreEqual(new[] { Core.Audit }, amy.Get(Id(node)).May.ToList(), node);
        Assert.IsEmpty(amy.Get(Id("north")).May, "the way there");

        await t.Fails(Why.Forbidden, "amy", s => s.Set(Id("ra"), Host, "h"));
        await t.Fails(Why.Forbidden, "amy", s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "Mine")));
        await t.Fails(Why.Forbidden, "amy", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine")));
        await t.Fails(Why.Forbidden, "amy", s => s.Delete(Id("mine")));
        foreach (var action in new[] { Export, Identify, GetDeviceInfo })
            Assert.AreEqual(Why.Forbidden, (await Assert.ThrowsExactlyAsync<Refused>(() => t.Invoke("amy", "ra", action))).Why, action.Name);

        var (follower, admins) = (t.Follow("amy"), t.Follow("ada"));
        (_, _) = (follower.Next(), admins.Next());
        await t.Do(null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now)));
        Assert.HasCount(1, admins.Next()!.Signals);
        Assert.IsNull(follower.Next(), "no signal, although the auditor sees the node");
    }

    [TestMethod]
    public async Task The_log_is_refused_to_who_holds_it_nowhere_and_where_there_is_none()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "north", "auditor", "amy", ["a1"], Core.Audit.Name));
        foreach (var account in new[] { "olga", "max", "tom" })
            Assert.AreEqual("Strom.Forbidden", (await Fails(Why.Forbidden, () => t.Engine.ReadLogAsync(Id(account), new()))).Name, account);
        foreach (var account in new[] { "amy", "ada", "boss", null })   // the store of this test holds facts, and no log
            Assert.AreEqual("Strom.NoLog", (await Fails(Why.Invalid, () => t.Engine.ReadLogAsync(account is null ? null : Id(account), new()))).Name);
        foreach (var limit in new[] { 0, 1001 })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LogSearch { Limit = limit });
        await t.Do(null, s => s.Set(Id("amy"), Core.Enabled, false));
        Assert.AreEqual("Strom.Disabled", (await Fails(Why.Forbidden, () => t.Engine.ReadLogAsync(Id("amy"), new()))).Name);
    }

    [TestMethod]
    public async Task Only_who_holds_it_can_grant_it()
    {
        var t = await StartAsync();
        void Grant(Scope s) => AddRole(s, "A", "auditor", ["A"], Core.Audit.Name);
        await t.Fails(Why.Forbidden, "max", Grant);   // who manages access
        await t.Do("ada", Grant);
    }

    [TestMethod]
    public async Task In_random_worlds_an_auditor_reads_what_an_administrator_of_the_same_nodes_reads_and_writes_nothing()
    {
        for (var seed = 1; seed <= 6; seed++)
        {
            var (t, random, refused) = (await StartAsync(s => s.Load(Extra)), new Random(seed), 0);
            for (var step = 0; step < 40; step++)
            {
                for (var i = 0; i < 8; i++)
                    await Randomly.Try(t.Engine, null, s => Randomly.Writes(random, t.Read(), s));
                await t.Do(null, s =>   // the random writes may have taken them away
                {
                    foreach (var gone in new[] { "amy", "auditor" }.Where(t.Exists))
                        s.Delete(Id(gone));
                });
                await t.Do(null, s => AddAccount(s, "root", "auditor", "amy", []));
                var nodes = Enumerable.Range(0, random.Next(1, 4)).Select(_ => Randomly.Pick(random, Randomly.Nodes(t.Read()))).Distinct().ToList();
                await t.Do(null, s =>
                {
                    foreach (var node in nodes)
                        s.Put(Id("auditor"), Core.Nodes, node);
                    s.Put(Id("auditor"), Core.Permissions, "*", true);
                });
                var administrator = Reads();
                await t.Do(null, s =>
                {
                    s.Remove(Id("auditor"), Core.Permissions, "*");
                    s.Put(Id("auditor"), Core.Permissions, Core.Audit.Name, true);
                });
                var auditor = Reads();
                Assert.IsTrue(administrator.SetEquals(auditor), $"seed {seed}, {step}: {Randomly.Difference(administrator, auditor)}");

                for (var i = 0; i < 20; i++)
                {
                    var before = t.Engine.Read().World;
                    if (!await Randomly.Try(t.Engine, Id("amy"), s => Randomly.Writes(random, t.Read(), s)))
                    {
                        refused++;
                        continue;
                    }
                    var after = t.Engine.Read().World;
                    foreach (var (id, _) in after.Nodes.Where(n => before.Find(n.Key) != n.Value))
                        Assert.IsTrue(after.IsUnder(id, Id("amy")), $"seed {seed}, {step}: the auditor wrote {NameOf(id)}, which is not a node of their own");
                }
            }
            Assert.IsGreaterThan(50, refused, $"seed {seed}");

            // everything that they see, except what they may do, and the permissions of the role that is changed
            HashSet<string> Reads() => [.. t.Follow("amy").Next()!.Facts.Where(f => f.Json is not null && f.Property != "Strom.May" && (f.Node != Id("auditor") || f.Property != Core.Permissions.Name)).Select(Randomly.Text)];
        }
    }
}
