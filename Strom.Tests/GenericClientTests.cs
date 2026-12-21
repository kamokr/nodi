using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A module whose action depends on what not everyone who may invoke it reads, and has references with and without a permission of their own.</summary>
internal static class Gates
{
    public static readonly Property<bool> Locked = new("Gates.Locked") { Read = Management, Initial = false };
    public static readonly Ref Near = new("Gates.Near") { To = () => [Channel, Recorder] }, Seen = new("Gates.Seen") { Needs = Ptz, To = () => [Channel] };
    public static readonly Refs Anything = new("Gates.Anything");
    public static readonly NodeAction Open = new("Gates.Open", LiveView) { When = [Locked.Is(false)], Arguments = [Near, Seen, Anything] };
    public static readonly NodeType Gate = new("Gates.Gate") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Locked, Seen], Actions = [Open] };

    public static void LoadInto(Server server) => server.Load(new Module("Gates") { Types = [Gate] }).Handle(Open, _ => Task.CompletedTask);
}

/// <summary>What a client can do that has no declarations: it knows the description, and its copy as names and JSON (the document on type descriptions).</summary>
[TestClass]
public sealed class GenericClientTests
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] Reserved = ["Strom.Type", "Strom.Parent", "Strom.May"], OfTheCore = ["Strom.Anyone", "Strom.Nobody", "Strom.Self"];

    /// <summary>The methods that start with <c>May</c> are the table under "What a client does with it".</summary>
    private sealed class Client(string description, Change first)
    {
        private readonly Dictionary<string, JsonObject> _types = JsonNode.Parse(description)!["types"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => t!.AsObject());
        private readonly ILookup<Uuid, Fact> _facts = first.Facts.ToLookup(f => f.Node);

        public IEnumerable<JsonObject> Types => _types.Values;
        public IEnumerable<Uuid> Nodes => _facts.Select(f => f.Key);

        public JsonObject TypeOf(Uuid node) => _types[JsonSerializer.Deserialize<string>(_facts[node].Single(f => f.Property == "Strom.Type").Json!)!];

        private bool Holds(Uuid node, JsonNode permission) => (string)permission! == "Strom.Anyone" || _facts[node].Any(f => f.Property == "Strom.May" && f.Key == (string)permission!);

        public bool MayEdit(Uuid node, JsonNode property) => Holds(node, property["write"]!);

        public bool MayCreate(JsonNode type, Uuid parent) => Lists(type["under"]!, TypeOf(parent)["name"]!) && Holds(parent, type["manage"]!);

        public bool MayDelete(Uuid node) => (string)TypeOf(node)["name"]! != "Strom.Root" && Holds(node, TypeOf(node)["manage"]!);

        public bool MayReferTo(Uuid target, JsonNode reference) => (reference["to"] is not { } to || Lists(to, TypeOf(target)["name"]!)) && Holds(target, reference["needs"]!);

        /// <returns>Null: the account does not read what a condition depends on, so the client cannot tell.</returns>
        public bool? MayInvoke(JsonNode action, Uuid node)
        {
            if (!Holds(node, action["permission"]!))
                return false;
            var conditions = action["when"]!.AsArray().Select(condition =>
            {
                var property = TypeOf(node)["properties"]!.AsArray().Single(p => (string)p!["name"]! == (string)condition!["property"]!)!;
                var json = _facts[node].SingleOrDefault(f => f.Property == (string)condition!["property"]!)?.Json;
                return Reads(node, property["read"]!) ? condition!["values"]!.AsArray().Any(v => v!.ToJsonString(Relaxed) == json) : (bool?)null;
            }).ToList();
            return conditions.Contains(false) ? false : conditions.Contains(null) ? null : true;
        }

        /// <summary>V3.</summary>
        private bool Reads(Uuid node, JsonNode read) => Holds(node, read) || ((string)read! != Permission.Nobody.Name && Holds(node, Core.Audit.Name));

        private static bool Lists(JsonNode names, JsonNode name) => names.AsArray().Any(n => (string)n! == (string)name!);
    }

    /// <summary>The sample tree with gates, and accounts that have random roles in it.</summary>
    private static async Task<(TestServer Test, string[] Accounts)> StartAsync(Random random)
    {
        var test = await TestServer.StartAsync(Gates.LoadInto);
        var permissions = test.Engine.Schema.Modules.SelectMany(m => m.Permissions).Select(p => p.Name).ToArray();
        string[] places = ["root", "north", "A", "B"], nodes = ["root", "north", "A", "B", "ra", "rb", "a1", "a2", "b1", "ga", "gate", "olga", "operator"];
        var accounts = Enumerable.Range(0, 8).Select(i => $"account {random.Next()}").ToArray();
        await test.Do(null, s =>
        {
            s.Set(Id("ra"), State, RecorderState.Online);
            s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "mine"), Id("favourites"));
            s.Create(Gates.Gate, Id("A"), v => v.Set(Gates.Locked, random.Next(2) == 0), Id("gate"));
            foreach (var account in accounts)
                AddAccount(s, Randomly.Pick(random, places), $"role of {account}", account, Some(nodes), Some(permissions));
        });
        return (test, ["boss", "gus", "tom", "olga", "max", "ada", .. accounts]);

        string[] Some(string[] all) => [.. all.OrderBy(_ => random.Next()).Take(random.Next(1, 5))];
    }

    [TestMethod]
    public async Task What_it_concludes_that_its_account_may_do_is_what_the_server_allows()
    {
        var random = new Random(1);
        var concluded = new SortedDictionary<string, int>();
        void Check(string what, bool concludes, IEnumerable<Problem> problems, string[] refusals, string details)
        {
            var refused = problems.FirstOrDefault(p => refusals.Contains(p.Name));
            Assert.AreEqual(concludes, refused is null, $"{what}: {details}: {refused?.Text}");
            var key = $"{what}: {(concludes ? "may" : "may not")}";
            concluded[key] = concluded.GetValueOrDefault(key) + 1;
        }

        for (var world = 0; world < 3; world++)
        {
            var (test, accounts) = await StartAsync(random);
            foreach (var account in accounts)
            {
                var client = new Client(test.Engine.Schema.ToJson(), test.Follow(account).Next()!);
                IReadOnlyList<Problem> ProblemsOf(Action<Scope> work)
                {
                    var scope = test.Begin(account);
                    work(scope);
                    return scope.Problems();
                }

                foreach (var node in client.Nodes)
                {
                    var details = $"{account} on {NameOf(node)}";
                    foreach (var property in client.TypeOf(node)["properties"]!.AsArray())
                    {
                        var (name, shape) = ((string)property!["name"]!, (string)property["shape"]!);
                        if (shape is "property" or "map")
                        {
                            var value = property["choices"]?[0] ?? DescriptionTests.AnyOf(property["value_type"]!, [], random);
                            Check("edit", client.MayEdit(node, property), ProblemsOf(s => Write(s, value.ToJsonString())), ["Strom.Forbidden"], $"{details}: {name}");
                        }
                        else if (client.MayEdit(node, property))
                        {
                            foreach (var target in client.Nodes)
                                Check("refer", client.MayReferTo(target, property), ProblemsOf(s => Write(s, $"\"{target}\"")), ["Strom.Forbidden", "Strom.WrongTarget", "Strom.NotFound"], $"{details}: {name} to {NameOf(target)}");
                        }

                        void Write(Scope s, string json)
                        {
                            if (shape is "property" or "ref")
                                s.Set(node, name, json);
                            else
                                s.Put(node, name, shape == "refs" ? json[1..^1] : "key", shape == "refs" ? null : json);
                        }
                    }

                    foreach (var type in client.Types)
                        Check("create", client.MayCreate(type, node), ProblemsOf(s => s.Create((string)type["name"]!, node, null, Uuid.NewRandom())), ["Strom.Forbidden", "Strom.WrongParent"], $"{details}: {type["name"]}");
                    Check("delete", client.MayDelete(node), ProblemsOf(s => s.Delete(node)), ["Strom.Forbidden", "Strom.IsRoot"], details);

                    foreach (var action in client.TypeOf(node)["actions"]!.AsArray())
                    {
                        var name = (string)action!["name"]!;
                        if (client.MayInvoke(action, node) is not { } may)
                        {
                            concluded["invoke: cannot tell"] = concluded.GetValueOrDefault("invoke: cannot tell") + 1;
                            continue;
                        }
                        Check("invoke", may, FormOf(null), ["Strom.Forbidden", "Strom.NotNow"], $"{details}: {name}");
                        if (!may)
                            continue;
                        foreach (var argument in action["arguments"]!.AsArray().Where(a => (string)a!["shape"]! is "ref" or "refs"))
                        {
                            foreach (var target in client.Nodes)
                            {
                                var json = (string)argument!["shape"]! == "ref" ? $"\"{target}\"" : $"[\"{target}\"]";
                                Check("refer in an argument", client.MayReferTo(target, argument), FormOf($$"""{"{{argument["name"]}}": {{json}}}"""), ["Strom.Forbidden", "Strom.WrongTarget", "Strom.NotFound"], $"{details}: {name}: {argument["name"]} to {NameOf(target)}");
                            }
                        }

                        IReadOnlyList<Problem> FormOf(string? arguments)
                        {
                            try
                            {
                                return test.Engine.FormOf(Id(account), node, name, arguments).Problems;
                            }
                            catch (Refused refused)
                            {
                                return refused.Problems;
                            }
                        }
                    }
                }
            }
        }
        Console.WriteLine(string.Join("\n", concluded.Select(c => $"{c.Key}: {c.Value}")));
        foreach (var what in new[] { "edit", "refer", "create", "delete", "invoke", "refer in an argument" })
            Assert.IsTrue(concluded.GetValueOrDefault($"{what}: may") >= 10 && concluded.GetValueOrDefault($"{what}: may not") >= 10, $"{what}: too few conclusions");
        Assert.IsGreaterThan(0, concluded["invoke: cannot tell"]);
    }

    [TestMethod]
    public async Task Every_name_that_it_receives_is_described_but_for_those_that_Strom_defines_or_reserves()
    {
        var random = new Random(2);
        var (test, accounts) = await StartAsync(random);
        foreach (var schema in new[] { test.Engine.Schema, Schema.Of(Plan.Module, Plan.Extra) })
        {
            var description = JsonNode.Parse(schema.ToJson())!;
            var permissions = description["permissions"]!.AsArray().Select(p => (string)p!["name"]!).ToHashSet();
            var types = description["types"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => t!);
            foreach (var type in types.Values)
            {
                foreach (var (member, names) in NamesIn(type))
                    Assert.IsTrue(names.All(n => member is "under" or "to" ? types.ContainsKey(n) : permissions.Contains(n) || OfTheCore.Contains(n)), $"{type["name"]}: {member}: {string.Join(", ", names)}");
                var properties = NamesOf(type, "properties");
                Assert.IsTrue(type["actions"]!.AsArray().SelectMany(a => a!["when"]!.AsArray()).All(c => properties.Contains((string)c!["property"]!)), $"{type["name"]}: what an action depends on");
            }
            Assert.IsTrue(description["permissions"]!.AsArray().SelectMany(p => p!["implies"]!.AsArray()).All(i => permissions.Contains((string)i!)), "what a permission implies");
        }

        // in change messages, while the world and the accounts' access change at random
        var client = JsonNode.Parse(test.Engine.Schema.ToJson())!;
        var described = client["types"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => (Properties: NamesOf(t!, "properties"), Signals: NamesOf(t!, "signals")));
        var granted = client["permissions"]!.AsArray().Select(p => (string)p!["name"]!).Append("Strom.Self").ToHashSet();
        var followers = accounts.Select(a => (Account: a, Follower: test.Follow(a), Types: new Dictionary<Uuid, string>())).ToList();
        var (facts, signals) = (0, 0);
        for (var commit = 0; commit < 300; commit++)
        {
            await Randomly.Try(test.Engine, null, s => Randomly.Writes(random, test.Read(), s));
            await Randomly.Try(test.Engine, null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, test.Time.Now)));
            foreach (var (account, follower, typeOf) in followers)
            {
                if (follower.Next() is not { } change)
                    continue;
                foreach (var fact in change.Facts.Where(f => f.Property == "Strom.Type" && f.Json is not null))
                    typeOf[fact.Node] = JsonSerializer.Deserialize<string>(fact.Json!)!;
                foreach (var fact in change.Facts)
                {
                    Assert.IsTrue(Reserved.Contains(fact.Property) || described[typeOf[fact.Node]].Properties.Contains(fact.Property), $"{account} receives {fact.Property} of a {typeOf[fact.Node]}");
                    Assert.IsTrue(fact.Property != "Strom.May" || granted.Contains(fact.Key!), $"{account} may {fact.Key}");
                }
                Assert.IsTrue(change.Signals.All(s => described[typeOf[s.Node]].Signals.Contains(s.Signal.Name)));
                (facts, signals) = (facts + change.Facts.Count, signals + change.Signals.Count);
            }
        }
        Assert.IsGreaterThan(1_000, facts);
        Assert.IsGreaterThan(100, signals);

        static HashSet<string> NamesOf(JsonNode type, string list) => [.. type[list]!.AsArray().Select(d => (string)d!["name"]!)];
    }

    /// <summary>The names of types and permissions anywhere in the description of a type, and the member that holds them.</summary>
    private static IEnumerable<(string Member, string[] Names)> NamesIn(JsonNode? node) => node switch
    {
        JsonArray array => array.SelectMany(NamesIn),
        JsonObject members => members.SelectMany(m => m.Key switch
        {
            "under" or "to" => [(m.Key, m.Value!.AsArray().Select(n => (string)n!).ToArray())],
            "manage" or "read" or "write" or "needs" or "permission" => [(m.Key, [(string)m.Value!])],
            _ => NamesIn(m.Value),
        }),
        _ => [],
    };
}
