using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>G1 and G2: the endpoints and the client's address; and how connections end: when the server stops, when the Gateway or the client closes them, and when nothing arrives (G11).</summary>
[TestClass]
public sealed class EndpointTests
{
    private static string SignIn(string login, string password) => JsonSerializer.Serialize(new { login, password });

    private static async Task<(HttpStatusCode Status, string Body, string? RetryAfter)> PostAsync(HttpClient http, string path, HttpContent content, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (forwardedFor is not null)
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.TryGetValues("Retry-After", out var after) ? after.Single() : null);
    }

    private static Task<(HttpStatusCode Status, string Body, string? RetryAfter)> SignInAsync(HttpClient http, string body, string? forwardedFor = null)
        => PostAsync(http, "sign-in", new StringContent(body, Encoding.UTF8, "application/json"), forwardedFor);

    /// <summary>The first problem of a refusal that answers no request: its why and name.</summary>
    private static string Refusal(string body)
    {
        using var document = JsonDocument.Parse(body);
        Assert.IsFalse(document.RootElement.TryGetProperty("id", out _), body);
        return document.RootElement.Clone().Refusal();
    }

    /// <summary>The <c>retry_after</c> of a refusal, as text: <c>null</c> where it has none.</summary>
    private static string RetryAfter(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("retry_after").GetRawText();
    }

    /// <summary>A body whose length the client does not say in advance.</summary>
    private sealed class Chunked(byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [TestMethod]
    public async Task Sign_in_answers_with_the_status_and_body_that_G1_gives_for_each_outcome()
    {
        var test = await TestServer.StartAsync(signIn: Quick with { Hashing = 1 });
        await test.Do(null, s => s.Set(Id("tom"), Core.Enabled, false));
        await using var host = await GatewayHost.StartAsync(test.Engine);
        using var http = host.Http();
        test.Time.Now += TimeSpan.FromMilliseconds(500);   // a token expires on a whole second, so one made now has 8 hours less half a second

        var (status, body, retryAfter) = await SignInAsync(http, SignIn("olga", Passphrase), "198.51.100.1");
        Assert.AreEqual(HttpStatusCode.OK, status, body);
        using (var document = JsonDocument.Parse(body))
        {
            CollectionAssert.AreEqual(new[] { "token", "expires_in" }, document.RootElement.EnumerateObject().Select(m => m.Name).ToArray());
            Assert.AreEqual(8 * 3600 - 1, document.RootElement.GetProperty("expires_in").GetInt64(), "whole seconds");
            Assert.AreEqual(Id("olga"), test.Engine.AccountOf(document.RootElement.GetProperty("token").GetString()!));
        }
        Assert.IsNull(retryAfter);
        Assert.AreEqual(IPAddress.Parse("198.51.100.1"), test.Records.Last().Address, "the address that the trusted proxy forwarded (G2)");

        foreach (var malformed in new[]
        {
            "", "not json", "[]", "null", """{"login": "olga"}""", """{"password": "x"}""", """{"login": "olga", "password": "x", "more": 1}""",
            """{"login": "olga", "password": 5}""", """{"login": null, "password": "x"}""", """{"login": "olga", "login": "olga", "password": "x"}""",
            """{"Login": "olga", "password": "x"}""", """{"login": "olga", "password": "x"} {}""",
        })
        {
            (status, body, _) = await SignInAsync(http, malformed);
            Assert.AreEqual(HttpStatusCode.BadRequest, status, malformed);
            Assert.AreEqual("malformed Strom.Malformed", Refusal(body), malformed);
        }

        var failed = new List<string>();
        foreach (var (login, password) in new[] { ("olga", "wrong"), ("nobody", Passphrase), ("tom", Passphrase) })
        {
            (status, body, retryAfter) = await SignInAsync(http, SignIn(login, password));
            Assert.AreEqual(HttpStatusCode.Unauthorized, status, login);
            Assert.AreEqual("forbidden Strom.NotSignedIn", Refusal(body), login);
            Assert.IsNull(retryAfter);
            Assert.AreEqual("null", RetryAfter(body));
            failed.Add(body);
        }
        Assert.HasCount(1, failed.Distinct(), "every failed attempt has the same body (L2)");

        var largest = SignIn("olga", "");
        largest = SignIn("olga", new string('p', 16 * 1024 - largest.Length));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await SignInAsync(http, largest)).Status, "16 KiB are read");
        (status, body, _) = await SignInAsync(http, largest.Replace("\"password\":\"", "\"password\":\"p"));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.AreEqual("malformed Strom.Malformed", Refusal(body));
        (status, body, _) = await PostAsync(http, "sign-in", new Chunked(Encoding.UTF8.GetBytes(largest.Replace("\"password\":\"", "\"password\":\"p"))));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, status, "without a length");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await PostAsync(http, "sign-in", new Chunked(Encoding.UTF8.GetBytes(largest)))).Status, "16 KiB without a length");

        for (var i = 0; i < 5; i++)
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await SignInAsync(http, SignIn("max", "wrong"), "198.51.100.2")).Status);
        (status, body, retryAfter) = await SignInAsync(http, SignIn("max", Passphrase), "198.51.100.2");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, status, "5 failures in a row refuse for a second (L5)");
        Assert.AreEqual("not_now Strom.Throttled", Refusal(body));
        Assert.AreEqual("1", retryAfter);
        Assert.AreEqual("1", RetryAfter(body));
        Assert.AreEqual(HttpStatusCode.OK, (await SignInAsync(http, SignIn("max", Passphrase), "198.51.100.3")).Status, "from another address");

        var hashing = test.Engine.SignIns.Hashing;
        var open = new TaskCompletionSource();
        var held = Enumerable.Range(0, 1 + Hashing.MostWaiting).Select(_ => hashing.Run(() => open.Task.Wait(TimeSpan.FromSeconds(30)), first: true)).ToList();
        (status, body, retryAfter) = await SignInAsync(http, SignIn("olga", Passphrase), "198.51.100.4");
        open.SetResult();
        await Task.WhenAll(held);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, status, "100 attempts wait to be hashed (L6)");
        Assert.AreEqual("not_now Strom.Busy", Refusal(body));
        Assert.IsTrue(long.TryParse(retryAfter, out var seconds) && seconds > 0, retryAfter);
        Assert.AreEqual(retryAfter, RetryAfter(body));
        Assert.AreEqual(HttpStatusCode.OK, (await SignInAsync(http, SignIn("olga", Passphrase), "198.51.100.4")).Status);
    }

    [TestMethod]
    public async Task The_Gateway_serves_HTTPS_and_plain_HTTP_only_from_a_trusted_proxy()
    {
        var test = await TestServer.StartAsync();

        await using (var untrusting = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = [] }))
        {
            using var http = untrusting.Http();
            Assert.AreEqual(HttpStatusCode.Forbidden, (await SignInAsync(http, SignIn("olga", Passphrase))).Status);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await http.GetAsync("health")).StatusCode);
            using var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            await Assert.ThrowsExactlyAsync<WebSocketException>(() => socket.ConnectAsync(new UriBuilder(untrusting.Address) { Scheme = "ws", Path = "/connect" }.Uri, CancellationToken.None));
            Assert.AreEqual(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        }
        Assert.IsEmpty(test.Records, "a password that came over plain HTTP was handed on");

        await using var secure = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = [] }, GatewayHost.SelfSigned());
        StringAssert.StartsWith(secure.Address.ToString(), "https://");
        using (var http = secure.Http())
        {
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("health")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await SignInAsync(http, SignIn("olga", Passphrase), "198.51.100.1")).Status);
            Assert.AreEqual(IPAddress.Loopback, test.Records.Last().Address, "X-Forwarded-For from a client that is no trusted proxy (G2)");
        }

        // the library, over wss://
        var server = secure.Server(test.Engine);
        var signedIn = await StromClient.SignInAsync(server, "boss", Passphrase);
        await using var boss = await StromClient.ConnectAsync(server, signedIn.Token);
        await boss.FollowAsync([new Part(Id("A")) { Depth = 1 }]);
        var sequence = await boss.WriteAsync(w => w.Set(Id("A"), Core.Name, "Site A over TLS"));
        Assert.IsGreaterThanOrEqualTo(sequence, boss.Sequence);
        Assert.AreEqual("Site A over TLS", boss.Copy.Get(Id("A")).Get(Core.Name));
        await using var raw = await RawClient.HelloAsync(secure, await test.Token("olga"));
        Assert.IsFalse((await raw.AskAsync(Signing.Ping(1))).TryGetProperty("refused", out _));
    }

    [TestMethod]
    public void The_client_address_is_the_first_from_the_right_that_no_trusted_proxy_has()
    {
        var gateway = new Gateway(null!, new GatewaySettings { TrustedProxies = [IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("fd00::/8")] });
        string Of(string remote, params string[] forwardedFor)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            if (forwardedFor.Length > 0)
                context.Request.Headers["X-Forwarded-For"] = new StringValues(forwardedFor);
            return gateway.ClientAddress(context).ToString();
        }

        Assert.AreEqual("203.0.113.5", Of("203.0.113.5", "198.51.100.1"), "from a client that is no trusted proxy, the header is ignored");
        Assert.AreEqual("10.0.0.1", Of("10.0.0.1"), "a trusted proxy that forwards nothing");
        Assert.AreEqual("198.51.100.1", Of("10.0.0.1", "198.51.100.1"));
        Assert.AreEqual("198.51.100.1", Of("10.0.0.1", "192.0.2.66, 198.51.100.1, 10.0.0.2"), "entries further left may be the client's own");
        Assert.AreEqual("10.0.0.3", Of("10.0.0.1", "10.0.0.3, 10.0.0.2"), "all trusted: the leftmost");
        Assert.AreEqual("198.51.100.1", Of("10.0.0.1", "192.0.2.66", "198.51.100.1, 10.0.0.2"), "several header lines, read as one list");
        Assert.AreEqual("198.51.100.1", Of("10.0.0.1", "198.51.100.1,, 10.0.0.2"), "an empty entry");
        Assert.AreEqual("198.51.100.1", Of("10.0.0.1", "198.51.100.1:5000"), "with a port");
        Assert.AreEqual("2001:db8::1", Of("10.0.0.1", "[2001:db8::1]:443"));
        Assert.AreEqual("2001:db8::1", Of("fd00::1", "2001:db8::1, fd00::2"));
        Assert.AreEqual("198.51.100.1", Of("::ffff:10.0.0.1", "::ffff:198.51.100.1"), "IPv4 addresses written as IPv6");
        Assert.AreEqual("10.0.0.2", Of("10.0.0.1", "198.51.100.1, unknown, 10.0.0.2"), "what is not an address ends the walk");
        Assert.AreEqual("10.0.0.1", Of("10.0.0.1", "unknown"));
    }

    [TestMethod]
    public async Task Health_is_200_while_the_Gateway_admits_clients_and_503_before_and_while_it_stops()
    {
        var test = await TestServer.StartAsync();
        var gateway = new Gateway(test.Engine, new GatewaySettings { TrustedProxies = GatewayHost.Loopback });
        async Task<int> HealthAsync()
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            await gateway.HealthAsync(context);
            return context.Response.StatusCode;
        }
        Assert.AreEqual(503, await HealthAsync(), "before it starts");
        gateway.Start();
        Assert.AreEqual(200, await HealthAsync());
        await gateway.StopAsync();
        Assert.AreEqual(503, await HealthAsync(), "once it stops");
        gateway.Start();
        Assert.AreEqual(503, await HealthAsync(), "a Gateway that stopped does not start again");

        await using var host = await GatewayHost.StartAsync(test.Engine);
        using var http = host.Http();
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("health")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync("connect")).StatusCode, "not an upgrade");
        await host.Gateway.StopAsync();
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("health")).StatusCode);
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsExactlyAsync<WebSocketException>(() => socket.ConnectAsync(new UriBuilder(host.Address) { Scheme = "ws", Path = "/connect" }.Uri, CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, socket.HttpStatusCode);
    }

    [TestMethod]
    public async Task When_the_server_stops_each_connection_is_closed_with_1001_after_the_answers_that_it_was_owed()
    {
        var gate = new Gate();
        var test = await gate.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxRunning = 1 });
        await using var ada = await RawClient.HelloAsync(host, await test.Token("ada"));
        await using var idle = await RawClient.HelloAsync(host, await test.Token("olga"));
        await ada.SendAsync(Signing.Identify(1, "ra"));
        await gate.ReachedByAsync(1);
        await ada.SendAsync(Signing.Identify(2, "ra"));   // waits
        Assert.IsFalse((await ada.AskAsync(Signing.Ping(3))).TryGetProperty("refused", out _));

        var stopping = host.Gateway.StopAsync();
        Assert.IsEmpty(await idle.ClosedAsync());
        Assert.AreEqual(WebSocketCloseStatus.EndpointUnavailable, idle.CloseStatus);
        Assert.AreEqual("cancelled Strom.Cancelled", (await ada.AnswerAsync(2)).Refusal(), "a waiting request");
        await Task.Delay(50);
        Assert.IsFalse(stopping.IsCompleted, "a running request is owed its answer");
        Assert.AreEqual(WebSocketState.Open, ada.State);
        gate.Open();
        Assert.AreEqual("cancelled Strom.Cancelled", (await ada.AnswerAsync(1)).Refusal(), "a running request whose commit had not started");
        Assert.IsEmpty(await ada.ClosedAsync());
        Assert.AreEqual(WebSocketCloseStatus.EndpointUnavailable, ada.CloseStatus);
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(0, host.Gateway.Connections);
    }

    [TestMethod]
    public async Task Of_the_requests_on_a_lost_connection_those_whose_commits_have_not_started_are_cancelled()
    {
        var test = await TestServer.StartAsync(Echo.LoadInto);
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxRunning = 1 });
        await using var proxy = new Proxy(host.Port);
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"), proxy.Port);
        var sequence = test.Engine.Sequence;
        await boss.SendAsync(Echo.Request(1, "wait 300"));   // runs, and writes after 300 ms
        await boss.SendAsync($$$"""{"id": 2, "op": "write", "writes": [{"do": "set", "node": "{{{Id("A")}}}", "property": "Strom.Name", "value": "lost"}]}""");   // waits
        Assert.IsFalse((await boss.AskAsync(Signing.Ping(3))).TryGetProperty("refused", out _));
        Assert.IsTrue(proxy.DropOne(new Random(1)));
        await ProtocolTests.WaitAsync(() => host.Gateway.Connections == 0);
        await Task.Delay(600);
        Assert.AreEqual(sequence, test.Engine.Sequence, "a request on the lost connection committed");
        Assert.AreEqual("Site A", test.Read().Get(Id("A")).Get(Core.Name));
    }

    [TestMethod]
    public async Task A_client_that_closes_the_connection_is_treated_as_one_that_lost_it_and_its_close_frame_is_answered_with_1000()
    {
        var test = await TestServer.StartAsync(Echo.LoadInto);
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxRunning = 1 });
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        var sequence = test.Engine.Sequence;
        await boss.SendAsync(Echo.Request(1, "wait 300"));   // runs, and writes after 300 ms
        await boss.SendAsync($$$"""{"id": 2, "op": "write", "writes": [{"do": "set", "node": "{{{Id("A")}}}", "property": "Strom.Name", "value": "closed"}]}""");   // waits
        Assert.IsFalse((await boss.AskAsync(Signing.Ping(3))).TryGetProperty("refused", out _));
        await boss.CloseOutputAsync();
        Assert.IsEmpty(await boss.ClosedAsync(), "the Gateway sent something after the client's close frame");
        Assert.AreEqual(WebSocketCloseStatus.NormalClosure, boss.CloseStatus);
        await ProtocolTests.WaitAsync(() => host.Gateway.Connections == 0);
        await Task.Delay(600);
        Assert.AreEqual(sequence, test.Engine.Sequence, "a request on the closed connection committed");
        Assert.AreEqual("Site A", test.Read().Get(Id("A")).Get(Core.Name));
    }

    [TestMethod]
    public async Task Once_the_Gateway_has_decided_to_close_a_connection_it_reads_what_arrives_but_neither_handles_nor_answers_it()
    {
        var gate = new Gate();
        var test = await gate.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var ada = await RawClient.HelloAsync(host, await test.Token("ada"));
        await ada.SendAsync(Signing.Identify(1, "ra"));
        await gate.ReachedByAsync(1);
        await test.SetPassword("boss", "ada");   // the token is no longer valid: the Gateway closes the connection after the answer of 1
        await ProtocolTests.WaitAsync(() => host.Gateway.Closing is [Codes.NotSignedIn]);
        await ada.SendAsync(Signing.Ping(2));
        await ada.SendAsync("not json");
        gate.Open();
        var owed = await ada.ClosedAsync();
        Assert.HasCount(1, owed, string.Join(", ", owed));
        Assert.AreEqual(1, owed[0].GetProperty("id").GetInt64());
        Assert.AreEqual((WebSocketCloseStatus)4401, ada.CloseStatus, "what arrived after the decision changed the close");
    }

    [TestMethod]
    public async Task A_connection_on_which_nothing_arrives_is_aborted_and_one_that_answers_pings_is_kept()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new()
        {
            TrustedProxies = GatewayHost.Loopback, PingInterval = TimeSpan.FromMilliseconds(200), SilenceTimeout = TimeSpan.FromMilliseconds(1000),
        });
        await using var silent = await RawClient.HelloAsync(host, await test.Token("olga"));   // reads nothing more, and so answers no ping frame
        await using var alive = await RawClient.HelloAsync(host, await test.Token("max"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var id = 1; host.Gateway.Connections > 1; id++)
        {
            Assert.IsLessThan(5_000, watch.ElapsedMilliseconds, "the silent connection is kept");
            Assert.IsFalse((await alive.AskAsync(Signing.Ping(id))).TryGetProperty("refused", out _));
            await Task.Delay(50);
        }
        Assert.IsGreaterThanOrEqualTo(700, watch.ElapsedMilliseconds, "aborted before the silence was long enough");
        for (var id = 1000; watch.ElapsedMilliseconds < 3_000; id++)
        {
            Assert.IsFalse((await alive.AskAsync(Signing.Ping(id))).TryGetProperty("refused", out _));
            await Task.Delay(50);
        }
        Assert.AreEqual(1, host.Gateway.Connections, "a connection that answers ping frames is kept");
    }
}
