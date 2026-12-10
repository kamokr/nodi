using System.Collections.Concurrent;
using System.Text.Json;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>G5, G6 and G8: what a copy holds after each change message, and when the first message and answers arrive.</summary>
[TestClass]
public sealed class FollowingTests
{
    private static readonly string[] Clients = ["boss", "olga", "tom", "gus", "ada", "max"];
    private static readonly string[] Roles = ["guard", "operator", "manager", "admin", "technician"];
    private static readonly string[] Permissions = [Cctv.LiveView.Name, Cctv.DeviceInfo.Name, Cctv.Management.Name, Core.ManageAccess.Name, Core.SeeAccess.Name];

    /// <summary>What a copy holds as G5 says: each node that the account sees, with its type, its parent, what the account may do there, and the properties that the account reads.</summary>
    internal static HashSet<string> Expected(Reader view)
        => [.. view.World.Nodes.Select(n => view.Find(n.Key)).OfType<Node>().SelectMany(n => n.Facts()).Select(Text)];

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task After_each_change_message_the_copy_is_the_view_at_its_commit(int seed)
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

        var clients = new List<Copies>();
        try
        {
            foreach (var name in Clients)
            {
                var token = (await test.SignInAsync(name)).Token;
                Keep();
                clients.Add(new Copies(name, await StromClient.ConnectAsync(server, token)));
            }
            for (var n = 0; n < 400; n++)
            {
                await Try(test.Engine, null, s => ServerWrite(random, test.Read(), s));
                Keep();
                await Task.Delay(random.Next(4));
            }
            var last = await test.Do(null, s => s.Set(Core.RootId, Core.Name, "the end"));   // which all of them see
            Keep();
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                foreach (var client in clients)
                {
                    while (client.Connection.Sequence < last)
                        await Task.Delay(5, stop.Token);
                }
            }

            var checkedMessages = 0;
            foreach (var client in clients)
            {
                foreach (var (sequence, copy) in client.Seen)
                {
                    Assert.IsTrue(views.TryGetValue((sequence, client.Name), out var view), $"{client.Name}: no commit {sequence}");
                    var expected = Expected(view);
                    Assert.IsTrue(copy.SetEquals(expected), $"seed {seed}, {client.Name} at {sequence}: {Difference(copy, expected)}");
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
            var now = test.Read();
            var nodes = Nodes(now).Where(id => now.Get(id).Type is var type && (type == Core.Ambit || type == Cctv.Recorder || type == Cctv.Channel || type == Cctv.Group)).ToList();
            var batch = random.Next(3) == 0 ? random.Next(2, 6) : 1;
            var written = Enumerable.Range(0, batch).Select(_ => Pick(random, nodes)).Distinct().ToDictionary(id => id, id => (Name: $"v{value++}", Invoked: random.Next(3) == 0 && (now.Get(id).Type == Cctv.Recorder || now.Get(id).Type == Cctv.Channel)));
            var copyBefore = Facts(boss.Copy);
            var requests = written.Select(async w =>
            {
                var sequence = !w.Value.Invoked ? await boss.WriteAsync(x => x.Set(w.Key, Core.Name, w.Value.Name))
                    : now.Get(w.Key).Type == Cctv.Recorder ? (await boss.InvokeAsync(w.Key, Cctv.Identify)).Sequence   // writes the firmware
                    : (await boss.InvokeAsync(w.Key, Cctv.Move)).Sequence;                                            // writes nothing: names the last commit
                Assert.IsGreaterThanOrEqualTo(sequence, boss.Sequence, "the copy has not reached the commit that the answer names");
                if (!w.Value.Invoked && Expected(test.Engine.Read(Id("boss"))).Contains($"{NameOf(w.Key)} {Core.Name.Name}  \"{w.Value.Name}\""))
                    Assert.AreEqual(w.Value.Name, boss.Copy.Get(w.Key).Get(Core.Name), "the copy does not hold the write that the answer names");
                Interlocked.Increment(ref answers);
                return sequence;
            }).ToList();
            var sequences = await Task.WhenAll(requests);
            var (copy, expected) = (Facts(boss.Copy), Expected(test.Engine.Read(Id("boss"))));
            Assert.IsTrue(copy.SetEquals(expected), $"seed {seed}, round {round}: {Difference(copy, expected)}");
            if (batch == 1 && copy.SetEquals(copyBefore))
                unchanged++;   // the answer named a commit that made no difference to the copy
        }
        Console.WriteLine($"seed {seed}: {answers} answers, {unchanged} that made no difference to the copy");
        Assert.IsGreaterThan(60, answers);
        Assert.IsGreaterThan(0, unchanged);
    }

    [TestMethod]
    public async Task The_first_change_message_comes_after_the_answer_to_hello_and_before_every_answer_that_names_a_commit()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var token = await test.Token("boss");
        for (var round = 0; round < 20; round++)
        {
            await using var boss = await RawClient.ConnectAsync(host);
            await boss.SendAsync($$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{token}}"}""");
            await boss.SendAsync($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{Id("a1")}}}", "property": "Strom.Name", "value": "round {{{round}}}"}]}""");   // before the answer to hello
            var hello = (await boss.ReceiveAsync())!.Value;
            Assert.AreEqual(0, hello.GetProperty("id").GetInt64(), $"round {round}");
            var first = (await boss.ReceiveAsync())!.Value;
            Assert.AreEqual("change", first.GetProperty("op").GetString(), $"round {round}");
            Assert.AreEqual(Expected(test.Engine.Read(Id("boss"))).Count, first.GetProperty("facts").GetArrayLength(), "the whole view");
            var reached = first.GetProperty("sequence").GetInt64();
            JsonElement answer;
            while ((answer = (await boss.ReceiveAsync())!.Value).TryGetProperty("op", out _))
                reached = answer.GetProperty("sequence").GetInt64();
            Assert.AreEqual(1, answer.GetProperty("id").GetInt64());
            Assert.IsGreaterThanOrEqualTo(answer.GetProperty("sequence").GetInt64(), reached, $"round {round}");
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

    /// <summary>A client that records what its copy held after each change message.</summary>
    private sealed class Copies
    {
        public Copies(string name, StromConnection connection)
        {
            (Name, Connection) = (name, connection);
            var first = connection.Copy;   // with the first message, which ConnectAsync waited for, or a later one
            Seen.Enqueue((first.Sequence, Facts(first)));
            connection.Changed += (_, change) => Seen.Enqueue((change.Sequence, Facts(connection.Copy)));
        }

        public string Name { get; }
        public StromConnection Connection { get; }
        public ConcurrentQueue<(long Sequence, HashSet<string> Copy)> Seen { get; } = [];
    }
}
