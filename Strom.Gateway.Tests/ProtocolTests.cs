using System.Net.WebSockets;
using System.Text;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What the handler of <see cref="Cctv.Identify"/> waits for, so that requests can be kept running.</summary>
internal sealed class Gate
{
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _waiting;

    /// <summary>Handlers that have reached it, including after it opened.</summary>
    public int Reached => Volatile.Read(ref _waiting);

    public async Task PassAsync()
    {
        Interlocked.Increment(ref _waiting);
        await _open.Task;
    }

    public void Open() => _open.TrySetResult();

    public async Task ReachedByAsync(int handlers)
    {
        for (var waited = 0; Reached < handlers; waited += 5)
        {
            Assert.IsLessThan(10_000, waited, $"{Reached} of {handlers} handlers reached the gate");
            await Task.Delay(5);
        }
    }

    /// <summary>The tree of <see cref="TestServer"/>, whose <see cref="Cctv.Identify"/> waits for the gate.</summary>
    public async Task<TestServer> StartAsync(SignInSettings? signIn = null)
    {
        var test = await StartEmptyAsync(s => Cctv.LoadInto(s, device: PassAsync), signIn: signIn);
        await test.Do(null, Fill);
        return test;
    }
}

internal static class Signing
{
    public static async Task<string> Token(this TestServer test, string name) => (await test.SignInAsync(name)).Token;

    public static string Ping(long id) => $$$"""{"id": {{{id}}}, "op": "ping"}""";

    public static string Identify(long id, string node) => $$$"""{"id": {{{id}}}, "op": "invoke", "node": "{{{Id(node)}}}", "action": "Cctv.Identify"}""";
}

/// <summary>G3, G4, G7 and G9: hello and tokens, requests and their ids, and strict parsing.</summary>
[TestClass]
public sealed class ProtocolTests
{
    [TestMethod]
    public async Task Hello_names_a_version_that_the_Gateway_accepts_and_a_valid_token()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxConnections = 2 });
        var token = await test.Token("olga");

        await using (var client = await RawClient.ConnectAsync(host))
        {
            Assert.AreEqual("malformed Strom.Malformed", (await client.AskAsync(Signing.Ping(1))).Refusal(), "a request before hello");
            Assert.AreEqual("malformed Strom.Malformed", (await client.AskAsync($$$"""{"id": 2, "op": "hello", "protocol": "1", "token": "{{{token}}}"}""")).Refusal());
            Assert.AreEqual("malformed Strom.Malformed", (await client.AskAsync($$$"""{"id": 2, "op": "hello", "protocol": 1}""")).Refusal());
            test.Time.Now += TimeSpan.FromMilliseconds(500);
            var hello = await client.AskAsync($$$"""{"id": 3, "op": "hello", "protocol": 1, "token": "{{{token}}}"}""");
            Assert.AreEqual(1, hello.GetProperty("protocol").GetInt64());
            Assert.AreEqual(Id("olga").ToString(), hello.GetProperty("account").GetString());
            Assert.AreEqual(8 * 3600 - 1, hello.GetProperty("expires_in").GetInt64(), "whole seconds until the token expires, rounded down");
            Assert.AreEqual("malformed Strom.Malformed", (await client.AskAsync($$$"""{"id": 4, "op": "hello", "protocol": 1, "token": "{{{token}}}"}""")).Refusal(), "a second hello");
            Assert.IsFalse((await client.AskAsync(Signing.Ping(5))).TryGetProperty("refused", out _));
        }

        foreach (var version in new[] { 0, 2, -1, 99 })
        {
            await using var client = await RawClient.ConnectAsync(host);
            await client.SendAsync($$$"""{"id": 0, "op": "hello", "protocol": {{{version}}}, "token": "{{{token}}}"}""");
            var before = await client.ClosedAsync();
            Assert.AreEqual((WebSocketCloseStatus)4400, client.CloseStatus, $"protocol {version}");
            Assert.HasCount(1, before);
            Assert.AreEqual("malformed Strom.Malformed", before[0].Refusal());
        }

        await using (var client = await RawClient.ConnectAsync(host))
        {
            await client.SendAsync($$$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{{token[..^4]}}}AAAA"}""");
            Assert.IsEmpty(await client.ClosedAsync(), "an answer to a hello with a token that is not valid");
            Assert.AreEqual((WebSocketCloseStatus)4401, client.CloseStatus);
        }

        // 4429: the account has as many connections as it may
        await using var first = await RawClient.HelloAsync(host, token);
        await using var second = await RawClient.HelloAsync(host, await test.Token("olga"));
        await using (var third = await RawClient.ConnectAsync(host))
        {
            await third.SendAsync($$$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{{token}}}"}""");
            Assert.IsEmpty(await third.ClosedAsync());
            Assert.AreEqual((WebSocketCloseStatus)4429, third.CloseStatus);
        }
        await using (var other = await RawClient.HelloAsync(host, await test.Token("max")))
            Assert.IsFalse((await other.AskAsync(Signing.Ping(1))).TryGetProperty("refused", out _), "another account");
        await first.DisposeAsync();
        await WaitAsync(() => host.Gateway.Connections == 1);
        await using var again = await RawClient.HelloAsync(host, token);
    }

    [TestMethod]
    public async Task A_connection_without_hello_is_closed_after_30_seconds()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var late = await RawClient.ConnectAsync(host);
        await using var early = await RawClient.ConnectAsync(host);
        await WaitAsync(() => host.Gateway.Connections == 2);
        test.Time.Now += TimeSpan.FromSeconds(29);
        Assert.AreEqual("malformed Strom.Malformed", (await late.AskAsync(Signing.Ping(1))).Refusal());
        await early.AskAsync($$$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{{await test.Token("olga")}}}"}""");
        test.Time.Now += TimeSpan.FromSeconds(1);
        Assert.IsEmpty(await late.ClosedAsync());
        Assert.AreEqual((WebSocketCloseStatus)4400, late.CloseStatus);
        test.Time.Now += TimeSpan.FromSeconds(60);
        Assert.IsFalse((await early.AskAsync(Signing.Ping(2))).TryGetProperty("refused", out _), "a connection with hello was closed");
    }

    [TestMethod]
    public async Task Each_affected_connection_is_closed_with_4401_after_the_answers_that_it_was_owed()
    {
        var gate = new Gate();
        var test = await gate.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var names = new[] { "boss", "olga", "olga", "max", "tom", "gus", "ada", "ada" };
        var clients = new List<RawClient>();
        foreach (var name in names)
            clients.Add(await RawClient.HelloAsync(host, await test.Token(name)));
        var (boss, olga1, olga2, max, tom, gus, ada1, ada2) = (clients[0], clients[1], clients[2], clients[3], clients[4], clients[5], clients[6], clients[7]);
        try
        {
            async Task OthersAreOpen(params RawClient[] closed)
            {
                foreach (var client in clients.Except(closed).Where(c => c.CloseStatus is null))
                    Assert.IsFalse((await client.AskAsync(Signing.Ping(99))).TryGetProperty("refused", out _));
            }

            // another account's password is set
            await test.SetPassword("boss", "olga");
            foreach (var olga in new[] { olga1, olga2 })
            {
                Assert.IsEmpty(await olga.ClosedAsync());
                Assert.AreEqual((WebSocketCloseStatus)4401, olga.CloseStatus);
            }
            await OthersAreOpen(olga1, olga2);

            // one's own password is changed, by the connection that is closed after its answer
            await max.SendAsync($$$"""{"id": 7, "op": "invoke", "node": "{{{Id("max")}}}", "action": "Strom.ChangePassword", "arguments": {"Strom.CurrentPassword": "{{{Passphrase}}}", "Strom.NewPassword": "a new horse battery staple"}}""");
            var owed = await max.ClosedAsync();
            Assert.HasCount(1, owed);
            Assert.AreEqual(7, owed[0].GetProperty("id").GetInt64());
            Assert.IsTrue(owed[0].TryGetProperty("sequence", out _), owed[0].ToString());
            Assert.AreEqual((WebSocketCloseStatus)4401, max.CloseStatus);
            await OthersAreOpen(olga1, olga2, max);

            // an account is disabled, and another one deleted: each separately, because a delete makes the Gateway check every account
            await test.Do("boss", s => s.Set(Id("tom"), Core.Enabled, false));
            Assert.IsEmpty(await tom.ClosedAsync());
            Assert.AreEqual((WebSocketCloseStatus)4401, tom.CloseStatus);
            await OthersAreOpen(olga1, olga2, max, tom);
            await test.Do("boss", s => s.Delete(Id("gus")));
            Assert.IsEmpty(await gus.ClosedAsync());
            Assert.AreEqual((WebSocketCloseStatus)4401, gus.CloseStatus);
            await OthersAreOpen(olga1, olga2, max, tom, gus);

            // a request runs when the password is set: its answer arrives before the close frame
            await ada1.SendAsync(Signing.Identify(3, "ra"));
            await gate.ReachedByAsync(1);
            await test.SetPassword("boss", "ada");
            Assert.IsEmpty(await ada2.ClosedAsync());
            gate.Open();
            owed = await ada1.ClosedAsync();
            Assert.HasCount(1, owed);
            Assert.AreEqual(3, owed[0].GetProperty("id").GetInt64());
            Assert.AreEqual((WebSocketCloseStatus)4401, ada1.CloseStatus);
            await OthersAreOpen(olga1, olga2, max, tom, gus, ada1, ada2);
            Assert.AreEqual(WebSocketState.Open, boss.State);
        }
        finally
        {
            foreach (var client in clients)
                await client.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task A_token_expires_and_a_renewed_one_later_within_its_session()
    {
        var test = await TestServer.StartAsync(signIn: Quick with { TokenLifetime = TimeSpan.FromHours(8), SessionLifetime = TimeSpan.FromHours(20) });
        await using var host = await GatewayHost.StartAsync(test.Engine);
        var first = await test.Token("olga");
        await using var kept = await RawClient.HelloAsync(host, first);
        await using var renewing = await RawClient.HelloAsync(host, await test.Token("olga"));

        test.Time.Now += TimeSpan.FromHours(5);
        await using var late = await RawClient.HelloAsync(host, first);   // another connection of the account, with a token that expires in 3 hours
        Assert.AreEqual(3 * 3600, late.Hello.GetProperty("expires_in").GetInt64());
        var renewed = await renewing.AskAsync("""{"id": 1, "op": "renew"}""");
        Assert.AreEqual(8 * 3600, renewed.GetProperty("expires_in").GetInt64());
        Assert.AreEqual(Id("olga"), test.Engine.AccountOf(renewed.GetProperty("token").GetString()!));

        test.Time.Now += TimeSpan.FromHours(3);   // the first token expires
        foreach (var client in new[] { kept, late })
        {
            Assert.IsEmpty(await client.ClosedAsync());
            Assert.AreEqual((WebSocketCloseStatus)4401, client.CloseStatus);
        }
        Assert.IsFalse((await renewing.AskAsync(Signing.Ping(2))).TryGetProperty("refused", out _));

        test.Time.Now += TimeSpan.FromHours(4);   // 12 hours after the sign-in: the session ends 8 hours later
        renewed = await renewing.AskAsync("""{"id": 3, "op": "renew"}""");
        Assert.AreEqual(8 * 3600, renewed.GetProperty("expires_in").GetInt64());
        test.Time.Now += TimeSpan.FromHours(6);
        renewed = await renewing.AskAsync("""{"id": 4, "op": "renew"}""");
        Assert.AreEqual(2 * 3600, renewed.GetProperty("expires_in").GetInt64(), "a renewed token expires when the session ends");
        test.Time.Now += TimeSpan.FromHours(2);
        Assert.IsEmpty(await renewing.ClosedAsync());
        Assert.AreEqual((WebSocketCloseStatus)4401, renewing.CloseStatus);
    }

    [TestMethod]
    public async Task A_message_that_cannot_be_answered_closes_the_connection_with_4400()
    {
        var gate = new Gate();
        var test = await gate.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxRunning = 1 });
        var token = await test.Token("boss");
        string[] unanswerable =
        [
            "not JSON",
            """{"op": "ping"}""",
            """{"id": "1", "op": "ping"}""",
            """{"id": -1, "op": "ping"}""",
            """{"id": 1.5, "op": "ping"}""",
            """{"id": 9007199254740992, "op": "ping"}""",
            """{"id": 1, "id": 2, "op": "ping"}""",
            """[1, 2]""",
        ];
        foreach (var message in unanswerable)
        {
            await using var client = await RawClient.HelloAsync(host, token);
            await client.SendAsync(message);
            Assert.IsEmpty(await client.ClosedAsync(), message);
            Assert.AreEqual((WebSocketCloseStatus)4400, client.CloseStatus, message);
        }
        await using (var client = await RawClient.HelloAsync(host, token))
        {
            await client.SendAsync(Encoding.UTF8.GetBytes(Signing.Ping(1)), WebSocketMessageType.Binary);
            Assert.IsEmpty(await client.ClosedAsync());
            Assert.AreEqual((WebSocketCloseStatus)4400, client.CloseStatus, "a binary message");
        }
        await using (var client = await RawClient.HelloAsync(host, token))
        {
            Assert.IsFalse((await client.AskAsync("""{"id": 9007199254740991, "op": "ping"}""")).TryGetProperty("refused", out _), "the largest id");
            await client.SendAsync(Signing.Identify(5, "ra"));
            await gate.ReachedByAsync(1);
            await client.SendAsync(Signing.Identify(6, "ra"));   // waits
            await client.SendAsync(Signing.Ping(5));   // the id of a request that has not been answered
            Assert.AreEqual("cancelled Strom.Cancelled", (await client.AnswerAsync(6)).Refusal(), "the waiting request is cancelled, so the connection is closing");
            gate.Open();   // not before: once request 5 is answered, its id can be used again
            var owed = await client.ClosedAsync();
            Assert.AreEqual((WebSocketCloseStatus)4400, client.CloseStatus);
            Assert.HasCount(1, owed);
            Assert.AreEqual("cancelled Strom.Cancelled", owed[0].Refusal(), "the request that ran is cancelled, and answered before the close frame");
        }
    }

    [TestMethod]
    public async Task What_clients_send_is_read_strictly_and_nothing_of_it_is_written()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        var (ra, a, ga, a1, fresh) = (Id("ra"), Id("A"), Id("ga"), Id("a1"), Uuid.NewRandom());
        (string Request, string Refusal)[] cases =
        [
            // fields that the protocol does not define, or that are given twice
            ($$$"""{"id": 1, "op": "write", "writes": [], "extra": 1}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [], "writes": []}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Strom.Name", "value": "x", "extra": 1}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Strom.Name", "value": "x", "value": "y"}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Strom.Name"}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "not an id", "property": "Strom.Name", "value": "x"}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "sets", "node": "{{{ra}}}"}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "put", "node": "{{{ga}}}", "property": "Cctv.Channels", "key": "{{{a1}}}", "before": "{{{a1}}}", "after": "{{{a1}}}"}]}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "follow", "parts": [{"node": "{{{a}}}"}]}""", "malformed Strom.Malformed"),   // no longer an op: the copy is the whole view (G5)
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{ra}}}", "action": "Cctv.Identify", "argument": {}}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "search", "type": "Cctv.Recorder"}""", "malformed Strom.Malformed"),   // no longer an op: a client searches its copy
            ($$$"""{"id": 1, "op": "writes", "writes": []}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "describe", "extra": 1}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "op": "write", "writes": []}""", "malformed Strom.Malformed"),
            // fields of the wrong form, and fields that do not go together
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{ra}}}", "action": "Cctv.Identify", "arguments": []}""", "malformed Strom.Malformed"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "put", "node": "{{{ra}}}", "property": "Strom.Tags", "key": "k", "value": null}]}""", "malformed Strom.Malformed"),
            // members of values that their types do not declare, or that are given twice
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "create", "type": "Strom.Ambit", "parent": "{{{a}}}", "node": "{{{fresh}}}", "values": {"Strom.Name": "x", "Strom.Nmae": "y"}}]}""", "invalid Strom.NoProperty"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "create", "type": "Strom.Ambit", "parent": "{{{a}}}", "node": "{{{fresh}}}", "values": {"Strom.Name": "x", "Strom.Name": "y"}}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "put", "node": "{{{ra}}}", "property": "Strom.Tags", "key": "k", "value": {"value": "v", "colour": "red"}}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "put", "node": "{{{ra}}}", "property": "Strom.Tags", "key": "k", "value": {"value": "v", "value": "w"}}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{ra}}}", "action": "Cctv.Export", "arguments": {"Cctv.Exportd": ["{{{a1}}}"]}}""", "invalid Strom.NoProperty"),
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{ra}}}", "action": "Cctv.Export", "arguments": {"Cctv.Exported": ["{{{a1}}}"], "Cctv.Exported": []}}""", "invalid Strom.NoValue"),
            // names that no loaded module declares where the request uses them
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Cctv.host", "value": "x"}]}""", "invalid Strom.NoProperty"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{a}}}", "property": "Cctv.Host", "value": "x"}]}""", "invalid Strom.NoProperty"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "create", "type": "Strom.ambit", "parent": "{{{a}}}", "node": "{{{fresh}}}"}]}""", "invalid Strom.NoType"),
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{ra}}}", "action": "Cctv.identify"}""", "invalid Strom.NoAction"),
            ($$$"""{"id": 1, "op": "invoke", "node": "{{{a}}}", "action": "Cctv.Identify"}""", "invalid Strom.NoAction"),
            // values of the wrong type
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Cctv.Port", "value": "80"}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Cctv.Port", "value": 80.5}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Cctv.Host", "value": 5}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{ra}}}", "property": "Cctv.State", "value": "Sleeping"}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "put", "node": "{{{ga}}}", "property": "Cctv.Channels", "key": "not an id"}]}""", "invalid Strom.NoValue"),
            ($$$"""{"id": 1, "op": "write", "writes": [{"do": "create", "type": "Strom.Ambit", "parent": "{{{a}}}", "node": "{{{fresh}}}", "values": {"Strom.Name": ["x"]}}]}""", "invalid Strom.NoValue"),
        ];
        var sequence = test.Engine.Sequence;
        foreach (var (request, refusal) in cases)
            Assert.AreEqual(refusal, (await boss.AskAsync(request)).Refusal(), request);
        Assert.AreEqual(sequence, test.Engine.Sequence, "something was written");
        Assert.IsNull(test.Read().Find(fresh));

        // the same, written as the protocol specifies, succeeds
        var done = await boss.AskAsync($$$"""{"id": 2, "op": "write", "writes": [{"do": "create", "type": "Strom.Ambit", "parent": "{{{a}}}", "node": "{{{fresh}}}", "values": {"Strom.Name": "x", "Strom.Tags": {"k": {"value": "v", "description": null} } } }, {"do": "set", "node": "{{{ra}}}", "property": "Cctv.Port", "value": 8080}]}""");
        Assert.IsTrue(done.TryGetProperty("sequence", out _), done.ToString());
        Assert.AreEqual("x", test.Read().Get(fresh).Get(Core.Name));
        Assert.AreEqual(8080, test.Read().Get(ra).Get(Cctv.Port));
    }

    internal static async Task WaitAsync(Func<bool> condition, int milliseconds = 10_000)
    {
        for (var waited = 0; !condition(); waited += 5)
        {
            Assert.IsLessThan(milliseconds, waited, "waited in vain");
            await Task.Delay(5);
        }
    }
}
