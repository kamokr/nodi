using System.Collections.Concurrent;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>G11: connections drop at random moments while requests run, and the clients connect again.</summary>
[TestClass]
public sealed class ReconnectTests
{
    private static readonly string[] Clients = ["boss", "olga", "tom", "gus", "ada", "max"];
    private static readonly string[] Tops = ["root", "north", "A", "B", "ra", "rb", "ga"];
    private static readonly string[] Parents = ["root", "north", "A", "B"];
    private static readonly string[] Roles = ["guard", "operator", "manager", "admin", "technician"];
    private static readonly Property[][] Lists = [[Core.Name], [Core.Name, Cctv.Host], [Cctv.Channels, Core.Nodes], []];

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task Each_new_copy_is_the_view_and_each_request_committed_as_a_whole_or_not_at_all(int seed)
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        var (random, server) = (new Random(seed), host.Server(test.Engine, proxy.Port));

        var clients = new List<Client>();
        try
        {
            foreach (var name in Clients)
            {
                var signedIn = await test.SignInAsync(name);
                var client = new Client(name, await StromClient.ConnectAsync(server, signedIn.Token), RandomParts(random));
                client.Connection.Lost += (_, _) => Interlocked.Increment(ref client.Losses);
                await client.Connection.FollowAsync(client.Parts);
                clients.Add(client);
            }

            var sent = new ConcurrentQueue<Sent>();
            using (var stop = new CancellationTokenSource())
            {
                var dropping = DropAsync(proxy, new Random(seed + 1_000), stop.Token);
                var writing = clients.Select((c, i) => WriteAsync(c, new Random(seed * 100 + i), sent, stop.Token)).ToList();
                for (var n = 0; n < 300; n++)
                {
                    await Try(test.Engine, null, s => ServerWrite(random, test.Read(), s));
                    await Task.Delay(random.Next(3));
                }
                await stop.CancelAsync();
                await dropping;
                await Task.WhenAll(writing);
            }

            foreach (var client in clients)
            {
                await client.Connection.FollowAsync(client.Parts);   // once it is connected again; answered after the copy has reached the last commit (G8)
                var (copy, fresh) = (Facts(client.Connection.Copy), Fresh(test.Engine, Id(client.Name), client.Parts));
                Assert.IsTrue(copy.SetEquals(fresh), $"{client.Name}, which lost its connection {client.Losses} times: {Difference(copy, fresh)}");
            }
            var now = test.Read();
            foreach (var request in sent)
            {
                var there = request.Nodes.Count(id => now.Find(id) is not null);
                Assert.IsTrue(there == 0 || there == request.Nodes.Count, $"{request.Client}'s request committed {there} of {request.Nodes.Count} nodes");
                if (request.Outcome == Outcome.Committed)
                    Assert.AreEqual(request.Nodes.Count, there, $"{request.Client}'s request was answered, and is not committed");
                if (request.Outcome == Outcome.Refused)
                    Assert.AreEqual(0, there, $"{request.Client}'s request was refused, and is committed");
            }
            Console.WriteLine($"seed {seed}: {proxy.Drops} drops, {clients.Sum(c => c.Losses)} losses, {sent.Count(r => r.Outcome == Outcome.Committed)} committed, {sent.Count(r => r.Outcome == Outcome.Refused)} refused, {sent.Count(r => r.Outcome == Outcome.Unknown)} unknown, of which {sent.Count(r => r.Outcome == Outcome.Unknown && now.Find(r.Nodes[0]) is not null)} committed");
            Assert.IsGreaterThan(20, proxy.Drops);
            Assert.IsGreaterThan(20, clients.Sum(c => c.Losses));
            Assert.IsTrue(sent.Any(r => r.Outcome == Outcome.Committed), "no request committed");
            Assert.IsTrue(sent.Any(r => r.Outcome == Outcome.Refused), "no request was refused");
            Assert.IsEmpty(test.Faults, string.Join("; ", test.Faults));
        }
        finally
        {
            foreach (var client in clients)
                await client.Connection.DisposeAsync();
        }
    }

    private static IReadOnlyList<Part> RandomParts(Random random)
        => [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => new Part(Id(Pick(random, Tops)))
        {
            Depth = random.Next(5) == 0 ? 100 : random.Next(4),
            Properties = random.Next(3) == 0 ? null : Pick(random, Lists),
        })];

    /// <summary>No account is changed, and no ambit deleted, so that every token stays valid.</summary>
    private static void ServerWrite(Random random, Reader server, Scope s)
    {
        Uuid Any(params NodeType[] types) => Pick(random, types.SelectMany(t => server.World.Having(EveryNode.Type, server.Schema.Find(t)!.TypeJson)).Order());
        switch (random.Next(8))
        {
            case 0: s.Set(Any(Core.Ambit, Cctv.Recorder, Cctv.Channel, Cctv.Group), Core.Name, $"n{random.Next(1000)}"); break;
            case 1: s.Set(Any(Cctv.Recorder), Cctv.Host, $"h{random.Next(9)}"); break;
            case 2: s.Create(Cctv.Channel, Any(Cctv.Recorder), v => v.Set(Core.Name, $"c{random.Next(1000)}"), Id($"s{random.Next()}")); break;
            case 3: s.Delete(Any(Cctv.Channel)); break;
            case 4 when random.Next(2) == 0: s.Put(Id("ga"), Cctv.Channels, Any(Cctv.Channel)); break;
            case 4: s.Remove(Id("ga"), Cctv.Channels, Any(Cctv.Channel)); break;
            case 5 when random.Next(2) == 0: s.Put(Id(Pick(random, Roles)), Core.Nodes, Any(Core.Ambit, Cctv.Recorder, Cctv.Channel)); break;
            case 5: s.Remove(Id(Pick(random, Roles)), Core.Nodes, Any(Core.Ambit, Cctv.Recorder, Cctv.Channel)); break;
            case 6: s.Create(Core.Ambit, Any(Core.Ambit), v => v.Set(Core.Name, $"m{random.Next(1000)}"), Id($"m{random.Next()}")); break;
            default: s.Set(Any(Cctv.Channel), Core.Name, $"c{random.Next(1000)}"); break;
        }
    }

    /// <summary>Requests that create one to three ambits each, which only some accounts may.</summary>
    private static async Task WriteAsync(Client client, Random random, ConcurrentQueue<Sent> sent, CancellationToken stop)
    {
        for (var n = 0; !stop.IsCancellationRequested; n++)
        {
            var parent = Id(Pick(random, Parents));
            List<Uuid> nodes = [.. Enumerable.Range(0, random.Next(1, 4)).Select(k => Id($"{client.Name}-{n}-{k}"))];
            Outcome outcome;
            try
            {
                await client.Connection.WriteAsync(w =>
                {
                    foreach (var id in nodes)
                        w.Create(Core.Ambit, parent, v => v.Set(Core.Name, NameOf(id)), id);
                });
                outcome = Outcome.Committed;
            }
            catch (Refused)
            {
                outcome = Outcome.Refused;
            }
            catch (ConnectionLost)
            {
                outcome = Outcome.Unknown;
            }
            sent.Enqueue(new Sent(client.Name, nodes, outcome));
            await Task.Delay(random.Next(5));
        }
    }

    private static async Task DropAsync(Proxy proxy, Random random, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(random.Next(5, 40), stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            proxy.DropOne(random);
        }
    }

    private sealed class Client(string name, StromConnection connection, IReadOnlyList<Part> parts)
    {
        public int Losses;
        public string Name => name;
        public StromConnection Connection => connection;
        public IReadOnlyList<Part> Parts => parts;
    }

    private enum Outcome { Committed, Refused, Unknown }

    private sealed record Sent(string Client, IReadOnlyList<Uuid> Nodes, Outcome Outcome);
}
