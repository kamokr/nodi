using System.Collections.Concurrent;
using System.Net.WebSockets;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What Nodi.Client does besides maintaining its copy and requests: it renews tokens, stops after 4401, detects a dead connection, and reconnects: it holds requests in the meantime, and replaces its copy with the first change message of the new connection.</summary>
[TestClass]
public sealed class ClientTests
{
    [TestMethod]
    public async Task The_library_renews_its_token_halfway_through_its_expires_in_and_its_connection_outlives_the_first_token()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var server = host.Server() with { Time = test.Time, PingInterval = TimeSpan.FromDays(365) };
        var signedIn = await NodiClient.SignInAsync(server, "olga", Passphrase);
        Assert.AreEqual(test.Time.Now + TimeSpan.FromHours(8), signedIn.Expires);
        test.Time.Now += TimeSpan.FromHours(2);
        await using var olga = await NodiClient.ConnectAsync(server, signedIn.Token);    // hello says that the token expires in 6 hours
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
        await olga.FormAsync(_ => { });   // a request on the connection, which outlives the first token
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
        await using var ada = await NodiClient.ConnectAsync(host.Server(), await test.Token("ada"));
        await using var raw = await RawClient.HelloAsync(host, await test.Token("ada"));
        await using var mover = await RawClient.HelloAsync(host, await test.Token("mia"));
        var signals = new ConcurrentQueue<SentSignal>();
        ada.Changed += (_, change) =>
        {
            foreach (var signal in change.Signals)
                signals.Enqueue(signal);
        };
        Assert.IsTrue(mover.Changes.Single().GetProperty("facts").EnumerateArray().Any(f => f[0].GetString() == Id("ra").ToString()), "mia sees ra");

        await test.Do(null, s => s.Send(Id("ra"), Cctv.Restarted, v => v.Set(Cctv.At, test.Time.Now).Put(Cctv.Interrupted, Id("a1")).Put(Cctv.Interrupted, Id("b1"))));
        await ProtocolTests.WaitAsync(() => !signals.IsEmpty);
        var received = signals.Single();
        Assert.AreEqual((Id("ra"), Cctv.Restarted.Name, test.Time.Now), (received.Node, received.Signal.Name, received.Values.Get(Cctv.At)));
        Assert.HasCount(1, received.Values.Get(Cctv.Interrupted), "ada does not see b1");
        Assert.AreEqual("a1", Names(received.Values.Targets(Cctv.Interrupted)), "as nodes of the copy");

        var message = (await raw.ReceiveAsync())!.Value;
        Assert.AreEqual(0, message.GetProperty("facts").GetArrayLength(), message.ToString());
        var sent = message.GetProperty("signals").EnumerateArray().Single();
        Assert.AreEqual((Id("ra").ToString(), "Cctv.Restarted"), (sent.GetProperty("node").GetString(), sent.GetProperty("signal").GetString()));
        StringAssert.Contains(sent.GetProperty("values").GetRawText(), Id("a1").ToString());
        Assert.IsFalse(sent.GetProperty("values").GetRawText().Contains(Id("b1").ToString(), StringComparison.Ordinal), "a node that ada does not see");
        Assert.IsFalse(message.GetProperty("signals_lost").GetBoolean());
        await test.Do(null, s => s.Set(Id("A"), Core.Name, "Site A again"));
        var next = (await mover.ReceiveAsync())!.Value;
        Assert.AreEqual((1, 0), (next.GetProperty("facts").GetArrayLength(), next.GetProperty("signals").GetArrayLength()), "mia sees ra, but does not hold DeviceInfo");
    }

    [TestMethod]
    public async Task After_4401_the_library_raises_SignInAgain_then_Stopped_and_stops()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var olga = await NodiClient.ConnectAsync(host.Server(), await test.Token("olga"));
        var (events, lost, stopped) = (new ConcurrentQueue<string>(), 0, new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously));
        olga.SignInAgain += (_, _) => events.Enqueue("SignInAgain");
        olga.Stopped += (_, why) =>
        {
            events.Enqueue("Stopped");
            stopped.TrySetResult(why);
        };
        olga.Lost += (_, _) => Interlocked.Increment(ref lost);

        await test.SetPassword("boss", "olga");
        var why = await stopped.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        var failed = await Assert.ThrowsExactlyAsync<ConnectionLost>(() => olga.FormAsync(_ => { }));
        Assert.AreEqual((WebSocketCloseStatus)4401, failed.CloseStatus);
        Assert.AreSame(why, failed, "every later request fails with the reason that Stopped gave");
        await Task.Delay(200);
        Assert.AreEqual(0, host.Gateway.Connections, "it reconnected");
        Assert.AreEqual((0, "SignInAgain Stopped"), (lost, string.Join(" ", events)));
    }

    [TestMethod]
    public async Task After_4400_the_library_raises_Stopped_and_does_not_connect_again_but_closing_a_connection_raises_nothing()
    {
        await using var other = await StandIn.StartAsync((_, id) => [StandIn.Answer(id, StandIn.CctvDescription), StandIn.Change(5, "first")]);
        await using var client = await NodiClient.ConnectAsync(other.Server, "a token").WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        var (events, stopped) = (new ConcurrentQueue<string>(), new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously));
        client.SignInAgain += (_, _) => events.Enqueue("SignInAgain");
        client.Lost += (_, _) => events.Enqueue("Lost");
        client.Stopped += (_, why) =>
        {
            events.Enqueue("Stopped");
            stopped.TrySetResult(why);
        };
        var closed = await NodiClient.ConnectAsync(other.Server, "a token").WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        var closedEvents = 0;
        closed.Stopped += (_, _) => Interlocked.Increment(ref closedEvents);
        await closed.DisposeAsync();

        await other.CloseAllAsync((WebSocketCloseStatus)4400);
        var why = await stopped.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        var failed = await Assert.ThrowsExactlyAsync<ConnectionLost>(() => client.FormAsync(_ => { }));
        Assert.AreEqual((WebSocketCloseStatus)4400, failed.CloseStatus);
        Assert.AreSame(why, failed, "every later request fails with the reason that Stopped gave");
        await Task.Delay(200);
        Assert.AreEqual((2, "Stopped"), (other.Connections, string.Join(" ", events)), "it connected again");
        Assert.AreEqual(0, closedEvents, "the application closed that connection itself");
    }

    [TestMethod]
    public async Task The_library_takes_a_connection_whose_pings_go_unanswered_for_lost_and_connects_again()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        var server = host.Server(proxy.Port) with { PingInterval = TimeSpan.FromMilliseconds(100), PingTimeout = TimeSpan.FromMilliseconds(300) };
        await using var olga = await NodiClient.ConnectAsync(server, await test.Token("olga"));
        var lost = new TaskCompletionSource<WebSocketCloseStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, status) => lost.TrySetResult(status);
        await Task.Delay(500);
        Assert.IsFalse(lost.Task.IsCompleted, "a connection whose pings are answered");

        proxy.StallAll();
        Assert.IsNull(await lost.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(5))), "no close frame arrived");
        await olga.FormAsync(_ => { }).WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));   // made while the library reconnects: it waits for the new connection and its copy
        Assert.IsNotNull(olga.Copy.Find(Id("A")));
        await test.Do(null, s => s.Set(Id("A"), Core.Name, "Site A again"));
        await ProtocolTests.WaitAsync(() => olga.Copy.Find(Id("A"))?.Get(Core.Name) == "Site A again");
        Assert.AreEqual(2, proxy.Open, "the stalled connection, and the new one");
    }

    [TestMethod]
    public async Task After_a_lost_connection_the_library_replaces_its_copy_with_the_first_change_message_of_the_new_connection()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        var server = host.Server(proxy.Port) with { PingInterval = TimeSpan.FromMilliseconds(100), PingTimeout = TimeSpan.FromMilliseconds(300) };
        await using var olga = await NodiClient.ConnectAsync(server, await test.Token("olga"));
        Assert.IsNotNull(olga.Copy.Find(Id("a1")));
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        olga.Lost += (_, _) => lost.TrySetResult();
        var changes = new ConcurrentQueue<Change>();
        olga.Changed += (_, change) => changes.Enqueue(change);

        proxy.StallAll();
        var deleted = await test.Do(null, s => s.Delete(Id("a1")));   // its change message never arrives
        await lost.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(5)));
        Assert.IsNotNull(olga.Copy.Find(Id("a1")), "the old copy is retained in the meantime");
        await olga.FormAsync(_ => { }).WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));   // once the library has reconnected
        Assert.IsNull(olga.Copy.Find(Id("a1")));
        Assert.IsNotNull(olga.Copy.Find(Id("a2")));
        Assert.IsGreaterThanOrEqualTo(deleted, olga.Sequence);
        var first = changes.Single();   // the whole view, which replaced the copy (G11)
        Assert.IsEmpty(first.Gone);
        Assert.IsTrue(first.Facts.Any(f => f.Node == Id("a2")));
        Assert.IsGreaterThanOrEqualTo(deleted, first.Sequence);
    }
}
