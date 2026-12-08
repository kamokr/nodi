using System.Collections.Concurrent;
using System.Net.WebSockets;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What Strom.Client does besides following and requests: it renews tokens, stops after 4401, notices a dead connection, and connects again: it holds requests meanwhile, follows again what the Gateway accepted, and replaces its copy, or stops where the Gateway refuses the parts.</summary>
[TestClass]
public sealed class ClientTests
{
    [TestMethod]
    public async Task The_library_renews_its_token_halfway_through_its_expires_in_and_its_connection_outlives_the_first_token()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var server = host.Server(test.Engine) with { Time = test.Time, PingInterval = TimeSpan.FromDays(365) };
        var signedIn = await StromClient.SignInAsync(server, "olga", Passphrase);
        Assert.AreEqual(test.Time.Now + TimeSpan.FromHours(8), signedIn.Expires);
        test.Time.Now += TimeSpan.FromHours(2);
        await using var olga = await StromClient.ConnectAsync(server, signedIn.Token);   // hello says that the token expires in 6 hours
        Assert.AreEqual(signedIn.Token, olga.Token, "renewed as it connected");

        async Task RenewedAfter(TimeSpan half, string token)
        {
            test.Time.Now += half - TimeSpan.FromSeconds(1);
            await Task.Delay(100);
            Assert.AreEqual(token, olga.Token, "renewed before halfway");
            test.Time.Now += TimeSpan.FromSeconds(1);
            await ProtocolTests.WaitAsync(() => olga.Token != token);
            Assert.AreEqual(Id("olga"), test.Engine.AccountOf(olga.Token));
        }
        await RenewedAfter(TimeSpan.FromHours(3), signedIn.Token);
        var second = olga.Token;   // expires in 8 hours

        test.Time.Now += TimeSpan.FromHours(3) + TimeSpan.FromSeconds(1);
        Assert.IsNull(test.Engine.AccountOf(signedIn.Token), "the first token has expired");
        await olga.FollowAsync([new Part(Id("A"))]);
        Assert.AreEqual("Site A", olga.Copy.Get(Id("A")).Get(Core.Name));
        Assert.AreEqual(1, host.Gateway.Connections);

        await RenewedAfter(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1), second);   // 4 hours after the first renewal, half of the second token's lifetime
    }

    [TestMethod]
    public async Task A_signal_reaches_the_connections_whose_accounts_hold_its_permission_with_what_they_see_of_it()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s => AddAccount(s, "A", "mover", "mia", ["A"], Cctv.Ptz.Name));
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var olga = await StromClient.ConnectAsync(host.Server(test.Engine), await test.Token("olga"));
        await using var raw = await RawClient.HelloAsync(host, await test.Token("olga"));
        await using var mover = await RawClient.HelloAsync(host, await test.Token("mia"));
        var signals = new ConcurrentQueue<SentSignal>();
        olga.Changed += (_, change) =>
        {
            foreach (var signal in change.Signals)
                signals.Enqueue(signal);
        };
        await olga.FollowAsync([new Part(Id("A"))]);
        await raw.AskAsync($$$"""{"id": 1, "op": "follow", "parts": [{"node": "{{{Id("A")}}}", "properties": ["Strom.Name"]}]}""");
        await mover.AskAsync($$$"""{"id": 1, "op": "follow", "parts": [{"node": "{{{Id("A")}}}"}]}""");
        Assert.IsTrue(mover.Changes.Single().GetProperty("facts").EnumerateArray().Any(f => f[0].GetString() == Id("a1").ToString()), "mia sees a1");

        await test.Do(null, s => s.Send(Id("a1"), Cctv.Motion, v => v.Set(Cctv.At, test.Time.Now).Put(Cctv.SeenBy, Id("a1")).Put(Cctv.SeenBy, Id("b1"))));
        await ProtocolTests.WaitAsync(() => !signals.IsEmpty);
        var received = signals.Single();
        Assert.AreEqual((Id("a1"), Cctv.Motion.Name, test.Time.Now), (received.Node, received.Signal.Name, received.Values.Get(Cctv.At)));
        Assert.HasCount(1, received.Values.Get(Cctv.SeenBy), "olga does not see b1");

        var message = (await raw.ReceiveAsync())!.Value;
        Assert.AreEqual(0, message.GetProperty("facts").GetArrayLength(), message.ToString());
        var sent = message.GetProperty("signals").EnumerateArray().Single();
        Assert.AreEqual((Id("a1").ToString(), "Cctv.Motion"), (sent.GetProperty("node").GetString(), sent.GetProperty("signal").GetString()));
        StringAssert.Contains(sent.GetProperty("values").GetRawText(), Id("a1").ToString());
        Assert.IsFalse(sent.GetProperty("values").GetRawText().Contains(Id("b1").ToString(), StringComparison.Ordinal), "a node that olga does not see");
        Assert.IsFalse(message.GetProperty("signals_lost").GetBoolean());
        await test.Do(null, s => s.Set(Id("A"), Core.Name, "Site A again"));
        var next = (await mover.ReceiveAsync())!.Value;
        Assert.AreEqual((1, 0), (next.GetProperty("facts").GetArrayLength(), next.GetProperty("signals").GetArrayLength()), "mia sees a1, but may not watch it");
    }

    [TestMethod]
    public async Task After_4401_the_library_raises_SignInAgain_and_stops()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var olga = await StromClient.ConnectAsync(host.Server(test.Engine), await test.Token("olga"));
        var (signInAgain, lost) = (new TaskCompletionSource(), 0);
        olga.SignInAgain += (_, _) => signInAgain.TrySetResult();
        olga.Lost += (_, _) => Interlocked.Increment(ref lost);

        await test.SetPassword("boss", "olga");
        await signInAgain.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stopped = await Assert.ThrowsExactlyAsync<ConnectionLost>(() => olga.FollowAsync([new Part(Id("A"))]));
        Assert.AreEqual((WebSocketCloseStatus)4401, stopped.CloseStatus);
        await Task.Delay(200);
        Assert.AreEqual(0, host.Gateway.Connections, "it connected again");
        Assert.AreEqual(0, lost);
    }

    [TestMethod]
    public async Task The_library_takes_a_connection_whose_pings_go_unanswered_for_lost_and_connects_again()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        var server = host.Server(test.Engine, proxy.Port) with { PingInterval = TimeSpan.FromMilliseconds(100), PingTimeout = TimeSpan.FromMilliseconds(300) };
        await using var olga = await StromClient.ConnectAsync(server, await test.Token("olga"));
        await olga.FollowAsync([new Part(Id("A")) { Depth = 1 }]);
        var lost = new TaskCompletionSource<WebSocketCloseStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, status) => lost.TrySetResult(status);
        await Task.Delay(500);
        Assert.IsFalse(lost.Task.IsCompleted, "a connection whose pings are answered");

        proxy.StallAll();
        Assert.IsNull(await lost.Task.WaitAsync(TimeSpan.FromSeconds(5)), "no close frame came");
        var found = await olga.SearchAsync(Core.Ambit).WaitAsync(TimeSpan.FromSeconds(10));   // made while the library connects again: it waits for the new connection
        Assert.Contains(Id("A"), found.Nodes);
        await test.Do(null, s => s.Set(Id("A"), Core.Name, "Site A again"));
        await ProtocolTests.WaitAsync(() => olga.Copy.Find(Id("A"))?.Get(Core.Name) == "Site A again");
        Assert.AreEqual(2, proxy.Open, "the stalled connection, and the new one");
    }

    [TestMethod]
    public async Task After_a_lost_connection_the_library_replaces_its_copy_also_when_the_account_sees_nothing_that_it_follows()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        var server = host.Server(test.Engine, proxy.Port) with { PingInterval = TimeSpan.FromMilliseconds(100), PingTimeout = TimeSpan.FromMilliseconds(300) };
        await using var olga = await StromClient.ConnectAsync(server, await test.Token("olga"));
        await olga.FollowAsync([new Part(Id("a1"))]);
        Assert.IsNotNull(olga.Copy.Find(Id("a1")));
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, _) => lost.TrySetResult();
        var changes = new ConcurrentQueue<Change>();
        olga.Changed += (_, change) => changes.Enqueue(change);

        proxy.StallAll();
        var deleted = await test.Do(null, s => s.Delete(Id("a1")));   // its change message never arrives
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await olga.SearchAsync(Core.Ambit).WaitAsync(TimeSpan.FromSeconds(10));   // once the library has connected again and followed a1 again
        Assert.IsNull(olga.Copy.Find(Id("a1")), "the old copy was kept");
        Assert.IsGreaterThanOrEqualTo(deleted, olga.Sequence);
        var first = changes.Single();   // a new follower's first message comes also when it is empty (D1), and replaces the copy (G11)
        Assert.AreEqual((0, 0), (first.Gone.Count, first.Facts.Count));
        Assert.IsGreaterThanOrEqualTo(deleted, first.Sequence);
    }

    [TestMethod]
    public async Task After_a_lost_connection_the_library_follows_the_parts_of_the_last_follow_that_the_Gateway_accepted()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxParts = 2 });
        await using var proxy = new Proxy(host.Port);
        await using var olga = await StromClient.ConnectAsync(host.Server(test.Engine, proxy.Port), await test.Token("olga"));
        await olga.FollowAsync([new Part(Id("A")) { Depth = 0 }]);
        var tooMany = await Assert.ThrowsExactlyAsync<Refused>(() => olga.FollowAsync([new Part(Id("ra")), new Part(Id("a1")), new Part(Id("a2"))]));
        Assert.AreEqual("Strom.TooMany", tooMany.Problems[0].Name);
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => olga.FollowAsync([new Part(Id("ra"))], cancelled.Token));   // never sent
        }
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, _) => lost.TrySetResult();

        Assert.IsTrue(proxy.DropOne(new Random(1)));
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await olga.SearchAsync(Core.Ambit).WaitAsync(TimeSpan.FromSeconds(10));   // once the library has connected again, and followed A again
        Assert.IsNotNull(olga.Copy.Find(Id("A")));
        Assert.IsNull(olga.Copy.Find(Id("ra")));
    }

    [TestMethod]
    public async Task Of_follows_that_ran_at_once_the_library_follows_again_the_parts_of_the_one_that_arrived_last()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        await using var olga = await StromClient.ConnectAsync(host.Server(test.Engine, proxy.Port), await test.Token("olga"));
        Uuid[] nodes = [.. new[] { "A", "ra", "a1", "a2" }.Select(Id)];
        var losses = 0;
        olga.Lost += (_, _) => Interlocked.Increment(ref losses);
        var random = new Random(1);
        for (var round = 0; round < 20; round++)
        {
            await DropAsync();
            var follows = Enumerable.Range(0, nodes.Length).Select(i => olga.FollowAsync([new Part(nodes[(round + i) % nodes.Length]) { Depth = 0 }])).ToList();   // asked while the library connects again: they wait for the new connection, and then go out in any order
            await Task.WhenAll(follows).WaitAsync(TimeSpan.FromSeconds(10));
            var followed = nodes.Where(id => olga.Copy.Find(id) is not null).ToList();
            Assert.HasCount(1, followed, "the node of the follow that arrived last");

            await DropAsync();
            await olga.SearchAsync(Core.Ambit).WaitAsync(TimeSpan.FromSeconds(10));   // once the library has connected again, and followed again
            CollectionAssert.AreEqual(followed, nodes.Where(id => olga.Copy.Find(id) is not null).ToList(), $"round {round}");
        }

        async Task DropAsync()
        {
            await ProtocolTests.WaitAsync(() => proxy.Open == 1);   // the connection dropped before is gone
            var before = Volatile.Read(ref losses);
            Assert.IsTrue(proxy.DropOne(random));
            await ProtocolTests.WaitAsync(() => Volatile.Read(ref losses) > before);
        }
    }

    [TestMethod]
    public async Task Where_the_Gateway_refuses_the_parts_on_the_new_connection_the_library_stops_and_requests_fail_with_the_refusal()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var upgraded = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxParts = 2 });   // as after an upgrade that lowered a limit
        await using var proxy = new Proxy(host.Port);
        await using var olga = await StromClient.ConnectAsync(host.Server(test.Engine, proxy.Port), await test.Token("olga"));
        await olga.FollowAsync([new Part(Id("A")) { Depth = 0 }, new Part(Id("ra")) { Depth = 0 }, new Part(Id("a1")) { Depth = 0 }]);
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, _) => lost.TrySetResult();

        proxy.Target = upgraded.Port;
        Assert.IsTrue(proxy.DropOne(new Random(1)));
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var refused = await Assert.ThrowsExactlyAsync<Refused>(() => olga.SearchAsync(Core.Ambit).WaitAsync(TimeSpan.FromSeconds(10)));   // made while the library connects again
        Assert.AreEqual("Strom.TooMany", refused.Problems[0].Name);
        var later = await Assert.ThrowsExactlyAsync<Refused>(() => olga.FollowAsync([new Part(Id("A"))]));   // parts that the Gateway would take: the library has stopped
        Assert.AreEqual("Strom.TooMany", later.Problems[0].Name);
        await ProtocolTests.WaitAsync(() => upgraded.Gateway.Connections == 0);   // and it has closed the new connection
    }
}
