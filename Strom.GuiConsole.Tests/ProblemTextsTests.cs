using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What the console says about the server's problems: its own text for each problem in the core's table under Errors, with display names, settings and labels, and the server's text for any other.</summary>
[TestClass]
public sealed class ProblemTextsTests
{
    private static readonly Property<string> Code = new("X.Code") { Pattern = "[a-z]+" };
    private static readonly Property<string> Size = new("X.Size") { Choices = ["s", "m"] };
    private static readonly Map<int> Marks = new("X.Marks") { MaxCount = 2 };
    private static readonly Ref To = new("X.To") { To = () => [Channel] };
    private static readonly Ref On = new("X.On") { To = () => [Recorder], Essential = true };
    private static readonly Refs Shown = new("X.Shown") { To = () => [Channel] };
    private static readonly NodeType Thing = new("X.Thing") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Code, Size, Marks, To, On, Shown] };
    private static readonly NodeAction Check = new("X.Check", LiveView) { Arguments = [Code, To] };

    private static async Task<Connected> StartAsync()
    {
        var test = await TestServer.StartAsync(s => s
            .Load(new Module("X") { Types = [Thing], Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [Check] }] })
            .Handle(Check, _ => Task.CompletedTask));
        await test.Do(null, s => s.Create(Thing, Id("A"), v => v.Set(Core.Name, "Thing 1").Set(On, Id("ra")), Id("t")));
        return await Connected.StartAsync(test, "ada");
    }

    /// <summary>What the console says about the problems that the server finds with the writes, whether it answers with problems or refuses.</summary>
    private static async Task<string> SaysAsync(Connected c, ProblemTexts texts, Action<Writes> writes)
    {
        try
        {
            return texts.TextOf((await c.Connection.FormAsync(writes)).Problems);
        }
        catch (Refused refused)
        {
            return texts.TextOf(refused);
        }
    }

    private static string Json(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    [TestMethod]
    public async Task Each_problem_with_an_edit_is_said_with_display_names_settings_and_labels()
    {
        await using var c = await StartAsync();
        var texts = new ProblemTexts(c.Copy);
        var cases = new (Action<Writes> Writes, string Said)[]
        {
            (w => w.Set(Id("ra"), Host.Name, Json("")), "Host is needed."),
            (w => w.Set(Id("ra"), Port.Name, "0"), "Port is at least 1."),
            (w => w.Set(Id("ra"), Port.Name, "65536"), "Port is at most 65535."),
            (w => w.Set(Id("ra"), Host.Name, Json(new string('h', 256))), "Host has at most 255 characters."),
            (w => w.Set(Id("t"), Code.Name, Json("A1")), "Code matches the pattern [a-z]+."),
            (w => w.Set(Id("t"), Size.Name, Json("xl")), "Size is one of s, m."),
            (w => { w.Put(Id("t"), Marks.Name, "a", "1"); w.Put(Id("t"), Marks.Name, "b", "2"); w.Put(Id("t"), Marks.Name, "c", "3"); }, "Marks has at most 2 elements."),
            (w => w.Set(Id("ra"), Port.Name, Json("eight")), "This is not a valid value for Port."),
            (w => w.Set(Id("ra"), Host.Name, Json(new string('h', 70_000))), "The value for Host is larger than 64 KiB."),
            (w => w.Set(Id("t"), To.Name, Json(Id("ra").ToString())), "To cannot refer to a node of that type."),
            (w => w.Set(Id("t"), On.Name, null), "Thing 1 cannot exist without the node that On refers to."),
            (w => w.Expect(Id("ra"), Port.Name, null, "1"), "Port of Recorder 1 has changed since you saw it."),
            (w => w.Put(Id("t"), Shown.Name, Id("a1").ToString(), null, before: Id("a2")), "Shown of Thing 1 has changed since you saw it."),
        };
        foreach (var (writes, said) in cases)
            Assert.AreEqual(said, await SaysAsync(c, texts, writes));
        Assert.AreEqual("A key in Marks has 1 to 255 characters.", texts.TextOf(new Problem(Why.Invalid, "Strom.NoKey", "the server's text", null, Marks.Name)));
    }

    [TestMethod]
    public async Task A_new_node_is_named_by_its_type_and_a_rule_by_its_text()
    {
        await using var c = await StartAsync();
        var recorder = new CreationForm(c.Copy, Id("A"), c.TypeOf(Recorder.Name), Uuid.NewRandom(), []);
        var said = await SaysAsync(c, recorder.TextsIn(c.Copy), w => w.Create(Recorder.Name, Id("A"), $$"""{"Cctv.Host":"10.0.0.A"}""", recorder.Id));
        const string New = "Recorder has a host and port of its own.", Old = "Recorder 1 has a host and port of its own.";
        CollectionAssert.Contains(new[] { $"{New} {Old}", $"{Old} {New}" }, said, "the new recorder and the one with its host, in the kernel's order, which depends on the new id");

        var thing = new CreationForm(c.Copy, Id("A"), c.TypeOf(Thing.Name), Uuid.NewRandom(), []);
        Assert.AreEqual("Thing would not exist.", await SaysAsync(c, thing.TextsIn(c.Copy), w => w.Create(Thing.Name, Id("A"), $$"""{"Strom.Name":"Thing 2"}""", thing.Id)));
    }

    [TestMethod]
    public async Task A_problem_with_an_argument_is_said_with_the_argument_s_display_name()
    {
        await using var c = await StartAsync();
        var form = new ArgumentForm(c.Copy, Id("A"), c.TypeOf(Core.Ambit.Name).FindAction(Check.Name)!, null);
        var problems = (await c.Connection.ActionFormAsync(Id("A"), Check.Name, $$"""{"X.Code":"A1","X.To":"{{Id("ra")}}"}""")).Problems;
        Assert.AreEqual("Code matches the pattern [a-z]+. To cannot refer to a node of that type.", form.TextsIn(c.Copy).TextOf(problems));
    }

    [TestMethod]
    public async Task Any_other_problem_keeps_the_server_s_text()
    {
        await using var c = await StartAsync();
        var texts = new ProblemTexts(c.Copy);
        Assert.AreEqual("the server's text", texts.TextOf(new Problem(Why.Invalid, "Cctv.HostChanged", "the server's text", Id("ra"), Host.Name)), "a module's own refusal");
        Assert.AreEqual("the server's text", texts.TextOf(new Problem(Why.Forbidden, "Strom.Forbidden", "the server's text", Id("ra"), null)), "a problem that is not in the table");
        Assert.AreEqual("the server's text", texts.TextOf(new Problem(Why.Invalid, "Strom.Required", "the server's text", null, "X.Unknown")), "a property that the description does not have");
        Assert.AreEqual("the server's text", texts.TextOf(new Problem(Why.Invalid, "X.Unknown", "the server's text", Id("ra"), null)), "a rule that the type does not have");
    }
}
