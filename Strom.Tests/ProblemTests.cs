using System.Text.Json;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The problems with what a request writes or sends carry the names and subjects that the core's Errors table gives, so that a client can give each a text of its own.</summary>
[TestClass]
public sealed class ProblemTests
{
    private static readonly Property<string> Code = new("X.Code") { Pattern = "[a-z]+" };
    private static readonly Property<string> Size = new("X.Size") { Choices = ["s", "m"] };
    private static readonly Map<int> Marks = new("X.Marks") { MaxCount = 1 };
    private static readonly Ref To = new("X.To") { To = () => [Channel] };
    private static readonly Ref On = new("X.On") { To = () => [Recorder], Essential = true };
    private static readonly Refs Shown = new("X.Shown") { To = () => [Channel] };
    private static readonly NodeType Thing = new("X.Thing") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, Code, Size, Marks, To, On, Shown] };
    private static readonly NodeAction Check = new("X.Check", LiveView) { Arguments = [Code, To] };

    private static async Task<TestServer> StartAsync()
    {
        var t = await TestServer.StartAsync(s => s
            .Load(new Module("X") { Types = [Thing], Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [Check] }] })
            .Handle(Check, _ => Task.CompletedTask));
        await t.Do(null, s => s.Create(Thing, Id("A"), v => v.Set(Core.Name, "t").Set(On, Id("ra")), Id("t")));
        return t;
    }

    [TestMethod]
    public async Task Each_problem_with_a_write_carries_the_name_reason_node_and_property_of_the_table()
    {
        var t = await StartAsync();
        var cases = new (Action<Scope> Work, Why Why, string Name, string? Node, string? Property)[]
        {
            (s => s.Create(Recorder, Id("A"), null, Id("r2")), Why.Invalid, "Strom.Required", "r2", "Cctv.Host"),
            (s => s.Set(Id("ra"), Port, 0), Why.Invalid, "Strom.Min", "ra", "Cctv.Port"),
            (s => s.Set(Id("ra"), Port, 65536), Why.Invalid, "Strom.Max", "ra", "Cctv.Port"),
            (s => s.Set(Id("ra"), Host, new string('h', 256)), Why.Invalid, "Strom.MaxLength", "ra", "Cctv.Host"),
            (s => s.Set(Id("t"), Code, "A1"), Why.Invalid, "Strom.Pattern", "t", "X.Code"),
            (s => s.Set(Id("t"), Size, "xl"), Why.Invalid, "Strom.Choices", "t", "X.Size"),
            (s => { s.Put(Id("t"), Marks, "a", 1); s.Put(Id("t"), Marks, "b", 2); }, Why.Invalid, "Strom.MaxCount", "t", "X.Marks"),
            (s => s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("r2")), Why.Invalid, "Cctv.OwnHost", "r2", null),
            (s => s.Set(Id("ra"), "Cctv.Port", "\"eight\""), Why.Invalid, "Strom.NoValue", null, "Cctv.Port"),
            (s => s.Set(Id("ra"), Host, new string('h', 70_000)), Why.Invalid, "Strom.TooLong", null, "Cctv.Host"),
            (s => s.Put(Id("t"), Marks, "", 1), Why.Invalid, "Strom.NoKey", null, "X.Marks"),
            (s => s.Set(Id("t"), To, Id("ra")), Why.Invalid, "Strom.WrongTarget", "t", "X.To"),
            (s => s.Clear(Id("t"), On), Why.Invalid, "Strom.Essential", "t", "X.On"),
            (s => s.Create(Thing, Id("A"), v => v.Set(Core.Name, "u"), Id("u")), Why.Invalid, "Strom.WouldNotExist", "u", null),
            (s => s.Expect(Id("ra"), Port, 1), Why.Conflict, "Strom.NotAsSeen", "ra", "Cctv.Port"),
            (s => s.Put(Id("t"), Shown, Id("a1"), before: Id("a2")), Why.Conflict, "Strom.NotInList", "t", "X.Shown"),
        };
        foreach (var (work, why, name, node, property) in cases)
            Carries(await t.Fails(why, null, work), why, name, node, property);
    }

    [TestMethod]
    public async Task A_problem_with_an_argument_names_no_node()
    {
        var t = await StartAsync();
        var refused = await Fails(Why.Invalid, () => t.Invoke("boss", "A", Check, v => v.Set(Code, "A1").Set(To, Id("ra"))));
        Carries(refused, Why.Invalid, "Strom.Pattern", null, "X.Code");
        Carries(refused, Why.Invalid, "Strom.WrongTarget", null, "X.To");
    }

    private static void Carries(Refused refused, Why why, string name, string? node, string? property)
        => Assert.IsTrue(refused.Problems.Any(p => (p.Why, p.Name, p.Node, p.Property) == (why, name, node is null ? null : Id(node), property)),
            $"{name}: {JsonSerializer.Serialize(refused.Problems.Select(p => new { p.Why, p.Name, Node = p.Node is { } id ? NameOf(id) : null, p.Property }))}");
}
