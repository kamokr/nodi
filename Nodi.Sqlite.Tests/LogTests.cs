using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Who reads what in the audit log, and how it is searched (Audit's E5 to E9).</summary>
[TestClass]
public sealed partial class LogTests
{
    /// <summary>Reads a whole search, page by page. A commit that was divided is put together again.</summary>
    /// <param name="between">Runs after each page.</param>
    public static async Task<(List<LogEntry> Entries, HashSet<string> Removed, List<LogPage> Pages)> ReadAsync(Engine engine, Uuid? account, LogSearch search, Func<Task>? between = null)
    {
        var (entries, pages, after) = (new List<LogEntry>(), new List<LogPage>(), (LogPosition?)null);
        do
        {
            (var page, after) = await engine.ReadLogAsync(account, search, after);
            pages.Add(page);
            Assert.IsLessThanOrEqualTo(search.Limit, page.Entries.Count);
            foreach (var entry in page.Entries)
            {
                Assert.AreEqual(entry.ToJson(), LogEntry.FromJson(entry.ToJson()).ToJson(), "a client receives the same");
                if (entry is CommitEntry part && entries.LastOrDefault() is CommitEntry before && before.Sequence == part.Sequence)
                {
                    Assert.AreEqual((before with { Changes = [] }).ToJson(), (part with { Changes = [] }).ToJson());
                    entries[^1] = before with { Changes = [.. before.Changes, .. part.Changes] };
                }
                else
                    entries.Add(entry);
            }
            if (between is not null)
                await between();
        }
        while (after is not null);
        return ([.. entries.Select(e => e is CommitEntry c ? c with { Changes = LoggedServer.Sorted(c.Changes) } : e)], [.. pages.SelectMany(p => p.Removed).Select(Randomly.Text)], pages);
    }

    public static void Same(IReadOnlyList<LogEntry> expected, IReadOnlyList<LogEntry> read, string where)
    {
        for (var i = 0; i < Math.Min(expected.Count, read.Count); i++)
            Assert.AreEqual(Named(expected[i]), Named(read[i]), $"{where}, entry {i} of {expected.Count}");
        Assert.HasCount(expected.Count, read, where);
    }

    /// <summary>As JSON, with names in place of ids.</summary>
    public static string Named(LogEntry entry) => Quoted().Replace(entry.ToJson(), m => Uuid.TryParse(m.Groups[1].Value, out var id) ? $"<{NameOf(id)}>" : m.Value);

    [GeneratedRegex("\"([1-9A-HJ-NP-Za-km-z]{22})\"")]
    private static partial Regex Quoted();

    /// <summary>An account at the root for each name, which holds the permission on the nodes.</summary>
    public static void AddAuditors(Scope s, params (string Account, string[] Nodes)[] auditors)
    {
        foreach (var (account, nodes) in auditors)
            AddAccount(s, "root", $"role of {account}", account, nodes, Core.Audit.Name);
    }

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3), DataRow(4), DataRow(5), DataRow(6)]
    public async Task In_random_worlds_each_account_reads_exactly_what_the_model_says(int seed)
    {
        await using var server = await LoggedServer.StartAsync(seed, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"]), ("of-b", ["B", "rb"]), ("of-north", ["north"]), ("of-some", ["a1", "ga"])));
        Uuid[] auditors = [.. new[] { "all", "of-a", "of-b", "of-north", "of-some" }.Select(Id)], people = [.. new[] { "boss", "ada", "tom", "olga" }.Select(Id)];
        var (found, several) = (0, 0);
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 150; i++)
                await server.HappenAsync([.. people, .. people, .. people, .. auditors]);
            if (round == 1)
                await server.RestartAsync();
            foreach (var ambit in new[] { "ambit 1", "ambit 2" }.Where(a => server.Read().Find(Id(a)) is not null))
                await server.DoAsync(null, s => s.Put(Id("role of of-some"), Core.Nodes, Id(ambit)));
            await server.WrittenAsync();
            foreach (var reader in auditors.Append(Id("boss")).Append(Id("ada")).Select(a => (Uuid?)a).Append(null))
            {
                for (var i = 0; i < 12; i++)
                {
                    var search = i == 0 ? new LogSearch { Limit = LogSearch.MostEntries } : server.RandomSearch([.. people, .. auditors]);
                    var expected = server.Expected(reader, search);
                    var read = await ReadAsync(server.Engine, reader, search);
                    var where = $"seed {seed}, round {round}, {Randomly.Who(reader)}, {search} {(search.Node is { } node ? NameOf(node) : "")}";
                    Same(expected.Entries, read.Entries, where);
                    if (read.Pages.Count == 1)
                        Assert.IsTrue(expected.Removed.SetEquals(read.Removed), $"{where}: {Randomly.Difference(expected.Removed, read.Removed)}");
                    else   // a node that was there twice can be on two pages, as it was each time
                        Assert.IsTrue(expected.Removed.IsSubsetOf(read.Removed), $"{where}: {Randomly.Difference(expected.Removed, read.Removed)}");
                    found += read.Entries.Count;
                    several += read.Pages.Count > 1 ? 1 : 0;
                }
            }
        }
        Assert.IsTrue(found > 5000 && several > 30, $"{found} entries, {several} searches with several pages");
    }

    // ---- pages (E9) ----

    [TestMethod]
    public async Task Pages_hold_every_entry_from_before_the_search_once_in_order_and_within_their_limits_while_new_ones_arrive()
    {
        await using var server = await LoggedServer.StartAsync(7, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"])));
        Uuid[] accounts = [Id("boss"), Id("ada"), Id("tom"), Id("all"), Id("of-a")];
        for (var i = 0; i < 100; i++)
            await server.HappenAsync(accounts);
        foreach (var (count, length) in new[] { (60, 40_000), (45, 60_000), (12, 60_000) })   // larger than a page, and smaller than one
        {
            var ids = Enumerable.Range(0, count).Select(i => (Node: Id($"{count} {i}"), Under: i % 3 == 0 ? Id("B") : Id("A"))).ToList();
            Assert.IsNull(await server.WriteAsync(Id("boss"), new JsonObject { ["op"] = "write", ["writes"] = new JsonArray() }.ToJsonString(), s =>
            {
                foreach (var (node, under) in ids)
                    s.Create(Recorder, under, v => v.Set(Host, $"h {node}").Set(Username, new string('é', length / 2)), node);
            }));
            server.Time.Now += TimeSpan.FromSeconds(1);
            await server.HappenAsync(accounts);
        }
        for (var i = 0; i < 60; i++)   // requests that stored nothing, of which a page holds 17
        {
            var write = new JsonObject { ["do"] = "set", ["node"] = Id(i % 4 == 0 ? "rb" : "ra").ToString(), ["property"] = Username.Name, ["value"] = new string('e', 60_000) };
            Assert.IsNotNull(await server.WriteAsync(Id("olga"), new JsonObject { ["op"] = "write", ["writes"] = new JsonArray(write) }.ToJsonString(), s => s.Set(Id("ra"), Username, "olga's")));
        }
        await server.WrittenAsync();

        var (divided, large) = (0, 0);   // commits that several pages hold, and pages that are nearly full
        foreach (var reader in new Uuid?[] { null, Id("all"), Id("of-a"), Id("ada") })
        {
            foreach (var search in Enumerable.Range(0, 12).Select(i => i == 0 ? new LogSearch() : server.RandomSearch(accounts)))
            {
                var (made, expected) = (server.Count, server.Expected(reader, search));
                var arrived = 0;
                var read = await ReadAsync(server.Engine, reader, search, between: async () =>
                {
                    if (++arrived > 3)
                        return;
                    server.Time.Now += TimeSpan.FromMilliseconds(arrived % 2);
                    await server.DoAsync(Id("ada"), s => s.Set(Id("ra"), Port, 8000 + server.Count % 1000));
                });
                var where = $"{Randomly.Who(reader)}, {search}";
                Same(expected.Entries, read.Entries, where);
                for (var i = 0; i < read.Pages.Count; i++)
                {
                    var entries = read.Pages[i].Entries;
                    var size = entries.Sum(e => Encoding.UTF8.GetByteCount(e.ToJson()) + 1);
                    Assert.IsLessThanOrEqualTo(1 << 20, size, where);
                    large += size > 900_000 ? 1 : 0;
                    if (i > 0 && entries is [CommitEntry rest, ..] && read.Pages[i - 1].Entries is [.., CommitEntry part] && part.Sequence == rest.Sequence)
                    {
                        Assert.HasCount(1, read.Pages[i - 1].Entries, "a commit that fits on a page of its own is not divided");
                        divided++;
                    }
                }
            }
        }
        Assert.IsTrue(divided > 10 && large > 5, $"{divided}, {large}");
    }

    [TestMethod]
    public async Task A_page_ends_after_10_000_records_and_a_search_that_the_indexes_do_not_help_finds_the_same()
    {
        await using var server = await LoggedServer.StartAsync(8, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"])));
        await server.DoAsync(null, s =>
        {
            s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "Large"), Id("large"));
            for (var i = 0; i < 1_100; i++)
                s.Create(Cctv.Group, Id("large"), v => v.Set(Core.Name, $"{i}"), Id($"large {i}"));
        });
        await server.WriteAsync(Id("ada"), """{"op": "write", "writes": []}""", s => s.Set(Id("large 7"), Core.Name, "seven"));
        for (var i = 0; i < 10_500; i++)
        {
            if (i % 10 == 0)
                server.Time.Now += TimeSpan.FromMilliseconds(1);
            server.SignIn(new(server.Time.Now, IPAddress.Loopback, Id("boss"), "boss", SignInOutcome.SignedIn));
        }
        await server.WrittenAsync();

        var none = await server.Engine.ReadLogAsync(Id("of-a"), new());
        Assert.IsTrue(none.Page.Entries.Count == 0 && none.Next is not null, "none of the 10 000 newest records is about site A");
        foreach (var (reader, search) in new[]
        {
            ("of-a", new LogSearch()), ("all", new() { Account = Id("boss"), Limit = 1000 }), ("all", new() { Node = Id("boss"), Limit = 1000 }), ("of-a", new() { Node = Id("large") }),
            ("all", new() { Node = Id("large 7") }), ("of-a", new() { Account = Id("ada") }),
        })
        {
            var (expected, read) = (server.Expected(Id(reader), search), await ReadAsync(server.Engine, Id(reader), search));
            Same(expected.Entries, read.Entries, $"{reader}, {search}");
            Assert.IsGreaterThan(0, read.Entries.Count);
        }

        // each change of a commit counts as one
        await server.DoAsync(null, s =>
        {
            for (var i = 0; i < 3_400; i++)
                s.Create(Cctv.Group, Id("B"), v => v.Set(Core.Name, $"{i}"), Id($"b {i}"));   // three changes each
        });
        server.SignIn(new(server.Time.Now, IPAddress.Loopback, Id("boss"), "boss", SignInOutcome.SignedIn));
        await server.WrittenAsync();
        var (page, next) = await server.Engine.ReadLogAsync(Id("all"), new() { Limit = 1000 });
        Assert.IsTrue(page.Entries is [CommitEntry { Changes.Count: 10_200 }] && next is not null, "it is examined as a whole, and nothing after it");
    }

    // ---- what no answer shows (E6, E8) ----

    [TestMethod]
    public async Task A_search_for_a_node_finds_the_commits_that_only_their_action_or_their_request_connects_with_it()
    {
        await using var server = await LoggedServer.StartAsync();
        var from = server.Time.Now += TimeSpan.FromSeconds(1);
        await server.RequestAsync(Id("boss"), null, id => server.Engine.InvokeAsync(Id("boss"), Id("ra"), LoggedServer.Touch.Name, $$"""{"X.Target": "{{Id("rb")}}"}""", request: id));   // which was too large for its record to name the node
        server.Time.Now += TimeSpan.FromSeconds(1);
        await server.WriteAsync(Id("boss"), $$$"""{"op": "write", "writes": [{"do": "delete", "node": "{{{Id("ra")}}}", "property": "Cctv.Username"}]}""", s => s.Set(Id("rb"), Port, 8001));
        await server.WrittenAsync();
        foreach (var node in new[] { "ra", "rb" })
        {
            var entries = (await ReadAsync(server.Engine, null, new() { From = from, Node = Id(node) })).Entries;
            Assert.IsTrue(entries is [CommitEntry { Request.Json: not null, Action: null, Changes: [{ Property: "Cctv.Port" }] }, CommitEntry { Request.Json: null, Action: not null, Changes: [{ Property: "Nodi.Name" }] }], $"{node}:\n{string.Join('\n', entries.Select(e => e.ToJson()))}");
        }
    }

    [TestMethod]
    public async Task A_log_that_differs_only_in_what_an_account_may_not_read_gives_it_the_same_entries()
    {
        List<string>? first = null;
        foreach (var hidden in new[] { false, true })
        {
            await using var server = await LoggedServer.StartAsync(9, s => AddAuditors(s, ("of-a", ["A"])));
            for (var i = 0; i < 20; i++)
            {
                server.Time.Now += TimeSpan.FromSeconds(1);
                await server.WriteAsync(Id("ada"), $$$"""{"op": "write", "writes": [{"do": "set", "node": "{{{Id("ra")}}}", "property": "Cctv.Port", "value": {{{8000 + i}}}}]}""", s => s.Set(Id("ra"), Port, 8000 + i));
                await server.WriteAsync(Id("olga"), $$$"""{"op": "write", "writes": [{"do": "delete", "node": "{{{Id("ga")}}}"}]}""", s => s.Delete(Id("ga")));
                if (!hidden)
                {
                    await server.DoAsync(null, s => s.Send(Id("rb"), Restarted, v => v.Set(At, server.Time.Now)));   // takes a number, and leaves no record
                    continue;
                }
                await server.WriteAsync(Id("tom"), $$$"""{"op": "write", "writes": [{"do": "set", "node": "{{{Id("rb")}}}", "property": "Cctv.Port", "value": {{{8001 + i}}}}]}""", s => s.Set(Id("rb"), Port, 8001 + i));
                await server.WriteAsync(Id("gus"), $$$"""{"op": "write", "writes": [{"do": "delete", "node": "{{{Id("b1")}}}"}]}""", s => s.Delete(Id("b1")));
                server.SignIn(new(server.Time.Now, IPAddress.Loopback, null, null, SignInOutcome.NoSuchLogin));
                server.SignIn(new(server.Time.Now, IPAddress.Loopback, Id("tom"), "tom", SignInOutcome.WrongPassword));
            }
            await server.WrittenAsync();
            var all = new List<string>();
            foreach (var search in new LogSearch[]
            {
                new() { Limit = 7 }, new() { Refused = true }, new() { Node = Id("ra") }, new() { Node = Id("B") }, new() { Node = Id("b1") }, new() { Node = Id("nothing") },
                new() { Account = Id("tom") }, new() { Account = Id("ada") }, new() { Account = Id("nothing") }, new() { Node = Core.RootId },
            })
            {
                var read = await ReadAsync(server.Engine, Id("of-a"), search);
                all.Add($"{search}: {string.Join("\n", read.Entries.Select(Named).Concat(read.Removed))}");
                if (search.Node is { } node && node != Id("ra") && node != Core.RootId || search.Account == Id("tom") || search.Account == Id("nothing"))
                    Assert.IsEmpty(read.Entries, all[^1]);
            }
            Assert.Contains("\"refused\"", all[1]);
            if (first is null)
                first = all;
            else
            {
                for (var i = 0; i < all.Count; i++)
                    Assert.AreEqual(first[i], all[i]);
            }
        }
    }

    [TestMethod]
    public async Task No_entry_holds_the_values_of_what_is_a_secret_now_or_not_declared_or_read_by_no_one()
    {
        using var folder = new Folder();
        var (path, keys, time) = (folder.File("nodi.db"), new[] { FileServer.NewKey() }, new TestTime());
        NodeType Box(NodeAction print, params Property[] properties) => new("X.Box") { Under = () => [Core.Root], Manage = Permission.Anyone, Properties = properties, Actions = [print] };
        NodeType Other(params Property[] properties) => new("X.Other") { Under = () => [Core.Root], Manage = Permission.Anyone, Properties = properties };
        string[] names = ["X.Plain", "X.Code", "X.Hidden", "X.Shared"];
        var text = names.ToDictionary(n => n, n => new Property<string>(n));
        var gone = new NodeType("Y.Gone") { Under = () => [Core.Root], Manage = Permission.Anyone, Properties = [new Property<string>("Y.Text")] };
        NodeAction Print(Property code) => new("X.Print", Permission.Anyone) { Arguments = [code, text["X.Plain"], text["X.Shared"]] };
        var (printing, printingSecret) = (Print(text["X.Code"]), Print(new Property<Secret>("X.Code")));
        await using (var before = await FileServer.StartAsync(path, keys, fill: true, time: time, setup: s =>
            {
                Cctv.LoadInto(s);
                s.Load(new Module("X") { Types = [Box(printing, [.. text.Values]), Other(text["X.Shared"])] }).Load(new Module("Y") { Types = [gone] }).Handle(printing, _ => Task.CompletedTask);
            }))
        {
            var writes = $$$"""{"op": "write", "writes": [{"do": "create", "type": "X.Box", "parent": "{{{Core.RootId}}}", "node": "{{{Id("box")}}}", "values": {"X.Plain": "value-plain", "X.Code": "value-code", "X.Hidden": "value-hidden", "X.Shared": "value-shared"}},"""
                + $$$""" {"do": "set", "node": "{{{Id("box")}}}", "property": "X.Code", "value": "value-code"}, {"do": "set", "node": "{{{Id("box")}}}", "property": "X.Plain", "value": "value-plain"}, {"do": "set", "node": "{{{Id("box")}}}", "property": "X.Hidden", "value": null}, {"do": "create", "type": "Y.Gone", "parent": "{{{Core.RootId}}}", "node": "{{{Id("gone")}}}", "values": {"Y.Text": "value-text"}}]}""";
            var id = Uuid.NewRandom();
            await before.Engine.DoAsync(s =>
            {
                s.Create("X.Box", Core.RootId, "{" + string.Join(", ", names.Select(n => $"\"{n}\": \"value-{n[2..].ToLowerInvariant()}\"")) + "}", Id("box"));
                s.Create("Y.Gone", Core.RootId, """{"Y.Text": "value-text"}""", Id("gone"));
            }, Id("boss"), request: id);
            before.Store.Add(new RequestRecord(id, time.Now, time.Now, Id("boss"), IPAddress.Loopback, writes, 1, null, null));
            before.Store.Add(new RequestRecord(Uuid.NewRandom(), time.Now, time.Now.AddSeconds(1), Id("boss"), IPAddress.Loopback, $$$"""{"op": "invoke", "node": "{{{Id("box")}}}", "action": "X.Print", "arguments": {"X.Code": "value-code", "X.Plain": "value-plain", "X.Shared": "value-shared"}}""", 1, null, null));
        }

        await using var server = await FileServer.StartAsync(path, keys, time: time, setup: s =>
        {
            Cctv.LoadInto(s);
            s.Load(new Module("X") { Types = [Box(printingSecret, text["X.Plain"], new Property<Secret>("X.Code"), text["X.Hidden"] with { Read = Permission.Nobody }, text["X.Shared"]),
                Other(text["X.Shared"] with { Read = Permission.Nobody })] }).Handle(printingSecret, _ => Task.CompletedTask);
        });
        var entries = (await ReadAsync(server.Engine, Id("boss"), new() { From = time.Now })).Entries;
        var (print, commit) = ((RequestEntry)entries[0], (CommitEntry)entries[1]);
        Assert.AreEqual($$$"""{"op":"invoke","node":"{{{Id("box")}}}","action":"X.Print","arguments":{"X.Code":true,"X.Plain":"value-plain","X.Shared":true}}""", print.Request.Json);
        CollectionAssert.AreEquivalent(new[]
        {
            "box Nodi.Type \"X.Box\"", $"box Nodi.Parent \"{Core.RootId}\"", "box X.Plain \"value-plain\"", "box X.Code true", "box X.Hidden withheld", "box X.Shared withheld",
            "gone Nodi.Type \"Y.Gone\"", $"gone Nodi.Parent \"{Core.RootId}\"", "gone Y.Text withheld",
        }, commit.Changes.Select(c => $"{NameOf(c.Node)} {c.Property} {(c.IsWithheld ? "withheld" : c.After)}").ToList());
        Assert.AreEqual($$$"""{"op":"write","writes":[{"do":"create","type":"X.Box","parent":"{{{Core.RootId}}}","node":"{{{Id("box")}}}","values":{"X.Plain":"value-plain","X.Code":true,"X.Hidden":true,"X.Shared":true}},"""
            + $$$"""{"do":"set","node":"{{{Id("box")}}}","property":"X.Code","value":true},{"do":"set","node":"{{{Id("box")}}}","property":"X.Plain","value":"value-plain"},{"do":"set","node":"{{{Id("box")}}}","property":"X.Hidden","value":null},{"do":"create","type":"Y.Gone","parent":"{{{Core.RootId}}}","node":"{{{Id("gone")}}}","values":{"Y.Text":true}}]}""", commit.Request!.Json);
    }

    [TestMethod]
    public async Task A_download_concerns_its_node_and_shows_what_the_property_lets_the_log_show()
    {
        using var folder = new Folder();
        var time = new TestTime();
        var (shown, hidden) = (new Property<FileRef>("X.Shown") { AuditDownloads = true }, new Property<FileRef>("X.Hidden") { Read = Permission.Nobody });
        var (path, keys) = (folder.File("nodi.db"), new[] { FileServer.NewKey() });
        Task<FileServer> StartAsync() => FileServer.StartAsync(path, keys, time: time, setup: s =>
        {
            Cctv.LoadInto(s);
            s.Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [shown, hidden] }] });
        });
        var file = $$$"""{"id":"{{{Id("file")}}}","name":"contract.pdf","media_type":"application/pdf","size":91022}""";
        string Download(string node, string property, string value) => $$$"""{"op":"download","node":"{{{Id(node)}}}","property":"{{{property}}}","file":"{{{Id("file")}}}"{{{value}}}}""";
        await using (var before = await StartAsync())   // which writes what is waiting when it stops
        {
            await before.Engine.DoAsync(s =>
            {
                Fill(s);
                s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Office"), Id("office"));   // with the account alone, and none of the nodes
                AddAccount(s, "office", "staff", "sue", ["office"], LiveView.Name);
                AddAuditors(s, ("all", ["root"]), ("of-a", ["A"]), ("of-office", ["office"]));
            });
            foreach (var (request, why) in new[]
            {
                (Download("A", "X.Shown", $",\"value\":{file}"), (string?)null), (Download("A", "X.Shown", ""), "not_found"),
                (Download("A", "X.Hidden", $",\"value\":{file}"), null), (Download("A", "Y.Gone", $",\"value\":{file}"), null), (Download("B", "X.Shown", $",\"value\":{file}"), null),
            })
            {
                time.Now += TimeSpan.FromSeconds(1);
                before.Store.Add(new RequestRecord(Uuid.NewRandom(), time.Now, time.Now, Id("sue"), IPAddress.Loopback, request, 1, why, why is null ? null : "Nodi.NoFile"));
            }
        }
        await using var server = await StartAsync();
        async Task<string> Read(string account) => string.Join("\n", (await ReadAsync(server.Engine, Id(account), new() { From = time.Now.AddSeconds(-4) })).Entries.Cast<RequestEntry>().Reverse().Select(e => $"{e.Request.Json} {e.More}"));

        var ofA = new[]
        {
            Download("A", "X.Shown", $",\"value\":{file}"), Download("A", "X.Shown", ""), Download("A", "X.Hidden", ",\"value\":true"), Download("A", "Y.Gone", ",\"value\":true"),
        };
        Assert.AreEqual(string.Join("\n", ofA.Append(Download("B", "X.Shown", $",\"value\":{file}")).Select(r => $"{r} False")), await Read("all"));
        Assert.AreEqual(string.Join("\n", ofA.Select(r => $"{r} False")), await Read("of-a"));
        Assert.AreEqual(string.Join("\n", Enumerable.Repeat("""{"op":"download"} True""", 5)), await Read("of-office"), "the account, and not what it asked for");
    }

    // ---- entries (E5) ----

    [TestMethod]
    public async Task An_entry_has_the_form_that_the_document_shows()
    {
        await using var server = await LoggedServer.StartAsync(10);
        await server.WrittenAsync();
        server.Time.Now = new(2026, 12, 21, 9, 14, 3, 118, TimeSpan.Zero);
        var number = server.Engine.Sequence + 1;
        await server.RequestAsync(Id("tom"), $$$"""{"id": 17, "op": "write", "writes": [{"do": "set", "node": "{{{Id("rb")}}}", "property": "Cctv.Host", "value": "10.0.0.9"}, {"do": "set", "node": "{{{Id("rb")}}}", "property": "Cctv.Password", "value": true}]}""", async id =>
        {
            await server.Engine.DoAsync(s => { s.Set(Id("rb"), Host, "10.0.0.9"); s.Set(Id("rb"), Password, new Secret("x")); }, Id("tom"), request: id);
            server.Time.Now += TimeSpan.FromSeconds(2);
        });
        await server.RequestAsync(Id("tom"), null, _ => throw new Refused(Why.NotNow, "X.Later", "Later."));
        server.SignIn(new(server.Time.Now, IPAddress.Parse("203.0.113.7"), Id("tom"), "tom", SignInOutcome.Throttled, SignInCount.LoginAndAddress));
        server.SignIn(new(server.Time.Now, IPAddress.Parse("2001:db8::7"), null, null, SignInOutcome.NoSuchLogin));
        await server.DoAsync(null, s => s.Set(Id("ra"), Port, 8001));
        await server.RequestAsync(Id("ada"), $$$"""{"id": 18, "op": "invoke", "node": "{{{Id("ra")}}}", "action": "Cctv.Identify"}""", id => server.Engine.InvokeAsync(Id("ada"), Id("ra"), Identify, request: id));
        await server.WrittenAsync();
        var (page, _) = await server.Engine.ReadLogAsync(null, new() { From = new(2026, 12, 21, 9, 14, 3, 118, TimeSpan.Zero), Limit = 7 });
        string[] expected =
        [
            $$$"""{"kind":"commit","time":"2026-12-21T09:14:05.118+00:00","account":"{{{Id("ada")}}}","sequence":{{{number + 2}}},"as_server":true,"action":"Cctv.Identify","node":"{{{Id("ra")}}}","changes":[["{{{Id("ra")}}}","Cctv.Firmware",null,null,"of 10.0.0.A"]]"""
                + $$$""","arrived":"2026-12-21T09:14:05.118+00:00","address":"192.0.2.7","request":{"id":18,"op":"invoke","node":"{{{Id("ra")}}}","action":"Cctv.Identify"},"size":87,"more":false}""",
            $$$"""{"kind":"commit","time":"2026-12-21T09:14:05.118+00:00","account":null,"sequence":{{{number + 1}}},"as_server":false,"changes":[["{{{Id("ra")}}}","Cctv.Port",null,8000,8001]],"more":false}""",
            """{"kind":"sign_in","time":"2026-12-21T09:14:05.118+00:00","account":null,"address":"2001:db8::7","outcome":"no_such_login","more":false}""",
            $$$"""{"kind":"sign_in","time":"2026-12-21T09:14:05.118+00:00","account":"{{{Id("tom")}}}","address":"203.0.113.7","login":"tom","outcome":"throttled","count":"login_and_address","more":false}""",
            $$$"""{"kind":"request","time":"2026-12-21T09:14:05.118+00:00","account":"{{{Id("tom")}}}","arrived":"2026-12-21T09:14:05.118+00:00","address":"192.0.2.7","size":100000,"refused":{"why":"not_now","name":"X.Later"},"more":false}""",
            $$$"""{"kind":"commit","time":"2026-12-21T09:14:03.118+00:00","account":"{{{Id("tom")}}}","sequence":{{{number}}},"as_server":false,"changes":[["{{{Id("rb")}}}","Cctv.Host",null,"10.0.0.B","10.0.0.9"],["{{{Id("rb")}}}","Cctv.Password",null,true,true]]"""
                + $$$""","arrived":"2026-12-21T09:14:03.118+00:00","address":"192.0.2.7","request":{"id":17,"op":"write","writes":[{"do":"set","node":"{{{Id("rb")}}}","property":"Cctv.Host","value":"10.0.0.9"},{"do":"set","node":"{{{Id("rb")}}}","property":"Cctv.Password","value":true}]},"size":225,"more":false}""",
        ];
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], page.Entries[i].ToJson(), $"entry {i}");
        Assert.HasCount(expected.Length, page.Entries);
        const string Withheld = """{"kind":"commit","time":"2026-12-21T09:14:03+00:00","account":null,"sequence":7,"as_server":false,"changes":[["9uWm4pJLbwV2FUbnYtaFPv","X.Internal",null],["9uWm4pJLbwV2FUbnYtaFPv","X.Internal",null,null,null]],"more":false}""";
        Assert.IsTrue(LogEntry.FromJson(Withheld) is CommitEntry { Changes: [{ IsWithheld: true }, { IsWithheld: false }] });
        Assert.AreEqual(Withheld, LogEntry.FromJson(Withheld).ToJson());
        Assert.AreEqual("""{"kind":"gap","time":"2026-12-21T09:14:03+00:00","until":"2026-12-21T09:14:04+00:00","lost":7,"more":true}""",
            LogEntry.FromJson("""{"kind": "gap", "time": "2026-12-21T09:14:03+00:00", "until": "2026-12-21T09:14:04+00:00", "lost": 7, "more": true}""").ToJson());
        foreach (var wrong in new[] { "", "7", "{}", """{"kind": "other", "time": "2026-12-21T09:14:03+00:00", "more": false}""", """{"kind": "gap", "time": "yesterday", "more": false}""" })
            Assert.ThrowsExactly<ArgumentException>(() => LogEntry.FromJson(wrong), wrong);
        var deep = string.Concat(Enumerable.Repeat("""{"a":""", 60)) + "1" + new string('}', 60);
        Assert.AreEqual(deep, ((RequestEntry)LogEntry.FromJson(new RequestEntry(default, false, Id("tom"), new(default, IPAddress.Loopback, deep, 1), null).ToJson())).Request.Json);
    }

    [TestMethod]
    public async Task Where_a_record_was_shortened_so_that_an_id_is_missing_the_part_concerns_the_root()
    {
        await using var server = await LoggedServer.StartAsync(11, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"])));
        await server.RequestAsync(Id("ada"), $$$"""{"op": "write", "writes": [{"do": "set", "node": 24, "property": 11, "value": 9000}, {"do": "create", "type": 9, "parent": 24, "node": "{{{Id("x")}}}", "values": {"Cctv.Host": 9000}}, {"do": "delete", "node": "{{{Id("ra")}}}"}]}""", _ => throw new Refused(Why.Forbidden, "X", "No."));
        await server.RequestAsync(Id("ada"), """{"op": "invoke", "node": 24, "action": 12, "arguments": 90}""", _ => throw new Refused(Why.Forbidden, "X", "No."));
        await server.WrittenAsync();
        var all = (await ReadAsync(server.Engine, Id("all"), new() { Account = Id("ada") })).Entries.OfType<RequestEntry>().ToList();
        var ofA = (await ReadAsync(server.Engine, Id("of-a"), new() { Account = Id("ada") })).Entries.OfType<RequestEntry>().ToList();
        Assert.AreEqual(("""{"op":"invoke","node":24,"action":12,"arguments":90}""", false), (all[0].Request.Json, all[0].More));
        Assert.AreEqual(("""{"op":"invoke"}""", true), (ofA[0].Request.Json, ofA[0].More));
        Assert.AreEqual(($$$"""{"op":"write","writes":[{"do":"set","node":24,"property":11,"value":true},{"do":"create","type":9,"parent":24,"node":"{{{Id("x")}}}","values":{"Cctv.Host":9000}},{"do":"delete","node":"{{{Id("ra")}}}"}]}""", false), (all[1].Request.Json, all[1].More));
        Assert.AreEqual(($$$"""{"op":"write","writes":[{"do":"delete","node":"{{{Id("ra")}}}"}]}""", true), (ofA[1].Request.Json, ofA[1].More));
    }
}
