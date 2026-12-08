using System.Net.WebSockets;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>G10: what each connection can hold and cost.</summary>
[TestClass]
public sealed class LimitTests
{
    private static GatewaySettings Small => new()
    {
        TrustedProxies = GatewayHost.Loopback,
        MaxMessageBytes = 64 * 1024,
        MaxWrites = 3,
        MaxParts = 2,
        MaxRunning = 2,
        MaxWaiting = 2,
        MaxWaitingBytes = 4 * 1024,
    };

    private static string Creates(long id, int count) => $$$"""{"id": {{{id}}}, "op": "write", "writes": [{{{string.Join(", ", Enumerable.Range(0, count).Select(_ => $$$"""{"do": "create", "type": "Strom.Ambit", "parent": "{{{Id("A")}}}", "node": "{{{Uuid.NewRandom()}}}", "values": {"Strom.Name": "x"}}"""))}}}]}""";

    /// <summary>A <c>ping</c> of exactly this many bytes, which the Gateway refuses as malformed once it has read it, because of the padding.</summary>
    private static string Padded(long id, int size)
    {
        var (start, end) = ($$$"""{"id": {{{id}}}, "op": "ping", "padding": """ + "\"", "\"}");
        return start + new string('x', size - start.Length - end.Length) + end;
    }

    private static string Search(long id, string type) => $$$"""{"id": {{{id}}}, "op": "search", "type": "{{{type}}}"}""";

    [TestMethod]
    public async Task Beyond_the_limits_on_writes_parts_and_properties_a_request_is_refused_and_beyond_the_size_the_connection_is_closed()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, Small);
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        var sequence = test.Engine.Sequence;
        Assert.AreEqual("invalid Strom.TooMany", (await boss.AskAsync(Creates(1, 4))).Refusal());
        Assert.AreEqual("invalid Strom.TooMany", (await boss.AskAsync(Creates(2, 4).Replace("\"write\"", "\"form\""))).Refusal());
        Assert.AreEqual(sequence, test.Engine.Sequence);
        var form = await boss.AskAsync(Creates(3, 3).Replace("\"write\"", "\"form\""));
        Assert.AreEqual(0, form.GetProperty("problems").GetArrayLength(), form.ToString());
        var facts = form.GetProperty("facts").EnumerateArray().ToList();
        Assert.AreEqual(3, facts.Select(f => f[0].GetString()).Distinct().Count(), "a form shows the nodes that it creates");
        Assert.AreEqual(3, facts.Count(f => f[1].GetString() == "Strom.Name" && f[3].GetString() == "x"));
        Assert.IsTrue((await boss.AskAsync(Creates(4, 3))).TryGetProperty("sequence", out _));

        var (a, b, ra) = (Id("A"), Id("B"), Id("ra"));
        Assert.AreEqual("invalid Strom.TooMany", (await boss.AskAsync($$$"""{"id": 5, "op": "follow", "parts": [{"node": "{{{a}}}"}, {"node": "{{{b}}}"}, {"node": "{{{ra}}}"}]}""")).Refusal());
        Assert.AreEqual("invalid Strom.TooMany", (await boss.AskAsync($$$"""{"id": 6, "op": "follow", "parts": [{"node": "{{{a}}}", "properties": ["Strom.Name", "Strom.Tags", "Cctv.Retention"]}]}""")).Refusal());
        Assert.IsTrue((await boss.AskAsync($$$"""{"id": 7, "op": "follow", "parts": [{"node": "{{{a}}}", "properties": ["Strom.Name", "Strom.Tags"]}, {"node": "{{{b}}}"}]}""")).TryGetProperty("sequence", out _));

        Assert.AreEqual("malformed Strom.Malformed", (await boss.AskAsync(Padded(8, 64 * 1024))).Refusal(), "a message of the largest size is read");
        await boss.SendAsync(Padded(9, 64 * 1024 + 1));
        await boss.ClosedAsync();
        Assert.AreEqual(WebSocketCloseStatus.MessageTooBig, boss.CloseStatus);
    }

    [TestMethod]
    public async Task Requests_beyond_those_that_run_wait_in_order_and_beyond_those_are_refused_while_ping_and_cancel_are_handled_at_once()
    {
        var gate = new Gate();
        var test = await gate.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, Small);
        await using var ada = await RawClient.HelloAsync(host, await test.Token("ada"));
        await ada.SendAsync(Signing.Identify(1, "ra"));
        await ada.SendAsync(Signing.Identify(2, "ra"));
        await gate.ReachedByAsync(2);
        await ada.SendAsync(Signing.Identify(3, "ra"));   // waits
        await ada.SendAsync(Signing.Identify(4, "ra"));   // waits
        Assert.AreEqual("not_now Strom.TooManyRequests", (await ada.AskAsync(Signing.Identify(5, "ra"))).Refusal());
        Assert.IsFalse((await ada.AskAsync(Signing.Ping(6))).TryGetProperty("refused", out _), "a ping while requests run and wait");
        Assert.IsFalse((await ada.AskAsync("""{"id": 7, "op": "cancel", "request": 3}""")).TryGetProperty("refused", out _));
        Assert.AreEqual("cancelled Strom.Cancelled", (await ada.AnswerAsync(3)).Refusal(), "a waiting request that is cancelled");
        await ada.SendAsync(Signing.Identify(8, "ra"));   // waits, in place of 3
        Assert.AreEqual("not_now Strom.TooManyRequests", (await ada.AskAsync(Signing.Identify(9, "ra"))).Refusal());
        Assert.IsFalse((await ada.AskAsync("""{"id": 10, "op": "cancel", "request": 1}""")).TryGetProperty("refused", out _));
        Assert.IsFalse((await ada.AskAsync("""{"id": 11, "op": "cancel", "request": 12345}""")).TryGetProperty("refused", out _), "a cancel of what never was");
        Assert.IsFalse((await ada.AskAsync("""{"id": 12, "op": "cancel", "request": 0}""")).TryGetProperty("refused", out _), "a cancel of the hello, which was answered");
        Assert.AreEqual(2, gate.Reached, "a waiting request ran");

        gate.Open();
        Assert.AreEqual("cancelled Strom.Cancelled", (await ada.AnswerAsync(1)).Refusal(), "a running request, cancelled before its commit started");
        foreach (var id in new[] { 2, 4, 8 })
            Assert.IsTrue((await ada.AnswerAsync(id)).TryGetProperty("sequence", out _), $"request {id}");
        Assert.AreEqual(4, gate.Reached);
    }

    [TestMethod]
    public async Task What_waits_is_limited_by_its_bytes_as_well()
    {
        var test = await TestServer.StartAsync(Echo.LoadInto);
        await using var host = await GatewayHost.StartAsync(test.Engine, Small);
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        static string Username(long id, string recorder) => $$$"""{"id": {{{id}}}, "op": "write", "writes": [{"do": "set", "node": "{{{Id(recorder)}}}", "property": "Cctv.Username", "value": "{{{new string('u', 2500)}}}"}]}""";
        static string Cancel(long id, long request) => $$$"""{"id": {{{id}}}, "op": "cancel", "request": {{{request}}}}""";
        await boss.SendAsync(Echo.Request(1, "wait"));
        await boss.SendAsync(Echo.Request(2, "wait"));   // both run until they are cancelled
        await boss.SendAsync(Username(3, "ra"));          // waits: 2.5 KiB of 4
        Assert.AreEqual("not_now Strom.TooManyRequests", (await boss.AskAsync(Username(4, "rb"))).Refusal(), "5 KiB would wait");

        await boss.AskAsync(Cancel(5, 3));
        Assert.AreEqual("cancelled Strom.Cancelled", (await boss.AnswerAsync(3)).Refusal());
        await boss.SendAsync(Username(6, "rb"));
        await boss.AskAsync(Signing.Ping(7));
        Assert.IsFalse(boss.Answered(6), "a cancelled request leaves its room to others");

        await boss.AskAsync(Cancel(8, 1));
        Assert.AreEqual("cancelled Strom.Cancelled", (await boss.AnswerAsync(1)).Refusal());
        Assert.IsTrue((await boss.AnswerAsync(6)).TryGetProperty("sequence", out _), "6 ran in the place of 1");
        await boss.SendAsync(Echo.Request(9, "wait"));   // runs, beside 2
        await boss.SendAsync(Username(10, "ra"));
        await boss.AskAsync(Signing.Ping(11));
        Assert.IsFalse(boss.Answered(10), "a request that ran leaves its room to others");

        await boss.AskAsync(Cancel(12, 2));
        Assert.IsTrue((await boss.AnswerAsync(10)).TryGetProperty("sequence", out _));
        await boss.AskAsync(Cancel(13, 9));
        Assert.AreEqual("cancelled Strom.Cancelled", (await boss.AnswerAsync(9)).Refusal());
    }

    [TestMethod]
    public async Task A_client_that_does_not_read_its_answers_is_disconnected()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxUnsentBytes = 256 * 1024, MaxRunning = 1 });   // so that requests wait when the Gateway decides

        // one that reads them is never disconnected, however many it has had
        await using (var reading = await RawClient.HelloAsync(host, await test.Token("boss")))
        {
            for (var id = 1; id <= 1500; id++)
                Assert.IsTrue((await reading.AskAsync(Search(id, "Strom.Account"))).TryGetProperty("nodes", out _));
            Assert.IsGreaterThan(256 * 1024, reading.LastSize * 1500L);
        }
        await ProtocolTests.WaitAsync(() => host.Gateway.Connections == 0);

        // it reads again once the Gateway has decided: the answers that were on their way, then the close frame
        await using (var boss = await RawClient.HelloAsync(host, await test.Token("boss")))
        {
            var sent = 0;
            for (; host.Gateway.Closing.Single() is null; sent++)
            {
                Assert.IsLessThan(2_000_000, sent, "the answers never waited");
                await boss.SendAsync(Search(sent + 1, "Strom.Account"));
            }
            Assert.AreEqual(WebSocketCloseStatus.PolicyViolation, host.Gateway.Closing.Single());
            var read = await boss.ClosedAsync();
            Assert.AreEqual(WebSocketCloseStatus.PolicyViolation, boss.CloseStatus);
            Assert.IsLessThan(sent, read.Count, "the answers that waited are dropped");
            Assert.IsFalse(read.Any(m => m.Refusal() == "cancelled Strom.Cancelled"), "an answer that came after the decision: of a request that waited, and was cancelled by it");
            Console.WriteLine($"{sent} sent, {read.Count} read");
        }
        await ProtocolTests.WaitAsync(() => host.Gateway.Connections == 0);

        // it never reads again: aborted when the close has taken too long
        await using var olga = await RawClient.HelloAsync(host, await test.Token("olga"));
        for (var sent = 0; host.Gateway.Closing.Single() is null; sent++)
        {
            Assert.IsLessThan(2_000_000, sent, "the answers never waited");
            await olga.SendAsync(Search(sent + 1, "Strom.Ambit"));
        }
        test.Time.Now += TimeSpan.FromSeconds(9);
        await Task.Delay(200);
        Assert.AreEqual(1, host.Gateway.Connections, "aborted before its time");
        test.Time.Now += TimeSpan.FromSeconds(1);
        await ProtocolTests.WaitAsync(() => host.Gateway.Connections == 0);
    }
}
