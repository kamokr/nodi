using System.Text.Json;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>The problems with what a request writes or sends carry the names and subjects that the core's Errors table gives, so that a client can give each a text of its own.</summary>
[TestClass]
public sealed class ProblemTests
{
    private static readonly Property<string> Code = new("X.Code") { Pattern = "[a-z]+" };
    private static readonly Property<string> Size = new("X.Size") { Choices = ["s", "m"] };
    private static readonly Map<int> Marks = new("X.Marks") { MaxCount = 1 };
    private static readonly Property<FileRef> Icon = new("X.Icon") { MaxSize = 5, Accept = ["image/*"] };
    private static readonly Property<FileRef> Attached = new("X.Attached");
    private static readonly Ref To = new("X.To") { To = () => [Channel] };
    private static readonly Ref On = new("X.On") { To = () => [Recorder], Essential = true };
    private static readonly Refs Shown = new("X.Shown") { To = () => [Channel] };
    private static readonly NodeType Thing = new("X.Thing") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, Code, Size, Marks, To, On, Shown, Icon, Attached] };
    private static readonly NodeAction Check = new("X.Check", LiveView) { Arguments = [Code, To, Icon] };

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
        var (scope, none) = (t.Begin(), Papers.Unknown);
        var file = await scope.CreateFileAsync("a.pdf", "application/pdf", Papers.Bytes(6));
        scope.Set(Id("t"), Attached, file);
        await scope.CommitAsync();
        var cases = new (Action<Scope> Work, Why Why, string Name, string? Node, string? Property)[]
        {
            (s => s.Create(Recorder, Id("A"), null, Id("r2")), Why.Invalid, "Nodi.Required", "r2", "Cctv.Host"),
            (s => s.Set(Id("ra"), Port, 0), Why.Invalid, "Nodi.Min", "ra", "Cctv.Port"),
            (s => s.Set(Id("ra"), Port, 65536), Why.Invalid, "Nodi.Max", "ra", "Cctv.Port"),
            (s => s.Set(Id("ra"), Host, new string('h', 256)), Why.Invalid, "Nodi.MaxLength", "ra", "Cctv.Host"),
            (s => s.Set(Id("t"), Code, "A1"), Why.Invalid, "Nodi.Pattern", "t", "X.Code"),
            (s => s.Set(Id("t"), Size, "xl"), Why.Invalid, "Nodi.Choices", "t", "X.Size"),
            (s => { s.Put(Id("t"), Marks, "a", 1); s.Put(Id("t"), Marks, "b", 2); }, Why.Invalid, "Nodi.MaxCount", "t", "X.Marks"),
            (s => s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("r2")), Why.Invalid, "Cctv.OwnHost", "r2", null),
            (s => s.Set(Id("ra"), "Cctv.Port", "\"eight\""), Why.Invalid, "Nodi.NoValue", null, "Cctv.Port"),
            (s => s.Set(Id("ra"), Host, new string('h', 70_000)), Why.Invalid, "Nodi.TooLong", null, "Cctv.Host"),
            (s => s.Put(Id("t"), Marks, "", 1), Why.Invalid, "Nodi.NoKey", null, "X.Marks"),
            (s => s.Set(Id("t"), To, Id("ra")), Why.Invalid, "Nodi.WrongTarget", "t", "X.To"),
            (s => s.Set(Id("t"), Icon, file), Why.Invalid, "Nodi.MaxSize", "t", "X.Icon"),
            (s => s.Set(Id("t"), Icon, file), Why.Invalid, "Nodi.Accept", "t", "X.Icon"),
            (s => s.Set(Id("t"), Icon, none), Why.NotFound, "Nodi.NoFile", "t", "X.Icon"),
            (s => s.Clear(Id("t"), On), Why.Invalid, "Nodi.Essential", "t", "X.On"),
            (s => s.Create(Thing, Id("A"), v => v.Set(Core.Name, "u"), Id("u")), Why.Invalid, "Nodi.WouldNotExist", "u", null),
            (s => s.Expect(Id("ra"), Port, 1), Why.Conflict, "Nodi.NotAsSeen", "ra", "Cctv.Port"),
            (s => s.Put(Id("t"), Shown, Id("a1"), before: Id("a2")), Why.Conflict, "Nodi.NotInList", "t", "X.Shown"),
        };
        foreach (var (work, why, name, node, property) in cases)
            Carries(await t.Fails(why, null, work), why, name, node, property);
    }

    [TestMethod]
    public async Task A_problem_with_an_argument_names_no_node()
    {
        var t = await StartAsync();
        var refused = await Fails(Why.Invalid, () => t.Invoke("boss", "A", Check, v => v.Set(Code, "A1").Set(To, Id("ra"))));
        Carries(refused, Why.Invalid, "Nodi.Pattern", null, "X.Code");
        Carries(refused, Why.Invalid, "Nodi.WrongTarget", null, "X.To");
        refused = await Fails(Why.Invalid, () => t.Invoke("boss", "A", Check, v => v.Set(Icon, Papers.Unknown)));
        Carries(refused, Why.Invalid, "Nodi.MaxSize", null, "X.Icon");
        Carries(refused, Why.NotFound, "Nodi.NoFile", null, "X.Icon");
    }

    private static void Carries(Refused refused, Why why, string name, string? node, string? property)
        => Assert.IsTrue(refused.Problems.Any(p => (p.Why, p.Name, p.Node, p.Property) == (why, name, node is null ? null : Id(node), property)),
            $"{name}: {JsonSerializer.Serialize(refused.Problems.Select(p => new { p.Why, p.Name, Node = p.Node is { } id ? NameOf(id) : null, p.Property }))}");
}
