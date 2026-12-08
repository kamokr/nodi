using System.Collections.Concurrent;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>G5, G6 and G8: what a copy holds after each change message, which of several follows is followed, and when answers come.</summary>
[TestClass]
public sealed class FollowingTests
{
    private static readonly string[] Clients = ["boss", "olga", "tom", "gus", "ada", "max"];
    private static readonly string[] Tops = ["root", "north", "A", "B", "ra", "rb", "ga", "a1", "olga"];
    private static readonly string[] Roles = ["guard", "operator", "manager", "admin", "technician"];
    private static readonly string[] Permissions = [Cctv.LiveView.Name, Cctv.DeviceInfo.Name, Cctv.Management.Name, Core.ManageAccess.Name, Core.SeeAccess.Name];
    private static readonly Property[][] Lists = [[Core.Name], [Core.Name, Cctv.Host], [Cctv.Channels, Core.Nodes, Core.Permissions], [Cctv.Firmware, Core.Login], []];

    /// <summary>What a copy holds as G5 says: each node that the account sees and a part covers, with its type, its parent, what the account may do there, and those of its properties that the account reads and a covering part lists.</summary>
    internal static HashSet<string> Expected(Reader view, IReadOnlyList<Part> parts)
    {
        var (world, facts) = (view.World, new HashSet<string>());
        foreach (var (id, _) in world.Nodes)
        {
            if (view.Find(id) is not { } node)
                continue;
            var (covered, all, listed) = (false, false, new HashSet<string>());
            var at = id;
            for (var level = 0; !at.IsEmpty; level++, at = world.Find(at)?.Parent ?? default)
            {
                foreach (var part in parts.Where(p => p.Node == at && p.Depth >= level))
                {
                    covered = true;
                    all |= part.Properties is null;
                    listed.UnionWith(part.Properties?.Select(p => p.Name) ?? []);
                }
            }
            if (covered)
                facts.UnionWith(node.Facts().Where(f => f.Property is "Strom.Type" or "Strom.Parent" or "Strom.May" || all || listed.Contains(f.Property)).Select(Text));
        }
        return facts;
    }

    internal static IReadOnlyList<Part> RandomParts(Random random)
        => [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => new Part(Id(Pick(random, Tops)))
        {
            Depth = random.Next(5) == 0 ? 100 : random.Next(4),
            Properties = random.Next(3) == 0 ? null : Pick(random, Lists),
        })];

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task After_each_change_message_the_copy_is_the_view_at_its_commit_as_far_as_the_parts_reach(int seed)
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port, slow: true);
        var (random, server) = (new Random(seed), host.Server(test.Engine, proxy.Port));
        var views = new ConcurrentDictionary<(long, string), Reader>();
        void Keep()
        {
            foreach (var name in Clients)
            {
                var view = test.Engine.Read(Id(name));
                views[(view.Sequence, name)] = view;
            }
        }

        var clients = new List<Follows>();
        try
        {
            foreach (var name in Clients)
            {
                var connection = await StromClient.ConnectAsync(server, (await test.SignInAsync(name)).Token);
                clients.Add(new Follows(name, connection, RandomParts(random)));
            }
            Keep();
            foreach (var client in clients)
                await client.FollowAsync(client.Parts);

            using (var stop = new CancellationTokenSource())
            {
                var following = clients.Select((c, i) => FollowAtRandomAsync(c, new Random(seed * 10 + i), stop.Token)).ToList();
                for (var n = 0; n < 400; n++)
                {
                    await Try(test.Engine, null, s => ServerWrite(random, test.Read(), s));
                    Keep();
                    await Task.Delay(random.Next(4));
                }
                await stop.CancelAsync();
                await Task.WhenAll(following);
            }
            foreach (var client in clients)
                await client.FollowAsync(client.Parts);   // the last messages, after the last commit

            var checkedMessages = 0;
            foreach (var client in clients)
            {
                foreach (var (sequence, copy, parts) in client.Seen)
                {
                    Assert.IsTrue(views.TryGetValue((sequence, client.Name), out var view), $"{client.Name}: no commit {sequence}");
                    var expected = Expected(view, parts);
                    Assert.IsTrue(copy.SetEquals(expected), $"seed {seed}, {client.Name} at {sequence} with {string.Join("; ", parts)}: {Difference(copy, expected)}");
                    checkedMessages++;
                }
            }
            Console.WriteLine($"seed {seed}: {checkedMessages} messages checked: {string.Join(", ", clients.Select(c => $"{c.Name} {c.Seen.Count}"))}");
            Assert.IsGreaterThan(120, checkedMessages, string.Join(", ", clients.Select(c => $"{c.Name} {c.Seen.Count}")));
        }
        finally
        {
            foreach (var client in clients)
                await client.Connection.DisposeAsync();
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task An_answer_that_names_a_commit_comes_after_the_message_that_brings_the_copy_there(int seed)
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port, slow: true);
        var (random, server) = (new Random(seed), host.Server(test.Engine, proxy.Port));
        await using var boss = await StromClient.ConnectAsync(server, (await test.SignInAsync("boss")).Token);
        var (answers, unchanged, value) = (0, 0, 0);
        for (var round = 0; round < 60; round++)
        {
            var parts = RandomParts(random);
            Assert.IsGreaterThanOrEqualTo(await boss.FollowAsync(parts), boss.Sequence);
            var now = test.Read();
            var nodes = Nodes(now).Where(id => now.Get(id).Type is var type && (type == Core.Ambit || type == Cctv.Recorder || type == Cctv.Channel || type == Cctv.Group)).ToList();
            var batch = random.Next(3) == 0 ? random.Next(2, 6) : 1;
            var written = Enumerable.Range(0, batch).Select(_ => Pick(random, nodes)).Distinct().ToDictionary(id => id, id => (Name: $"v{value++}", Invoked: random.Next(4) == 0 && now.Get(id).Type == Cctv.Recorder));
            var copyBefore = Facts(boss.Copy);
            var requests = written.Select(async w =>
            {
                var sequence = w.Value.Invoked
                    ? (await boss.InvokeAsync(w.Key, Cctv.Identify)).Sequence   // writes the firmware
                    : await boss.WriteAsync(x => x.Set(w.Key, Core.Name, w.Value.Name));
                Assert.IsGreaterThanOrEqualTo(sequence, boss.Sequence, "the copy has not reached the commit that the answer names");
                if (!w.Value.Invoked && Expected(test.Engine.Read(Id("boss")), parts).Contains($"{NameOf(w.Key)} {Core.Name.Name}  \"{w.Value.Name}\""))
                    Assert.AreEqual(w.Value.Name, boss.Copy.Get(w.Key).Get(Core.Name), "the copy does not hold the write that the answer names");
                Interlocked.Increment(ref answers);
                return sequence;
            }).ToList();
            var sequences = await Task.WhenAll(requests);
            var (copy, expected) = (Facts(boss.Copy), Expected(test.Engine.Read(Id("boss")), parts));
            Assert.IsTrue(copy.SetEquals(expected), $"seed {seed}, round {round}: {Difference(copy, expected)}");
            if (batch == 1 && copy.SetEquals(copyBefore))
                unchanged++;   // the commit made no difference to the copy
        }
        Console.WriteLine($"seed {seed}: {answers} answers, {unchanged} commits that made no difference to the copy");
        Assert.IsGreaterThan(60, answers);
        Assert.IsGreaterThan(0, unchanged);
    }

    [TestMethod]
    public async Task Of_follows_that_run_at_once_the_follower_takes_the_parts_of_the_one_that_arrived_last()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var token = await test.Token("boss");
        Uuid[] nodes = [.. new[] { "root", "north", "A", "B", "ra", "rb", "a1", "a2", "b1", "b2", "ga" }.Select(Id)];
        for (var round = 0; round < 30; round++)
        {
            await using var boss = await RawClient.HelloAsync(host, token);   // a new follower in each round
            var follows = Enumerable.Range(0, 40).Select(i => (Id: i + 1L, Node: nodes[(round + i) % nodes.Length])).ToList();
            foreach (var (follow, node) in follows)   // sent at once, so that they can run at once: which of them takes the lock last is up to the threads
                await boss.SendAsync($$$"""{"id": {{{follow}}}, "op": "follow", "parts": [{"node": "{{{node}}}", "depth": 0, "properties": ["Strom.Name"]}]}""");
            foreach (var (follow, _) in follows)
                await boss.AnswerAsync(follow);
            var renamed = await test.Do(null, s =>
            {
                foreach (var node in nodes)
                    s.Set(node, Core.Name, $"round {round}");
            });
            var change = (await boss.ReceiveAsync())!.Value;   // the follower's differences were all sent before the answers (G8)
            Assert.AreEqual(renamed, change.GetProperty("sequence").GetInt64());
            var named = change.GetProperty("facts").EnumerateArray().Select(f => f[0].GetString()).ToList();
            CollectionAssert.AreEqual(new[] { follows[^1].Node.ToString() }, named, $"round {round}");
        }
    }

    /// <summary>Changes the account's access, its world and what it reads, and never its token.</summary>
    private static void ServerWrite(Random random, Reader server, Scope s)
    {
        Uuid Any(params NodeType[] types) => Pick(random, types.SelectMany(t => server.World.Having(EveryNode.Type, server.Schema.Find(t)!.TypeJson)).Order());
        switch (random.Next(10))
        {
            case 0: s.Set(Any(Core.Ambit, Cctv.Recorder, Cctv.Channel, Cctv.Group), Core.Name, $"n{random.Next(1000)}"); break;
            case 1: s.Set(Any(Cctv.Recorder), Cctv.Host, $"h{random.Next(9)}"); break;
            case 2: s.Create(Cctv.Channel, Any(Cctv.Recorder), v => v.Set(Core.Name, $"c{random.Next(1000)}"), Id($"s{random.Next()}")); break;
            case 3: s.Delete(Any(Cctv.Channel, Cctv.Group)); break;
            case 4 when random.Next(2) == 0: s.Put(Any(Cctv.Group), Cctv.Channels, Any(Cctv.Channel)); break;
            case 4: s.Remove(Any(Cctv.Group), Cctv.Channels, Any(Cctv.Channel)); break;
            case 5 when random.Next(2) == 0: s.Put(Id(Pick(random, Roles)), Core.Nodes, Any(Core.Ambit, Cctv.Recorder, Cctv.Channel)); break;
            case 5: s.Remove(Id(Pick(random, Roles)), Core.Nodes, Any(Core.Ambit, Cctv.Recorder, Cctv.Channel)); break;
            case 6 when random.Next(2) == 0: s.Put(Id(Pick(random, Roles)), Core.Permissions, Pick(random, Permissions), true); break;
            case 6: s.Remove(Id(Pick(random, Roles)), Core.Permissions, Pick(random, Permissions)); break;
            case 7: s.Create(Cctv.Group, Any(Core.Ambit), v => v.Set(Core.Name, $"g{random.Next(1000)}"), Id($"g{random.Next()}")); break;
            case 8: s.Create(Core.Ambit, Any(Core.Ambit), v => v.Set(Core.Name, $"m{random.Next(1000)}"), Id($"m{random.Next()}")); break;
            default: s.Set(Any(Cctv.Channel), Core.Name, $"c{random.Next(1000)}"); break;
        }
    }

    private static async Task FollowAtRandomAsync(Follows client, Random random, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(random.Next(30, 120), stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await client.FollowAsync(RandomParts(random));
        }
    }

    /// <summary>A client that keeps what its copy held after each change message, with the parts that it followed then.</summary>
    private sealed class Follows
    {
        private int _following;   // follows that have no answer yet: the parts of a message are not known meanwhile

        public Follows(string name, StromConnection connection, IReadOnlyList<Part> parts)
        {
            (Name, Connection, Parts) = (name, connection, parts);
            connection.Changed += (_, change) =>
            {
                if (Volatile.Read(ref _following) == 0)
                    Seen.Enqueue((change.Sequence, Facts(connection.Copy), Parts));
            };
        }

        public string Name { get; }
        public StromConnection Connection { get; }
        public IReadOnlyList<Part> Parts { get; private set; }
        public ConcurrentQueue<(long Sequence, HashSet<string> Copy, IReadOnlyList<Part> Parts)> Seen { get; } = [];

        public async Task FollowAsync(IReadOnlyList<Part> parts)
        {
            Interlocked.Increment(ref _following);
            try
            {
                await Connection.FollowAsync(parts);
                Parts = parts;
            }
            finally
            {
                Interlocked.Decrement(ref _following);
            }
        }
    }
}
