using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>The operation <c>log</c>, and the entries of what clients do (Audit's E2, E5 and E9).</summary>
[TestClass]
public sealed class LogTests
{
    /// <summary>A server in a file, whose Gateway and sign-in store their records in it, as <c>Nodi.Hosting</c> arranges.</summary>
    private sealed class LoggedHost : IAsyncDisposable
    {
        private readonly string _folder;
        private readonly SqliteStore _store;

        private LoggedHost(string folder, byte[] key, SqliteStore store, Engine engine, GatewayHost host, ConcurrentQueue<RequestRecord> records)
            => (_folder, Key, _store, Engine, Host, Records) = (folder, key, store, engine, host, records);

        public byte[] Key { get; }
        public Engine Engine { get; }

        /// <summary>The files of the store, in the folder next to the database (P9).</summary>
        public string[] Files => Directory.GetFiles(Path.Combine(_folder, "nodi.db-files"), "*", SearchOption.AllDirectories);
        public GatewayHost Host { get; }

        /// <summary>The records of requests, in the order in which the Gateway made them.</summary>
        public ConcurrentQueue<RequestRecord> Records { get; }

        public static async Task<LoggedHost> StartAsync(string? folder = null, byte[]? key = null, Action<Server>? modules = null)
        {
            var isNew = folder is null;
            folder ??= Directory.CreateTempSubdirectory("nodi-").FullName;
            key ??= RandomNumberGenerator.GetBytes(32);
            var store = await SqliteStore.OpenAsync(Path.Combine(folder, "nodi.db"), [key]);
            var server = new Server(store) { SignIn = Quick with { TokenKey = store.TokenKey, Recorded = store.Add } };
            Cctv.LoadInto(server);
            Echo.LoadInto(server);
            modules?.Invoke(server);
            var engine = await server.StartAsync();
            if (isNew)
            {
                await engine.DoAsync(s =>
                {
                    Fill(s);
                    AddAccount(s, "root", "auditor", "amy", ["root"], Core.Audit.Name);
                    AddAccount(s, "root", "auditor of a", "abe", ["A"], Core.Audit.Name);
                });
            }
            var records = new ConcurrentQueue<RequestRecord>();
            var host = await GatewayHost.StartAsync(engine, new()
            {
                TrustedProxies = GatewayHost.Loopback,
                Recorded = record =>
                {
                    store.Add(record);
                    records.Enqueue(record);
                },
            });
            return new(folder, key, store, engine, host, records);
        }

        public async Task<RawClient> HelloAsync(string login) => await RawClient.HelloAsync(Host, (await Engine.SignInAsync(login, Passphrase, IPAddress.Loopback)).Token);

        /// <summary>Stops the server. What was waiting is then in the file.</summary>
        /// <returns>The folder of the file.</returns>
        public async Task<string> StopAsync()
        {
            await Host.DisposeAsync();
            await _store.DisposeAsync();
            return _folder;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static string[] Requests(IEnumerable<RequestRecord> records) => [.. records.Select(r => $"{NameOf(r.Account)} {r.Request} {r.Name}".TrimEnd())];

    [TestMethod]
    public async Task A_search_is_recorded_when_it_starts_and_whenever_the_connection_does_not_have_it()
    {
        await using var host = await LoggedHost.StartAsync();
        for (var i = 0; i < 30; i++)
            await host.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001 + i));
        await using var amy = await host.HelloAsync("amy");
        await using var other = await host.HelloAsync("amy");
        await using var olga = await host.HelloAsync("olga");
        var expected = new List<string>();
        void Recorded(string account, string request, string name = "") => expected.Add($"{account} {request.Replace(" ", "")} {name}".TrimEnd());
        static string Search(JsonElement answer) => answer.GetProperty("search").GetString()!;
        static List<long> Sequences(JsonElement answer) => [.. answer.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64())];
        static string Continue(long id, string search) => $$"""{"id": {{id}}, "op": "log", "search": "{{search}}"}""";

        // a search that starts, and its next pages
        var start = $$"""{"id": 1, "op": "log", "limit": 7, "node": "{{Id("ra")}}"}""";
        var first = await amy.AskAsync(start);
        Recorded("amy", start);
        var (id, numbers) = (Search(first), Sequences(first));
        Assert.HasCount(7, numbers);
        for (var i = 2; i <= 3; i++)
        {
            var page = await amy.AskAsync(Continue(i, id));
            Assert.AreEqual(id, Search(page));
            numbers.AddRange(Sequences(page));
        }
        CollectionAssert.AreEqual(Enumerable.Range(0, 21).Select(i => host.Engine.Sequence - i).ToList(), numbers);

        // on another connection of the same account, and an id that was never one
        foreach (var (client, request) in new[] { (other, Continue(1, id)), (amy, Continue(4, Id("nothing").ToString())) })
        {
            Assert.AreEqual("invalid Nodi.NoSearch", (await client.AskAsync(request)).Refusal());
            Recorded("amy", request, "Nodi.NoSearch");
        }

        // two requests at once receive different pages
        await amy.SendAsync(Continue(5, id));
        await amy.SendAsync(Continue(6, id));
        numbers.AddRange([.. Sequences(await amy.AnswerAsync(5)).Concat(Sequences(await amy.AnswerAsync(6))).OrderDescending()]);
        Assert.HasCount(31, numbers.Distinct().ToList(), "with the commit that created it");

        // and one that has ended
        var ended = Continue(7, id);
        Assert.AreEqual("invalid Nodi.NoSearch", (await amy.AskAsync(ended)).Refusal());
        Recorded("amy", ended, "Nodi.NoSearch");

        // without the permission
        Assert.AreEqual("forbidden Nodi.Forbidden", (await olga.AskAsync("""{"id": 1, "op": "log"}""")).Refusal());
        Recorded("olga", """{"id": 1, "op": "log"}""", "Nodi.Forbidden");

        // a client that opens more searches than allowed: the one that was used least recently is forgotten
        var open = new List<string>();
        for (var i = 0; i < 17; i++)
        {
            if (i == 16)
                _ = await amy.AskAsync(Continue(40, open[0]));
            var another = $$"""{"id": {{10 + i}}, "op": "log", "limit": 1}""";
            open.Add(Search(await amy.AskAsync(another)));
            Recorded("amy", another);
        }
        foreach (var i in Enumerable.Range(0, 17).Where(i => i != 1))
            Assert.AreEqual(open[i], Search(await amy.AskAsync(Continue(50 + i, open[i]))), $"search {i}");
        Assert.AreEqual("invalid Nodi.NoSearch", (await amy.AskAsync(Continue(70, open[1]))).Refusal());
        Recorded("amy", Continue(70, open[1]), "Nodi.NoSearch");

        // a search during which the permission is taken away is refused, and can continue when it is there again
        await host.Engine.DoAsync(s => s.Remove(Id("auditor"), Core.Nodes, Core.RootId));
        Assert.AreEqual("forbidden Nodi.Forbidden", (await amy.AskAsync(Continue(71, open[16]))).Refusal());
        await host.Engine.DoAsync(s => s.Put(Id("auditor"), Core.Nodes, Core.RootId));
        Assert.AreEqual(open[16], Search(await amy.AskAsync(Continue(72, open[16]))));

        // what is malformed does not reach the kernel
        foreach (var (i, fields) in new[]
        {
            $"\"search\": \"{open[16]}\", \"limit\": 5", $"\"search\": \"{open[16]}\", \"node\": \"{Id("ra")}\"", "\"search\": \"x\"", "\"search\": null", "\"limit\": 0", "\"limit\": 1001", "\"limit\": \"5\"", "\"refused\": 1",
            "\"refused\": null", "\"from\": 5", "\"from\": \"yesterday\"", "\"to\": null", "\"node\": \"ra\"", "\"account\": 7", "\"text\": \"x\"", "\"limit\": 5, \"limit\": 5",
        }.Index())
        {
            Assert.AreEqual("malformed Nodi.Malformed", (await amy.AskAsync($$"""{"id": {{100 + i}}, "op": "log", {{fields}}}""")).Refusal(), fields);
        }

        CollectionAssert.AreEqual(expected, Requests(host.Records));
        Assert.IsTrue(host.Records.All(r => r.Why is null == (r.Name is null) && r.Ended >= r.Arrived));
    }

    [TestMethod]
    public async Task The_last_page_of_a_search_is_read_once_and_a_search_that_has_ended_takes_no_place()
    {
        await using var host = await LoggedHost.StartAsync();
        for (var i = 0; i < 8; i++)
            await host.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001 + i));
        await using var amy = await host.HelloAsync("amy");
        var number = 1;
        Task<JsonElement> StartAsync(int limit) => amy.AskAsync($$"""{"id": {{number++}}, "op": "log", "node": "{{Id("ra")}}", "limit": {{limit}}}""");
        string Continue(string search) => $$"""{"id": {{number++}}, "op": "log", "search": "{{search}}"}""";
        static string? Search(JsonElement answer) => answer.GetProperty("search").GetString();

        var oldest = Search(await StartAsync(1))!;
        for (var round = 0; round < 30; round++)
        {
            var search = Search(await StartAsync(5))!;   // the second page is the last one
            var first = number;
            for (var i = 0; i < 4; i++)
                await amy.SendAsync(Continue(search));
            var answers = new List<JsonElement>();
            for (var i = first; i < number; i++)
                answers.Add(await amy.AnswerAsync(i));
            var pages = answers.Where(a => a.TryGetProperty("entries", out _)).ToList();
            Assert.IsTrue(pages.Count == 1 && Search(pages[0]) is null && pages[0].GetProperty("entries").GetArrayLength() == 4, $"round {round}: {pages.Count} pages");
            Assert.AreEqual(3, answers.Count(a => !a.TryGetProperty("entries", out _) && a.Refusal() == "invalid Nodi.NoSearch"));
        }
        for (var i = 0; i < 15; i++)
            await StartAsync(1);
        Assert.AreEqual(oldest, Search(await amy.AskAsync(Continue(oldest))), "it is one of 16");
    }

    [TestMethod]
    public async Task A_search_finds_what_each_of_its_fields_says()
    {
        await using var host = await LoggedHost.StartAsync();
        await using var boss = await host.HelloAsync("boss");
        await using var amy = await host.HelloAsync("amy");
        await boss.AskAsync($$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{Id("ra")}}", "property": "Cctv.Port", "value": 8001}]}""");
        await Task.Delay(30);
        var between = DateTimeOffset.Now;   // with the offset of this place
        await Task.Delay(30);
        await boss.AskAsync($$"""{"id": 2, "op": "write", "writes": [{"do": "set", "node": "{{Id("b1")}}", "property": "Nodi.Name", "value": "x"}]}""");
        await boss.AskAsync($$"""{"id": 3, "op": "write", "writes": [{"do": "set", "node": "{{Id("b1")}}", "property": "Cctv.Port", "value": 1}]}""");
        await Task.Delay(1_500);   // until the records are written
        var number = 10;
        async Task<string> Find(string fields)
        {
            var answer = await amy.AskAsync($$"""{"id": {{number++}}, "op": "log", "from": "{{between.AddMinutes(-10):O}}"{{(fields.Length == 0 ? "" : ", " + fields)}}}""");
            Assert.AreEqual(JsonValueKind.Null, answer.GetProperty("search").ValueKind);
            return string.Join(" ", answer.GetProperty("entries").EnumerateArray().Where(e => e.TryGetProperty("request", out var r) && r.GetProperty("op").GetString() == "write").Select(e => e.GetProperty("request").GetProperty("id").GetInt64()));
        }
        Assert.AreEqual("3 2 1", await Find(""));
        Assert.AreEqual("3 2 1", await Find($"\"account\": \"{Id("boss")}\""));
        Assert.AreEqual("", await Find($"\"account\": \"{Id("ada")}\""));
        Assert.AreEqual("3 2", await Find($"\"node\": \"{Id("B")}\""));
        Assert.AreEqual("1", await Find($"\"to\": \"{between:O}\""));
        Assert.AreEqual("3", await Find("\"refused\": true"));
        Assert.AreEqual("3 2 1", await Find("\"refused\": false, \"limit\": 1000"));
        var later = await amy.AskAsync($$"""{"id": 90, "op": "log", "from": "{{between:O}}", "node": "{{Id("b1")}}"}""");
        Assert.AreEqual(2, later.GetProperty("entries").GetArrayLength());
    }

    [TestMethod]
    public async Task The_client_reads_the_log_page_by_page_as_the_application_asks_for_it()
    {
        await using var host = await LoggedHost.StartAsync();
        for (var i = 0; i < 20; i++)
            await host.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001 + i));
        await host.Engine.DoAsync(s => s.Delete(Id("ra")));
        await using var abe = await NodiClient.ConnectAsync(host.Host.Server(), (await host.Engine.SignInAsync("abe", Passphrase, IPAddress.Loopback)).Token);
        var from = DateTimeOffset.UtcNow.AddMinutes(-10);
        var search = new LogSearch { Node = Id("ra"), Limit = 5, From = from, To = from.AddMinutes(20) };
        var pages = new List<LogPage>();
        await foreach (var page in abe.ReadLogAsync(search))
            pages.Add(page);
        var expected = new List<LogPage>();
        for (LogPosition? after = null; expected.Count == 0 || after is not null;)
        {
            (var page, after) = await host.Engine.ReadLogAsync(Id("abe"), search, after);
            expected.Add(page);
        }
        static List<string> Shown(List<LogPage> pages) => [.. pages.Select(p => string.Join("\n", p.Entries.Select(e => e.ToJson()).Concat(p.Removed.Select(Randomly.Text))))];
        CollectionAssert.AreEqual(Shown(expected), Shown(pages));
        Assert.HasCount(5, pages);
        Assert.Contains(new Fact(Id("ra"), "Nodi.Name", null, "\"Recorder 1\""), pages[0].Removed, "the name of the deleted recorder");

        await foreach (var page in abe.ReadLogAsync(search with { From = null, To = null, Account = Id("boss"), Refused = true }))
            Assert.IsEmpty(page.Entries);
        Assert.HasCount(2, host.Records, "one record for each search, however many pages it has");
        var asked = host.Records.Select(r => JsonDocument.Parse(r.Request!).RootElement.EnumerateObject().Where(f => f.Name is not ("id" or "op")).ToDictionary(f => f.Name, f => f.Value)).ToList();
        Assert.IsTrue(asked[0].Count == 4 && asked[0]["from"].GetDateTimeOffset() == search.From && asked[0]["to"].GetDateTimeOffset() == search.To && asked[0]["node"].GetString() == $"{Id("ra")}" && asked[0]["limit"].GetInt32() == 5);
        Assert.IsTrue(asked[1].Count == 4 && asked[1]["account"].GetString() == $"{Id("boss")}" && asked[1]["refused"].GetBoolean() && asked[1]["node"].GetString() == $"{Id("ra")}" && asked[1]["limit"].GetInt32() == 5);

        await using var olga = await NodiClient.ConnectAsync(host.Host.Server(), (await host.Engine.SignInAsync("olga", Passphrase, IPAddress.Loopback)).Token);
        var refused = await Assert.ThrowsExactlyAsync<Refused>(async () =>
        {
            await foreach (var _ in olga.ReadLogAsync(new()))
            {
            }
        });
        Assert.AreEqual((Why.Forbidden, "Nodi.Forbidden"), (refused.Why, refused.Name));
    }

    [TestMethod]
    public async Task A_search_ends_with_its_connection_and_the_application_starts_it_again()
    {
        await using var host = await LoggedHost.StartAsync();
        for (var i = 0; i < 20; i++)
            await host.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001 + i));
        await using var proxy = new Proxy(host.Host.Port);
        await using var amy = await NodiClient.ConnectAsync(host.Host.Server(proxy.Port), (await host.Engine.SignInAsync("amy", Passphrase, IPAddress.Loopback)).Token);
        var pages = 0;
        var refused = await Assert.ThrowsExactlyAsync<Refused>(async () =>
        {
            await foreach (var page in amy.ReadLogAsync(new() { Limit = 5 }))
            {
                Assert.HasCount(5, page.Entries);
                if (++pages == 2)
                {
                    var isLost = false;
                    amy.Lost += (_, _) => Volatile.Write(ref isLost, true);
                    Assert.IsTrue(proxy.DropOne(new Random(1)));
                    await ProtocolTests.WaitAsync(() => Volatile.Read(ref isLost));   // the next request waits for the new connection
                }
            }
        });
        Assert.AreEqual((2, Why.Invalid, "Nodi.NoSearch"), (pages, refused.Why, refused.Name));
        await foreach (var page in amy.ReadLogAsync(new() { Limit = 5 }))
        {
            Assert.HasCount(5, page.Entries);
            break;
        }
        CollectionAssert.AreEqual(new[] { "amy log", "amy log Nodi.NoSearch", "amy log" }, host.Records.Select(r => $"{NameOf(r.Account)} log {r.Name}".TrimEnd()).ToList());
    }

    // ---- what is recorded (E2) ----

    private static readonly Permission Use = new("Tally.Use");
    private static readonly Property<string> Does = new("Tally.Does") { Required = true };
    private static readonly Property<int> Stored = new("Tally.Stored") { Initial = 0 }, Now = new("Tally.Now") { Initial = 0, Memory = true };
    private static readonly NodeAction Loud = new("Tally.Loud", Use) { Arguments = [Does] }, Quiet = new("Tally.Quiet", Use) { Arguments = [Does], Audit = false };

    private static void LoadTally(Server server)
    {
        server.Load(new Module("Tally") { Permissions = [Use], Extensions = [new Extension(Core.Root) { Read = Use, Manage = Use, Properties = [Stored, Now], Actions = [Loud, Quiet] }] });
        foreach (var action in new[] { Loud, Quiet })
        {
            server.Handle(action, c =>
            {
                switch (c.Arguments.Get(Does))
                {
                    case "store":
                        c.Scope.Set(Core.RootId, Stored, c.Node.Get(Stored) + 1);
                        break;
                    case "remember":
                        c.Scope.Set(Core.RootId, Now, c.Node.Get(Now) + 1);
                        break;
                    case "refuse":
                        throw new Refused(Why.NotNow, "Tally.Later", "Not now.");
                    case "fail":
                        throw new InvalidOperationException("The device broke.");
                }
                return Task.CompletedTask;
            });
        }
    }

    [TestMethod]
    public async Task Every_invocation_is_recorded_unless_its_action_says_otherwise_and_what_it_stores_always_is()
    {
        var host = await LoggedHost.StartAsync(modules: LoadTally);
        var from = DateTimeOffset.UtcNow;
        var id = 0;
        var outcomes = new List<string>();
        await using (var boss = await host.HelloAsync("boss"))
        await using (var olga = await host.HelloAsync("olga"))
        {
            foreach (var action in new[] { "Loud", "Quiet" })
            {
                foreach (var does in new[] { "store", "remember", "nothing", "refuse", "fail" })
                    outcomes.Add(await InvokeAsync(boss, action, $"\"{does}\""));
                outcomes.Add(await InvokeAsync(boss, action, "5"));
                outcomes.Add(await InvokeAsync(olga, action, "\"store\""));
            }
        }
        string[] expected = ["", "", "", "Tally.Later", "Nodi.Failed", "Nodi.NoValue", "Nodi.Forbidden"];
        CollectionAssert.AreEqual(expected.Concat(expected).ToList(), outcomes);

        await using var reading = await LoggedHost.StartAsync(await host.StopAsync(), host.Key, LoadTally);
        var (page, _) = await reading.Engine.ReadLogAsync(Id("boss"), new() { From = from });
        CollectionAssert.AreEqual(
            new[]
            {
                "commit Tally.Loud 1", "request 2", "request 3", "request 4 Tally.Later", "request 5 Nodi.Failed", "request 6 Nodi.NoValue", "request 7 Nodi.Forbidden",
                "commit Tally.Quiet",
            },
            page.Entries.Reverse().Where(e => e is not SignInEntry).Select(e => e switch
            {
                CommitEntry c => $"commit {c.Action?.Name} {(c.Request is { } request ? NumberOf(request) : "")}",
                RequestEntry r => $"request {NumberOf(r.Request)} {r.Refused?.Name}",
                _ => e.ToJson(),
            }).Select(t => t.TrimEnd()).ToList());

        async Task<string> InvokeAsync(RawClient client, string action, string does)
        {
            var answer = await client.AskAsync($$$"""{"id": {{{++id}}}, "op": "invoke", "node": "{{{Core.RootId}}}", "action": "Tally.{{{action}}}", "arguments": {"Tally.Does": {{{does}}}}}""");
            return answer.TryGetProperty("refused", out var refused) ? refused[0].GetProperty("name").GetString()! : "";
        }
    }

    private static long NumberOf(LoggedRequest request)
    {
        using var json = JsonDocument.Parse(request.Json!);
        return json.RootElement.GetProperty("id").GetInt64();
    }

    [TestMethod]
    public async Task A_request_that_is_nested_as_deeply_as_the_Gateway_allows_is_read_with_the_log()
    {
        await using var host = await LoggedHost.StartAsync();
        await using var boss = await host.HelloAsync("boss");
        var deepest = 0;
        try
        {
            while (true)
            {
                var (id, value) = (deepest + 1, new string('[', deepest + 1) + new string(']', deepest + 1));
                await boss.SendAsync($$"""{"id": {{id}}, "op": "write", "writes": [{"do": "set", "node": "{{Id("ra")}}", "property": "Cctv.Port", "value": {{value}}}]}""");
                Assert.AreEqual("invalid Nodi.NoValue", (await boss.AnswerAsync(id)).Refusal());
                deepest = id;
            }
        }
        catch (RawClient.ClosedException)   // this one is not JSON for the Gateway
        {
        }
        Assert.IsGreaterThan(50, deepest);
        await Task.Delay(1_500);   // until the records are written
        await using var amy = await NodiClient.ConnectAsync(host.Host.Server(), (await host.Engine.SignInAsync("amy", Passphrase, IPAddress.Loopback)).Token);
        var requests = new List<LoggedRequest>();
        await foreach (var page in amy.ReadLogAsync(new() { Account = Id("boss"), Refused = true }))
            requests.AddRange(page.Entries.OfType<RequestEntry>().Select(e => e.Request));
        CollectionAssert.AreEqual(Enumerable.Range(1, deepest).Reverse().Select(i => (long)i).ToList(), requests.Select(NumberOf).ToList());
        Assert.Contains(new string('[', deepest), requests[0].Json!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Each_commit_is_one_entry_with_the_request_that_made_it_and_every_other_request_is_an_entry_of_its_own()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var sent = new ConcurrentDictionary<long, (string Account, JsonElement Answer, bool Changes)>();   // by the id of the request
        var (last, attempts, folder) = (0L, 0, (string?)null);
        for (var run = 0; run < 3; run++)   // the server restarts in between
        {
            var host = await LoggedHost.StartAsync(folder, key);
            await Task.WhenAll(new[] { "boss", "ada", "tom", "olga" }.Select(async (account, at) =>
            {
                await using var client = await host.HelloAsync(account);
                Interlocked.Increment(ref attempts);
                var random = new Random(run * 10 + at);
                var asked = new List<(long Id, bool Changes)>();
                for (var i = 0; i < 60; i++)
                {
                    var id = Interlocked.Increment(ref last);
                    var (node, value, secret) = (Id(new[] { "ra", "rb" }[random.Next(2)]), id + 1000, $"hidden-{id}");
                    var (request, changes) = random.Next(6) switch
                    {
                        0 => ($$"""{"id": {{id}}, "op": "write", "writes": [{"do": "expect_nothing", "node": "{{node}}", "property": "Nodi.Tags"}]}""", false),
                        1 => ($$"""{"id": {{id}}, "op": "invoke", "node": "{{node}}", "action": "Cctv.GetDeviceInfo"}""", false),
                        2 => (Echo.Request(id, $"wait {random.Next(1, 5)}{(id % 2 == 0 ? "0" : "")}"), true),
                        3 => ($$$"""{"id": {{{id}}}, "op": "invoke", "node": "{{{Id("gus")}}}", "action": "Nodi.SetPassword", "arguments": {"Nodi.NewPassword": "{{{secret}}}-long-enough"}}""", true),
                        4 => ($$"""{"id": {{id}}, "op": "write", "writes": [{"do": "set", "node": "{{node}}", "property": "Cctv.Password", "value": "{{secret}}"}]}""", true),
                        _ => ($$"""{"id": {{id}}, "op": "write", "writes": [{"do": "set", "node": "{{node}}", "property": "Cctv.Username", "value": "user {{value}}"}]}""", true),
                    };
                    asked.Add((id, changes));
                    await client.SendAsync(request);
                    if (random.Next(5) == 0)
                    {
                        try
                        {
                            await host.Engine.SignInAsync(account, random.Next(2) == 0 ? Passphrase : $"hidden-{id}", IPAddress.Loopback);
                            Interlocked.Increment(ref attempts);
                        }
                        catch (Refused refused) when (refused.Why == Why.Forbidden)
                        {
                            Interlocked.Increment(ref attempts);
                        }
                        catch (Refused)   // throttled: only the first in each period has a record (L7)
                        {
                        }
                    }
                    if (random.Next(4) == 0)
                        await host.Engine.DoAsync(s => s.Set(Id("b2"), Core.Name, $"by the server {id}"));
                }
                foreach (var (id, changes) in asked)
                    sent[id] = (account, await client.AnswerAsync(id), changes);
            }));
            folder = await host.StopAsync();
        }

        await using var reading = await LoggedHost.StartAsync(folder, key);
        var entries = new List<LogEntry>();
        for (LogPosition? after = null; entries.Count == 0 || after is not null;)
        {
            (var page, after) = await reading.Engine.ReadLogAsync(Id("amy"), new() { Limit = 1000 }, after);
            entries.AddRange(page.Entries);
        }
        Assert.IsFalse(entries.Any(e => e.ToJson().Contains("hidden-")), "no secret is in the log");
        Assert.HasCount(attempts, entries.OfType<SignInEntry>().Where(e => e.Outcome != SignInOutcome.Throttled).ToList(), "sign-ins");
        Assert.HasCount(entries.OfType<CommitEntry>().Count(), entries.OfType<CommitEntry>().Select(c => c.Sequence).Distinct().ToList(), "each commit is there once");

        var made = entries.OfType<CommitEntry>().Where(c => c.Request is not null).ToDictionary(c => NumberOf(c.Request!));
        var alone = entries.OfType<RequestEntry>().ToDictionary(r => NumberOf(r.Request));
        Assert.HasCount(sent.Count, made.Keys.Concat(alone.Keys).ToList());
        var (stored, nothing, refusals) = (0, 0, 0);
        foreach (var (id, (account, answer, changes)) in sent)
        {
            if (answer.TryGetProperty("refused", out var refused))
            {
                Assert.AreEqual(new LoggedRefusal(refused[0].GetProperty("why").GetString()!, refused[0].GetProperty("name").GetString()!), alone[id].Refused, $"{id}");
                Assert.AreEqual(Id(account), alone[id].Account);
                refusals++;
            }
            else if (made.TryGetValue(id, out var commit))
            {
                Assert.IsTrue(changes, $"{id}");
                Assert.AreEqual((Id(account), answer.GetProperty("sequence").GetInt64()), (commit.Account!.Value, commit.Sequence), $"{id}");
                var change = commit.Changes.Single(c => c.Property != Core.Tags.Name);
                Assert.IsTrue(change.Property switch
                {
                    "Cctv.Username" => change.After == $"\"user {id + 1000}\"",
                    "Echo.Said" => commit.Action == new ActionCall("Echo.Say", Id("A")),
                    "Nodi.Password" => commit.Action == new ActionCall("Nodi.SetPassword", Id("gus")),
                    _ => change is { Property: "Cctv.Password", After: "true" },
                }, commit.ToJson());
                stored++;
            }
            else
            {
                Assert.IsNull(alone[id].Refused, $"{id}");
                nothing++;
            }
        }
        Assert.IsTrue(stored > 100 && nothing > 30 && refusals > 100, $"{stored} stored, {nothing} changed nothing, {refusals} refused");
        Assert.IsTrue(entries.OfType<CommitEntry>().Where(c => c.Request is null).All(c => c.Account is null), "every commit of a client has its request");
    }

    /// <summary>Has as many bytes as it says, but does not give the last of them.</summary>
    private sealed class Stuck(int size, TaskCompletionSource reached) : MemoryStream(new byte[size])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            if (Position < size / 2)
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, size / 2)], cancelled);
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancelled);
            return 0;
        }
    }

    [TestMethod]
    public async Task Files_go_through_the_Gateway_into_the_folder_of_the_store_and_their_downloads_into_the_log()
    {
        await using var server = await LoggedHost.StartAsync(modules: s => s.Load(Papers.Module).Handle(Papers.Install, _ => Task.CompletedTask).Load(FileEndpointTests.Deeds));
        async Task<NodiConnection> ConnectAsync(string login) => await NodiClient.ConnectAsync(server.Host.Server(), (await server.Engine.SignInAsync(login, Passphrase, IPAddress.Loopback)).Token);
        await using var boss = await ConnectAsync("boss");
        await using var abe = await ConnectAsync("abe");
        var (a, bytes) = (Id("A"), RandomNumberGenerator.GetBytes(500_000));
        var contract = await boss.UploadAsync(FilePlace.Of(a, FileEndpointTests.Contract), "a.pdf", "application/pdf", new MemoryStream(bytes));
        await boss.WriteAsync(w => w.Set(a, FileEndpointTests.Contract, contract));
        await using (var stream = await abe.DownloadAsync(a, FileEndpointTests.Contract, contract))   // who reads everything on A, because he reads the log about it
        {
            var read = new MemoryStream();
            await stream.CopyToAsync(read);
            CollectionAssert.AreEqual(bytes, read.ToArray());
        }
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(server.Files.Single()));

        RequestEntry? download = null;
        for (var end = DateTime.UtcNow + Machine.More(TimeSpan.FromSeconds(10)); download is null; await Task.Delay(20))   // records are written in batches (E3)
        {
            Assert.IsLessThan(end, DateTime.UtcNow, "the download is not in the log");
            await foreach (var page in abe.ReadLogAsync(new() { Node = a }))
                download ??= page.Entries.OfType<RequestEntry>().SingleOrDefault(e => e.Request.Json!.Contains("download", StringComparison.Ordinal));
        }
        Assert.AreEqual($$"""{"op":"download","node":"{{a}}","property":"Deed.Contract","file":"{{contract.Id}}","value":{{JsonSerializer.Serialize(contract, NodiJson.Options)}}}""", download.Request.Json);

        // an upload that the client gives up, and one that the server gives up
        using (var giving = new CancellationTokenSource())
        {
            var reached = new TaskCompletionSource();
            var given = boss.UploadAsync(FilePlace.Of(a, FileEndpointTests.Contract), "a.pdf", "application/pdf", new Stuck(400_000, reached), cancelled: giving.Token);
            await reached.Task;
            await ProtocolTests.WaitAsync(() => server.Files.Length == 2);
            await giving.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => given);
            await ProtocolTests.WaitAsync(() => server.Host.Gateway.Transfers == 0);
            Assert.HasCount(1, server.Files);
        }
        var begun = new TaskCompletionSource();
        var running = boss.UploadAsync(FilePlace.Of(a, FileEndpointTests.Contract), "a.pdf", "application/pdf", new Stuck(400_000, begun));
        await begun.Task;
        await ProtocolTests.WaitAsync(() => server.Files.Length == 2);
        await server.Host.Gateway.StopAsync().WaitAsync(Machine.More(TimeSpan.FromSeconds(5)));
        Assert.HasCount(1, server.Files);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => running);
    }
}
