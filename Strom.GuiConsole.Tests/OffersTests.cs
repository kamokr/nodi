using System.Text.Json.Nodes;
using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A module whose action depends on what not everyone who may invoke it reads, and has references with and without a permission of their own.</summary>
internal static class Doors
{
    public static readonly Property<bool> Locked = new("Doors.Locked") { Read = Management, Initial = false };
    public static readonly Ref Near = new("Doors.Near") { To = () => [Channel, Recorder] }, Seen = new("Doors.Seen") { Needs = Ptz, To = () => [Channel] };
    public static readonly Refs Anything = new("Doors.Anything");
    public static readonly NodeAction Open = new("Doors.Open", LiveView) { When = [Locked.Is(false)], Arguments = [Near, Seen, Anything] };
    public static readonly NodeType Door = new("Doors.Door") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Locked, Seen], Actions = [Open] };

    public static void LoadInto(Server server) => server.Load(new Module("Doors") { Types = [Door] }).Handle(Open, _ => Task.CompletedTask);
}

/// <summary>What the console offers, worked out from the description and the copy alone, is what the server allows (Type descriptions, "What a client does with it").</summary>
[TestClass]
public sealed class OffersTests
{
    /// <summary>The sample tree with doors, and accounts that have random roles in it.</summary>
    private static async Task<(TestServer Test, string[] Accounts)> StartAsync(Random random)
    {
        var test = await TestServer.StartAsync(Doors.LoadInto);
        var permissions = test.Engine.Schema.Modules.SelectMany(m => m.Permissions).Select(p => p.Name).ToArray();
        string[] places = ["root", "north", "A", "B"], nodes = ["root", "north", "A", "B", "ra", "rb", "a1", "a2", "b1", "ga", "door", "olga", "operator"];
        var accounts = Enumerable.Range(0, 8).Select(i => $"account {random.Next()}").ToArray();
        await test.Do(null, s =>
        {
            s.Set(Id("ra"), State, RecorderState.Online);
            s.Create(Doors.Door, Id("A"), v => v.Set(Doors.Locked, random.Next(2) == 0), Id("door"));
            foreach (var account in accounts)
                AddAccount(s, Randomly.Pick(random, places), $"role of {account}", account, Some(nodes), Some(permissions));
        });
        return (test, ["boss", "gus", "tom", "olga", "max", "ada", .. accounts]);

        string[] Some(string[] all) => [.. all.OrderBy(_ => random.Next()).Take(random.Next(1, 5))];
    }

    [TestMethod]
    public async Task What_the_console_offers_is_what_the_server_allows()
    {
        var random = new Random(1);
        var concluded = new SortedDictionary<string, int>();
        void Check(string what, bool offers, IEnumerable<Problem> problems, string[] refusals, string details)
        {
            var refused = problems.FirstOrDefault(p => refusals.Contains(p.Name));
            Assert.AreEqual(offers, refused is null, $"{what}: {details}: {refused?.Text}");
            var key = $"{what}: {(offers ? "offered" : "not offered")}";
            concluded[key] = concluded.GetValueOrDefault(key) + 1;
        }

        for (var world = 0; world < 3; world++)
        {
            var (test, accounts) = await StartAsync(random);
            foreach (var account in accounts)
            {
                var copy = test.NewCopy();
                copy.Apply(test.Follow(account).Next()!);
                var reader = copy.Read();
                var description = GuiConsole.Description.Of(reader.Schema);
                IReadOnlyList<Problem> ProblemsOf(Action<Scope> work)
                {
                    var scope = test.Begin(account);
                    work(scope);
                    return scope.Problems();
                }

                foreach (var id in Randomly.Nodes(reader))
                {
                    var node = reader.Get(id);
                    var type = description.FindType(node.Type.Name)!;
                    var details = $"{account} on {NameOf(id)}";
                    foreach (var property in type.Properties)
                    {
                        if (property.Shape is Shape.Property or Shape.Map)
                        {
                            var value = property.Choices is { } choices ? choices[0] : RandomValues.AnyOf(property.ValueType!, [], random).ToJsonString();
                            Check("edit", Offers.MayEdit(node, property), ProblemsOf(s => Write(s, value)), ["Strom.Forbidden"], $"{details}: {property.Name}");
                        }
                        else if (Offers.MayEdit(node, property))
                        {
                            foreach (var target in Randomly.Nodes(reader))
                                Check("refer", Offers.MayReferTo(reader.Get(target), property), ProblemsOf(s => Write(s, $"\"{target}\"")), ["Strom.Forbidden", "Strom.WrongTarget", "Strom.NotFound"], $"{details}: {property.Name} to {NameOf(target)}");
                        }

                        void Write(Scope s, string json)
                        {
                            if (property.Shape is Shape.Property or Shape.Ref)
                                s.Set(id, property.Name, json);
                            else
                                s.Put(id, property.Name, property.Shape == Shape.Refs ? json[1..^1] : "key", property.Shape == Shape.Refs ? (property.ValueType is null ? null : RandomValues.AnyOf(property.ValueType, [], random).ToJsonString()) : json);
                        }
                    }
                    foreach (var created in description.Types)
                        Check("create", Offers.MayCreate(node, created), ProblemsOf(s => s.Create(created.Name, id, null, Uuid.NewRandom())), ["Strom.Forbidden", "Strom.WrongParent"], $"{details}: {created.Name}");
                    Check("delete", Offers.MayDelete(node, type), ProblemsOf(s => s.Delete(id)), ["Strom.Forbidden", "Strom.IsRoot"], details);

                    foreach (var action in type.Actions)
                    {
                        if (Offers.MayInvoke(node, type, action) is not { } may)
                        {
                            concluded["invoke: cannot tell"] = concluded.GetValueOrDefault("invoke: cannot tell") + 1;
                            continue;
                        }
                        Check("invoke", may, FormOf(null), ["Strom.Forbidden", "Strom.NotNow"], $"{details}: {action.Name}");
                        if (!may)
                            continue;
                        foreach (var argument in action.Arguments.Where(a => a.Shape is Shape.Ref or Shape.Refs))
                            foreach (var target in Randomly.Nodes(reader))
                            {
                                var json = argument.Shape == Shape.Ref ? $"\"{target}\"" : $"[\"{target}\"]";
                                Check("refer in an argument", Offers.MayReferTo(reader.Get(target), argument), FormOf($$"""{"{{argument.Name}}": {{json}}}"""), ["Strom.Forbidden", "Strom.WrongTarget", "Strom.NotFound"], $"{details}: {action.Name}: {argument.Name} to {NameOf(target)}");
                            }

                        IReadOnlyList<Problem> FormOf(string? arguments)
                        {
                            try
                            {
                                return test.Engine.FormOf(Id(account), id, action.Name, arguments).Problems;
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
            Assert.IsTrue(concluded.GetValueOrDefault($"{what}: offered") >= 10 && concluded.GetValueOrDefault($"{what}: not offered") >= 10, $"{what}: too few conclusions");
        Assert.IsGreaterThan(0, concluded["invoke: cannot tell"]);
    }

    [TestMethod]
    public async Task An_action_whose_condition_the_account_cannot_read_cannot_be_told()
    {
        var test = await TestServer.StartAsync(Doors.LoadInto);
        await test.Do(null, s => s.Create(Doors.Door, Id("A"), null, Id("door")));
        Reader CopyOf(string account)
        {
            var copy = test.NewCopy();
            copy.Apply(test.Follow(account).Next()!);
            return copy.Read();
        }
        bool? MayOpen(string account)
        {
            var copy = CopyOf(account);
            var type = GuiConsole.Description.Of(copy.Schema).FindType(Doors.Door.Name)!;
            return Offers.MayInvoke(copy.Get(Id("door")), type, type.FindAction(Doors.Open.Name)!);
        }

        Assert.IsNull(MayOpen("olga"), "she may open doors, but does not read whether this one is locked");
        Assert.IsTrue(MayOpen("ada"));
        await test.Do(null, s => s.Set(Id("door"), Doors.Locked, true));
        Assert.IsFalse(MayOpen("ada"));
        Assert.IsNull(MayOpen("olga"));
    }

    [TestMethod]
    public async Task An_action_that_is_not_available_says_which_condition_does_not_hold()
    {
        var test = await TestServer.StartAsync(Doors.LoadInto);
        await test.Do(null, s => s.Create(Doors.Door, Id("A"), v => v.Set(Doors.Locked, true), Id("door")));
        IReadOnlyList<ActionOffer> OffersOf(string account)
        {
            var copy = test.NewCopy();
            copy.Apply(test.Follow(account).Next()!);
            var node = copy.Read().Get(Id("door"));
            return Actions.OffersOf(node, GuiConsole.Description.Of(copy.Read().Schema).FindType(Doors.Door.Name)!);
        }

        var offer = OffersOf("ada").Single();
        Assert.AreEqual((Doors.Open.Name, (bool?)false), (offer.Action.Name, offer.May));
        Assert.AreEqual("Needs Locked to be No.", offer.Why);
        Assert.IsTrue(OffersOf("olga") is [{ May: null, Why: null }], "she cannot tell, so she is not told why");
    }
}
