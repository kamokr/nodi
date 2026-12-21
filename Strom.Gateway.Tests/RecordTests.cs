using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>
/// An action of ambits whose argument is as large as a test makes it, and whose handler does what the argument says:
/// <c>wait</c> waits until it is cancelled; <c>wait 300</c> waits 300 ms, and then writes; <c>fail</c> fails; and anything
/// else is refused once the handler has run.
/// </summary>
internal static class Echo
{
    public static readonly Permission Use = new("Echo.Use");
    public static readonly Property<string> Text = new("Echo.Text") { Required = true, MaxLength = 12 * 1024 };
    public static readonly Property<string> Said = new("Echo.Said");
    public static readonly NodeAction Say = new("Echo.Say", Use) { Arguments = [Text] };

    public static readonly Module Module = new("Echo")
    {
        Permissions = [Use],
        Extensions = [new Extension(Core.Ambit) { Read = Use, Manage = Use, Properties = [Said], Actions = [Say] }],
    };

    private static int _waiting;

    /// <summary>The handlers that have begun to wait so far, so that a test can cancel a request whose handler runs.</summary>
    public static int Waiting => Volatile.Read(ref _waiting);

    public static void LoadInto(Server server) => server.Load(Module).Handle(Say, async c =>
    {
        var text = c.Arguments.Get(Text)!;
        if (text == "fail")
            throw new InvalidOperationException("The device broke.");
        if (!text.StartsWith("wait", StringComparison.Ordinal))
            throw new Refused(Why.NotNow, "Echo.Later", "Not now.");
        Interlocked.Increment(ref _waiting);
        await Task.Delay(text == "wait" ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(int.Parse(text[5..], CultureInfo.InvariantCulture)), c.Cancelled);
        c.Scope.Set(c.Node.Id, Said, text);
    });

    /// <summary>An invocation of <see cref="Say"/> on site A.</summary>
    public static string Request(long id, string text) => $$$"""{"id": {{{id}}}, "op": "invoke", "node": "{{{Id("A")}}}", "action": "Echo.Say", "arguments": {"Echo.Text": "{{{text}}}"}}""";
}

/// <summary>G12: the records of writes and invocations.</summary>
[TestClass]
public sealed class RecordTests
{
    /// <summary>A request as its record holds it, before secrets are replaced: compact, as the Gateway writes it.</summary>
    private static string Compact(string json)
    {
        using var document = JsonDocument.Parse(json);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            document.RootElement.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Say(long id, char text) => Echo.Request(id, new string(text, 10 * 1024));

    [TestMethod]
    public async Task Each_write_and_invocation_has_one_record_with_the_address_no_secret_and_no_more_of_the_request_than_allowed()
    {
        var records = new ConcurrentQueue<RequestRecord>();
        var test = await TestServer.StartAsync(Echo.LoadInto);
        var stored = new ConcurrentDictionary<Uuid, long>();   // the commits of which the store was told with the id of a record
        var others = new ConcurrentQueue<long>();
        test.Store.Saving = commit =>
        {
            if (commit.Request is { } request)
                Assert.IsTrue(stored.TryAdd(request, commit.Number));
            else
                others.Enqueue(commit.Number);
            return Task.CompletedTask;
        };
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, MaxWrites = 3000, Recorded = records.Enqueue });
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        await using var olga = await RawClient.HelloAsync(host, await test.Token("olga"));
        await using var ada = await RawClient.HelloAsync(host, await test.Token("ada"));
        var (a, recorder) = (Id("A"), Uuid.NewRandom());
        var recorded = new List<(string Request, Uuid Account, DateTimeOffset Sent)>();
        async Task Send(RawClient client, string request, string account)
        {
            test.Time.Now += TimeSpan.FromSeconds(1);   // so that each has its own time of arrival
            recorded.Add((request, Id(account), test.Time.Now));
            await client.SendAsync(request);
        }
        async Task<JsonElement> Ask(RawClient client, string request, string account)
        {
            await Send(client, request, account);
            using var sent = JsonDocument.Parse(request);
            return await client.AnswerAsync(sent.RootElement.GetProperty("id").GetInt64());
        }

        var refusedValues = $$$"""{"id": 1, "op": "write", "writes": [{"do": "create", "type": "Cctv.Recorder", "parent": "{{{a}}}", "node": "{{{recorder}}}", "values": {"Cctv.Host": "10.9.9.9", "Cctv.Password": "device secret", "Cctv.Nope": "undeclared secret"}}]}""";
        Assert.AreEqual("invalid Strom.NoProperty", (await Ask(boss, refusedValues, "boss")).Refusal());
        var written = $$$"""{"id": 2, "op": "write", "writes": [{"do": "create", "type": "Cctv.Recorder", "parent": "{{{a}}}", "node": "{{{recorder}}}", "values": {"Cctv.Host": "10.9.9.9", "Cctv.Password": "device secret"}}, {"do": "set", "node": "{{{recorder}}}", "property": "Cctv.Password", "value": "another secret"}]}""";
        var committed = (await Ask(boss, written, "boss")).GetProperty("sequence").GetInt64();
        var invoked = $$$"""{"id": 3, "op": "invoke", "node": "{{{Id("gus")}}}", "action": "Strom.SetPassword", "arguments": {"Strom.NewPassword": "a new horse battery staple"}}""";
        Assert.IsTrue((await Ask(boss, invoked, "boss")).TryGetProperty("sequence", out _));
        var refusedWrite = $$$"""{"id": 4, "op": "write", "writes": [{"do": "put", "node": "{{{a}}}", "property": "Strom.Tags", "key": "k", "value": {"value": "{{{new string('t', 6 * 1024)}}}", "description": null}}]}""";
        Assert.AreEqual("forbidden Strom.Forbidden", (await Ask(olga, refusedWrite, "olga")).Refusal());
        Assert.AreEqual("forbidden Strom.Forbidden", (await Ask(olga, Say(5, 'o'), "olga")).Refusal(), "refused before its handler ran");
        Assert.AreEqual("not_now Echo.Later", (await Ask(ada, Say(6, 'e'), "ada")).Refusal(), "refused by its handler");

        // not recorded: the invocations of an action that is declared with Audit = false
        Assert.IsTrue((await boss.AskAsync($$$"""{"id": 25, "op": "invoke", "node": "{{{Id("a1")}}}", "action": "Cctv.Move"}""")).TryGetProperty("results", out _));
        Assert.AreEqual("forbidden Strom.Forbidden", (await olga.AskAsync($$$"""{"id": 26, "op": "invoke", "node": "{{{Id("a1")}}}", "action": "Cctv.Move"}""")).Refusal(), "refused ones are not recorded either");

        // nor what changes nothing, and what does not reach the kernel
        Assert.IsTrue((await boss.AskAsync($$$"""{"id": 7, "op": "form", "writes": [{"do": "set", "node": "{{{a}}}", "property": "Strom.Name", "value": "z"}]}""")).TryGetProperty("problems", out _));
        Assert.IsTrue((await boss.AskAsync($$$"""{"id": 8, "op": "action_form", "node": "{{{Id("gus")}}}", "action": "Strom.SetPassword", "arguments": {"Strom.NewPassword": "x"}}""")).TryGetProperty("arguments", out _));
        Assert.AreEqual("malformed Strom.Malformed", (await boss.AskAsync("""{"id": 11, "op": "write"}""")).Refusal());
        Assert.AreEqual("malformed Strom.Malformed", (await boss.AskAsync("""{"id": 12, "op": "invoke", "node": "nobody", "action": "Echo.Say"}""")).Refusal());
        string Expectations(long id, int count) => $$$"""{"id": {{{id}}}, "op": "write", "writes": [{{{string.Join(", ", Enumerable.Repeat($$"""{"do": "expect_nothing", "node": "{{a}}", "property": "Strom.Tags"}""", count))}}}]}""";
        Assert.AreEqual("invalid Strom.TooMany", (await boss.AskAsync(Expectations(13, 3001))).Refusal());

        var large = $$$"""{"id": 14, "op": "write", "writes": [{"do": "set", "node": "{{{Id("ra")}}}", "property": "Cctv.Username", "value": "{{{new string('a', 40_000)}}}"}, {"do": "set", "node": "{{{Id("rb")}}}", "property": "Cctv.Username", "value": "{{{new string('b', 30_000)}}}"}, {"do": "set", "node": "{{{recorder}}}", "property": "Cctv.Username", "value": "{{{new string('c', 20_000)}}}"}]}""";
        Assert.IsTrue((await Ask(boss, large, "boss")).TryGetProperty("sequence", out _));
        Assert.IsTrue((await Ask(boss, Expectations(15, 3000), "boss")).TryGetProperty("sequence", out _));
        var cleared = $$$"""{"id": 16, "op": "write", "writes": [{"do": "set", "node": "{{{recorder}}}", "property": "Cctv.Password", "value": null}]}""";
        Assert.IsTrue((await Ask(boss, cleared, "boss")).TryGetProperty("sequence", out _));
        var waiting = Echo.Waiting;
        await Send(ada, Echo.Request(17, "wait"), "ada");
        await ProtocolTests.WaitAsync(() => Echo.Waiting > waiting);   // a cancel that arrived before the handler would leave the kernel nothing to refuse, and so no record
        test.Time.Now += TimeSpan.FromSeconds(10);
        Assert.IsFalse((await ada.AskAsync("""{"id": 18, "op": "cancel", "request": 17}""")).TryGetProperty("refused", out _));
        Assert.AreEqual("cancelled Strom.Cancelled", (await ada.AnswerAsync(17)).Refusal(), "cancelled while its handler ran");
        Assert.AreEqual("failed Strom.Failed", (await Ask(ada, Echo.Request(19, "fail"), "ada")).Refusal());
        var tooLong = Echo.Request(20, new string('l', 13 * 1024));
        StringAssert.StartsWith((await Ask(ada, tooLong, "ada")).Refusal(), "invalid ", "refused before its handler ran");

        // requests that fit only once a second value is replaced, because the size that replaces the first takes bytes too:
        // with the first replaced, each is 3 bytes, or 1, larger than its record may be
        string Edge(int length) => $$$"""{"id": 21, "op": "write", "writes": [{"do": "set", "node": "{{{Id("ra")}}}", "property": "Cctv.Username", "value": "{{{new string('x', 65_500)}}}"}, {"do": "set", "node": "{{{Id("rb")}}}", "property": "Cctv.Username", "value": "{{{new string('y', length)}}}"}]}""";
        var y = 64 * 1024 - 4 - (Encoding.UTF8.GetByteCount(Compact(Edge(0))) - 65_504);
        Assert.IsLessThan(65_500, y, "x is replaced first");
        var edge = Edge(y);
        Assert.IsTrue((await Ask(boss, edge, "boss")).TryGetProperty("sequence", out _));
        var group = Uuid.NewRandom();
        string Listed(int length) => $$$"""{"id": 22, "op": "write", "writes": [{"do": "create", "type": "Cctv.Group", "parent": "{{{a}}}", "node": "{{{group}}}", "values": {"Strom.Name": "{{{new string('n', length)}}}", "Cctv.Channels": ["{{{Id("a1")}}}", "{{{new string('z', 5_000)}}}"]}}]}""";
        var n = 4 * 1024 - 5 - (Encoding.UTF8.GetByteCount(Compact(Listed(0))) - 5_004);
        var listed = Listed(n);
        StringAssert.StartsWith((await Ask(boss, listed, "boss")).Refusal(), "invalid ");

        // not recorded either: forms that the kernel refuses
        Assert.AreEqual("invalid Strom.NoProperty", (await boss.AskAsync(refusedValues.Replace("\"id\": 1, \"op\": \"write\"", "\"id\": 23, \"op\": \"form\""))).Refusal());
        Assert.AreEqual("forbidden Strom.Forbidden", (await olga.AskAsync(Say(24, 'f').Replace("\"op\": \"invoke\"", "\"op\": \"action_form\""))).Refusal(), "refused as its invocation would be (C1)");

        await ProtocolTests.WaitAsync(() => records.Count >= recorded.Count);
        await Task.Delay(100);
        var all = records.ToList();
        Assert.HasCount(recorded.Count, all, string.Join("\n", all.Select(r => $"{r.Why} {r.Name} {r.Size}")));
        for (var i = 0; i < all.Count; i++)
        {
            Assert.AreEqual(recorded[i].Sent, all[i].Arrived, $"record {i + 1}");
            Assert.AreEqual(recorded[i].Sent + TimeSpan.FromSeconds(i == 9 ? 10 : 0), all[i].Ended, $"record {i + 1}");
            Assert.AreEqual(all[i].Name is null, all[i].Why is null, $"record {i + 1}");
            Assert.AreEqual(recorded[i].Account, all[i].Account, $"record {i + 1}");
            Assert.AreEqual(IPAddress.Loopback, all[i].Address, $"record {i + 1}");
            Assert.AreEqual(Encoding.UTF8.GetByteCount(recorded[i].Request), all[i].Size, $"record {i + 1}");
            Assert.IsFalse(all[i].Request?.Contains("secret") ?? false, $"record {i + 1} holds a secret");
            Assert.IsFalse(all[i].Request?.Contains("horse") ?? false, $"record {i + 1} holds a password");
        }

        Assert.HasCount(all.Count, all.Select(r => r.Id).Distinct().ToList());
        CollectionAssert.AreEquivalent(new[] { 1, 2, 6, 8, 12 }.Select(i => all[i].Id).ToList(), stored.Keys.ToList(), "the store is told which record belongs to each commit that is stored, and to no other");
        Assert.IsEmpty(others);

        Assert.AreEqual(("invalid", "Strom.NoProperty"), (all[0].Why, all[0].Name));
        Assert.AreEqual(Compact(refusedValues).Replace("\"device secret\"", "true").Replace("\"undeclared secret\"", "true"), all[0].Request, "a name that is not declared is treated as a secret");
        Assert.AreEqual((committed, (string?)null), (stored[all[1].Id], all[1].Why));
        Assert.AreEqual(Compact(written).Replace("\"device secret\"", "true").Replace("\"another secret\"", "true"), all[1].Request);
        Assert.IsNull(all[2].Why);
        Assert.AreEqual(Compact(invoked).Replace("\"a new horse battery staple\"", "true"), all[2].Request);

        Assert.AreEqual(("forbidden", "Strom.Forbidden"), (all[3].Why, all[3].Name));
        Assert.IsLessThanOrEqualTo(4 * 1024, Encoding.UTF8.GetByteCount(all[3].Request!), "a refused write");
        Assert.AreEqual(Compact(refusedWrite).Replace($"\"{new string('t', 6 * 1024)}\"", $"{6 * 1024 + 2}"), all[3].Request);
        Assert.AreEqual(("forbidden", "Strom.Forbidden"), (all[4].Why, all[4].Name));
        Assert.AreEqual(Compact(Say(5, 'o')).Replace($"\"{new string('o', 10 * 1024)}\"", $"{10 * 1024 + 2}"), all[4].Request, "an invocation refused before its handler ran");
        Assert.AreEqual(("not_now", "Echo.Later"), (all[5].Why, all[5].Name));
        Assert.AreEqual(Compact(Say(6, 'e')), all[5].Request, "an invocation whose handler ran is recorded in full");

        Assert.IsNull(all[6].Why);
        Assert.IsLessThanOrEqualTo(64 * 1024, Encoding.UTF8.GetByteCount(all[6].Request!));
        Assert.AreEqual(Compact(large).Replace($"\"{new string('a', 40_000)}\"", "40002"), all[6].Request, "the largest value is replaced first, and only as many as needed");
        Assert.IsNull(all[7].Why, "it succeeded, although it stored nothing");
        Assert.IsNull(all[7].Request, "a request that does not fit even so");

        Assert.IsNull(all[8].Why);
        Assert.AreEqual(Compact(cleared), all[8].Request, "a secret that is cleared is recorded as null");
        Assert.AreEqual(("cancelled", "Strom.Cancelled"), (all[9].Why, all[9].Name));
        Assert.AreEqual(Compact(Echo.Request(17, "wait")), all[9].Request);
        Assert.AreEqual(("failed", "Strom.Failed"), (all[10].Why, all[10].Name));
        Assert.AreEqual("invalid", all[11].Why);
        Assert.AreEqual(Compact(tooLong).Replace($"\"{new string('l', 13 * 1024)}\"", $"{13 * 1024 + 2}"), all[11].Request, "an invocation whose arguments are refused before its handler runs");

        Assert.IsNull(all[12].Why);
        Assert.AreEqual(Compact(edge).Replace($"\"{new string('x', 65_500)}\"", "65502").Replace($"\"{new string('y', y)}\"", $"{y + 2}"), all[12].Request, "the digits of a size count as well");
        Assert.AreEqual("invalid", all[13].Why);
        Assert.AreEqual(Compact(listed).Replace($"\"{new string('z', 5_000)}\"", "5002").Replace($"\"{new string('n', n)}\"", $"{n + 2}"), all[13].Request, "a comma before a value is not the value's");
    }
}
