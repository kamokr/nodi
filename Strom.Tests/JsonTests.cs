using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Names and JSON from outside the server: names as the loaded modules declare them, values deserialized strictly (W9, and the Gateway's G9).</summary>
[TestClass]
public sealed class JsonTests
{
    private static readonly Property<Tag> Place = new("Probe.Place");
    private static readonly Refs<int> Positions = new("Probe.Positions") { To = () => [Channel] };
    private static readonly NodeType Thing = new("Probe.Thing") { Under = () => [Core.Ambit], Manage = Management, Read = LiveView, Properties = [Core.Name, Place, Positions] };
    private static readonly Module Probe = new("Probe") { Types = [Thing] };

    private static readonly string A1 = Id("a1").ToString(), A2 = Id("a2").ToString(), B1 = Id("b1").ToString();

    private static Task<TestServer> StartAsync() => TestServer.StartAsync(s => s.Load(Probe));

    [TestMethod]
    public async Task Names_and_JSON_write_what_descriptors_and_values_write()
    {
        var (typed, named) = (await StartAsync(), await StartAsync());
        await typed.Do("boss", s =>
        {
            s.Create(Thing, Id("A"), v => v.Set(Core.Name, "t").Set(Place, new Tag("north")).Put(Positions, Id("a1"), 1).Put(Positions, Id("a2"), 2), Id("t"));
            s.Create(Thing, Id("B"), v => v.Set(Core.Name, "u").Set(Place, null), Id("u"));
            s.Create(Group, Id("A"), v => v.Set(Core.Name, "g").Put(Channels, Id("a2")).Put(Channels, Id("a1")), Id("g"));
            s.Set(Id("ra"), Host, "h");
            s.Set(Id("ra"), Port, 8001);
            s.Clear(Id("rb"), Port);
            s.Put(Id("ra"), Core.Tags, "Entrance", new Tag("x"));
            s.Put(Id("ga"), Channels, Id("b1"), before: Id("a1"));
            s.Remove(Id("ga"), Channels, Id("a2"));
            s.Set(Id("ra"), Password, new Secret("pw"));
            s.Set(Id("a1"), Core.Name, "Gate");
        });
        await named.Do("boss", s =>
        {
            s.Create("Probe.Thing", Id("A"), $$$"""{"Strom.Name": "t", "Probe.Place": {"value": "north", "description": null}, "Probe.Positions": {"{{{A1}}}": 1, "{{{A2}}}": 2}}""", Id("t"));
            s.Create("Probe.Thing", Id("B"), """{"Strom.Name": "u", "Probe.Place": null}""", Id("u"));
            s.Create("Cctv.Group", Id("A"), $$"""{"Cctv.Channels": ["{{A2}}", "{{A1}}"], "Strom.Name": "g"}""", Id("g"));
            s.Set(Id("ra"), "Cctv.Host", "\"h\"");
            s.Set(Id("ra"), "Cctv.Port", "8001");
            s.Set(Id("rb"), "Cctv.Port", null);
            s.Put(Id("ra"), "Strom.Tags", "Entrance", """{"value": "x"}""");
            s.Put(Id("ga"), "Cctv.Channels", B1, null, before: Id("a1"));
            s.Remove(Id("ga"), "Cctv.Channels", A2);
            s.Set(Id("ra"), "Cctv.Password", "\"pw\"");
            s.Set(Id("a1"), "Strom.Name", "\"Gate\"");
        });
        var (one, other) = (Randomly.Fresh(typed.Engine, null), Randomly.Fresh(named.Engine, null));
        Assert.IsTrue(one.SetEquals(other), Randomly.Difference(one, other));
        Assert.AreEqual("b1 a1", Names(named.Read().Get(Id("ga")).Get(Channels)));
    }

    [TestMethod]
    public async Task What_comes_from_outside_is_read_strictly_and_refused_before_anything_is_written()
    {
        var t = await StartAsync();
        var (sequence, id) = (t.Engine.Sequence, Uuid.NewRandom().ToString());
        (string Name, string? Text, Action<Scope> Work)[] cases =
        [
            ("Strom.NoValue", null, s => s.Set(Id("ra"), "Cctv.Port", "\"8001\"")),
            ("Strom.NoValue", null, s => s.Set(Id("ra"), "Cctv.Port", "8001.5")),
            ("Strom.NoValue", null, s => s.Set(Id("ra"), "Cctv.Port", "null")),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Strom.Tags", "E", """{"value": "x", "colour": "red"}""")),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Strom.Tags", "E", """{"value": "x", "value": "y"}""")),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Strom.Tags", "E", """{"Value": "x"}""")),
            ("Strom.NoValue", null, s => s.Set(Id("ra"), "Cctv.Password", "true")),
            ("Strom.NoValue", null, s => s.Set(Id("ra"), "Cctv.State", "1")),
            ("Strom.NoValue", null, s => s.Create("Cctv.Recorder", Id("A"), """{"Cctv.Host": "a", "Cctv.Host": "b"}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Probe.Thing", Id("A"), """{"Strom.Name": "t", "Probe.Positions": []}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Probe.Thing", Id("A"), $$$"""{"Strom.Name": "t", "Probe.Positions": {"{{{A1}}}": "1"}}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Probe.Thing", Id("A"), """{"Strom.Name": "t", "Probe.Positions": {"a1": 1}}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Cctv.Group", Id("A"), $$"""{"Cctv.Channels": ["{{A1}}", "{{A1}}"]}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Cctv.Group", Id("A"), """{"Cctv.Channels": [1]}""", Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Create("Cctv.Group", Id("A"), """{"Cctv.Channels": {}}""", Uuid.Parse(id))),
            ("Strom.NoProperty", "Cctv.Recorder has no Cctv.Hots.", s => s.Create("Cctv.Recorder", Id("A"), """{"Cctv.Hots": "a"}""", Uuid.Parse(id))),
            ("Strom.NoProperty", "Cctv.Recorder has no Strom.Type.", s => s.Create("Cctv.Recorder", Id("A"), """{"Strom.Type": "Cctv.Recorder"}""", Uuid.Parse(id))),
            ("Strom.NoProperty", "Cctv.Recorder has no Cctv.Hots.", s => s.Set(Id("ra"), "Cctv.Hots", "\"x\"")),
            ("Strom.NoProperty", "Cctv.Recorder has no cctv.host.", s => s.Set(Id("ra"), "cctv.host", "\"x\"")),
            ("Strom.NoProperty", "A node has no Cctv.Hots.", s => s.Set(Uuid.NewRandom(), "Cctv.Hots", "\"x\"")),
            ("Strom.NoProperty", "Cctv.Recorder has no Cctv.Hots.", s => s.ExpectNothing(Id("ra"), "Cctv.Hots")),
            ("Strom.NoType", "There is no type Cctv.Recordr.", s => s.Create("Cctv.Recordr", Id("A"), null, Uuid.Parse(id))),
            ("Strom.NoValue", null, s => s.Set(Id("ga"), "Cctv.Channels", "[]")),
            ("Strom.NoValue", null, s => s.Set(Id("ga"), "Cctv.Channels", null)),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Cctv.Host", "k", "\"v\"")),
            ("Strom.NoValue", null, s => s.Put(Id("ga"), "Cctv.Channels", A1, "1")),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Strom.Tags", "E", null)),
            ("Strom.NoValue", null, s => s.Put(Id("ra"), "Strom.Tags", "E", """{"value": "x"}""", before: Id("a1"))),
            ("Strom.NoValue", null, s => s.Put(Id("ga"), "Cctv.Channels", "a1", null)),
            ("Strom.NoValue", null, s => s.Put(Id("ga"), "Cctv.Channels", Uuid.Empty.ToString(), null)),
            ("Strom.NoKey", null, s => s.Put(Id("ra"), "Strom.Tags", "", """{"value": "x"}""")),
            ("Strom.NoValue", null, s => s.Remove(Id("ra"), "Cctv.Host", "k")),
            ("Strom.NoValue", null, s => s.Remove(Id("ga"), "Cctv.Channels", "a1")),
        ];
        foreach (var ((name, text, work), i) in cases.Select((c, i) => (c, i)))
        {
            var refused = Assert.ThrowsExactly<Refused>(() => work(t.Begin("boss")), $"case {i}: {name}");
            Assert.AreEqual((Why.Invalid, name), (refused.Why, refused.Name), refused.Message);
            if (text is not null)
                Assert.AreEqual(text, refused.Problems[0].Text);
        }
        var undeclared = await t.Fails(Why.Invalid, "boss", s => s.Set(Id("ra"), "Cctv.Shown", $"\"{A1}\""));   // the commit finds that the type lacks it
        Assert.AreEqual(("Strom.NoProperty", "Cctv.Recorder has no Cctv.Shown.", "Cctv.Shown"), (undeclared.Name, undeclared.Problems[0].Text, undeclared.Problems[0].Property));
        Assert.AreEqual(sequence, t.Engine.Sequence);
    }

    [TestMethod]
    public async Task What_a_person_saw_is_the_JSON_of_their_copy()
    {
        var t = await StartAsync();
        await t.Do("tom", s =>
        {
            s.Expect(Id("ra"), "Cctv.Host", null, "\"10.0.0.A\"");
            s.Expect(Id("ra"), "Cctv.Firmware", null, null);
            s.Expect(Id("ra"), "Cctv.Password", null, "true");   // an account reads only that there is one
            s.Expect(Id("ra"), "Strom.Tags", "E", null);
            s.Expect(Id("ga"), "Cctv.Channels", A1, "true");
            s.Expect(Id("ga"), "Cctv.Channels", B1, "false");
            s.ExpectNothing(Id("ra"), "Cctv.Firmware");
        });
        await t.Do("olga", s => s.Expect(Id("ra"), "Cctv.Password", null, null));   // what she may not read holds nothing for her
        await t.Do("tom", s => s.Put(Id("ra"), Core.Tags, "E", new Tag("x")));
        await t.Do("tom", s => s.Expect(Id("ra"), "Strom.Tags", "E", """{"value": "x"}"""));   // as it is serialized again

        foreach (var notSo in new Action<Scope>[]
        {
            s => s.Expect(Id("ra"), "Cctv.Host", null, "\"other\""),
            s => s.Expect(Id("ra"), "Cctv.Host", null, null),
            s => s.Expect(Id("ra"), "Cctv.Password", null, "\"device\""),
            s => s.Expect(Id("ga"), "Cctv.Channels", A1, "false"),
            s => s.ExpectNothing(Id("ra"), "Cctv.Host"),
        })
            await t.Fails(Why.Conflict, "tom", notSo);
        foreach (var noValue in new Action<Scope>[]
        {
            s => s.Expect(Id("ga"), "Cctv.Channels", A1, "1"),
            s => s.Expect(Id("ga"), "Cctv.Channels", A1, null),
            s => s.Expect(Id("ga"), "Cctv.Channels", null, "true"),
            s => s.Expect(Id("ra"), "Cctv.Host", "k", "\"h\""),
            s => s.Expect(Id("ra"), "Cctv.Port", null, "\"8000\""),
        })
            Assert.AreEqual("Strom.NoValue", (await t.Fails(Why.Invalid, "tom", noValue)).Name);
    }

    [TestMethod]
    public async Task Actions_are_invoked_by_name_with_arguments_as_values_objects()
    {
        var t = await StartAsync();
        var (boss, ra) = (Id("boss"), Id("ra"));
        var answer = await t.Engine.InvokeAsync(boss, ra, "Cctv.Export", $$"""{"Cctv.Exported": ["{{A1}}", "{{A2}}"]}""");
        Assert.AreEqual("""{"Cctv.Count":2}""", answer.Results.ToJson());

        foreach (var (name, text, call) in new (string, string?, Func<Task>)[]
        {
            ("Strom.NoAction", "Cctv.Recorder has no Cctv.Exprt.", () => t.Engine.InvokeAsync(boss, ra, "Cctv.Exprt", null)),
            ("Strom.NoAction", "Cctv.Recorder has no Cctv.Move.", () => t.Engine.InvokeAsync(boss, ra, "Cctv.Move", null)),
            ("Strom.NotFound", null, () => t.Engine.InvokeAsync(boss, Uuid.NewRandom(), "Cctv.Export", null)),
            ("Strom.NotFound", null, () => t.Engine.InvokeAsync(Id("olga"), Id("rb"), "Cctv.Exprt", null)),
            ("Strom.NoProperty", "Cctv.Export has no Cctv.Count.", () => t.Engine.InvokeAsync(boss, ra, "Cctv.Export", """{"Cctv.Count": 1}""")),
            ("Strom.NoValue", null, () => t.Engine.InvokeAsync(boss, ra, "Cctv.Export", $$"""{"Cctv.Exported": ["{{A1}}"], "Cctv.Exported": []}""")),
            ("Strom.NoValue", null, () => t.Engine.InvokeAsync(boss, ra, "Cctv.Export", $$"""{"Cctv.Exported": ["{{A1}}", "{{A1}}"]}""")),
            ("Strom.Required", null, () => t.Engine.InvokeAsync(boss, ra, "Cctv.Export", "{}")),
        })
        {
            var refused = await Assert.ThrowsExactlyAsync<Refused>(call, name);
            Assert.AreEqual(name, refused.Name, refused.Message);
            if (text is not null)
                Assert.AreEqual(text, refused.Problems[0].Text);
        }

        var form = t.Engine.FormOf(boss, ra, "Cctv.Export", "{}");
        Assert.AreEqual(("{}", "Strom.Required"), (form.Arguments.ToJson(), form.Problems.Single().Name));
        Assert.AreEqual("""{"Strom.NewPassword":true}""", t.Engine.FormOf(boss, Id("olga"), "Strom.SetPassword", """{"Strom.NewPassword": "x"}""").Arguments.ToJson());
        Assert.AreEqual("Strom.NoAction", Assert.ThrowsExactly<Refused>(() => t.Engine.FormOf(boss, ra, "Cctv.Exprt", null)).Name);
    }

    [TestMethod]
    public void Values_are_written_as_values_objects_and_read_back()
    {
        var json = $$"""{"Cctv.At":"2026-12-08T14:30:00+01:00","Cctv.Interrupted":["{{A2}}","{{A1}}"]}""";
        var read = Values.FromJson(json, Restarted.Payload);
        Assert.AreEqual(json, read.ToJson());
        Assert.AreEqual("a2 a1", Names(read.Get(Interrupted)));
        Assert.AreEqual(new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.FromHours(1)), read.Get(At));
        Assert.AreEqual("""{"Cctv.At":"2026-12-08T14:30:00+01:00"}""", Values.FromJson("""{"Cctv.Other": 1, "Cctv.At": "2026-12-08T14:30:00+01:00", "Cctv.Interrupted": null}""", Restarted.Payload).ToJson());

        var values = new Values().Set(Host, "h").Set(Firmware, null).Put(Core.Tags, "E", new Tag("x")).Put(Positions, Id("a1"), 7).Set(Shown, Id("a2")).Set(Password, new Secret("s"));
        Assert.AreEqual($$$$"""{"Cctv.Host":"h","Cctv.Password":"s","Cctv.Shown":"{{{{A2}}}}","Probe.Positions":{"{{{{A1}}}}":7},"Strom.Tags":{"E":{"value":"x","description":null}}}""", values.ToJson());
        Assert.AreEqual(values.ToJson(), Values.FromJson(values.ToJson(), [Host, Port, Password, Shown, Positions, Core.Tags]).ToJson());
    }

    [TestMethod]
    public async Task A_node_has_the_facts_that_a_follower_is_sent_of_it()
    {
        var t = await StartAsync();
        var compared = 0;
        foreach (var account in new[] { "boss", "olga", "tom", "gus", "max" }.Select(a => (Uuid?)Id(a)).Append(null))
        {
            var view = t.Engine.Read(account);
            var all = t.Engine.Follow(account).Next()!.Facts.Where(f => f.Json is not null).ToList();
            foreach (var id in Randomly.Nodes(t.Engine.Read()).Where(id => view.Find(id) is not null))
            {
                var sent = all.Where(f => f.Node == id).Select(Randomly.Text).ToHashSet();
                var facts = view.Get(id).Facts().Select(Randomly.Text).ToHashSet();
                Assert.IsTrue(sent.SetEquals(facts), Randomly.Difference(sent, facts));
                compared++;
            }
        }
        Assert.IsGreaterThan(40, compared);
    }

    [TestMethod]
    public async Task Nodes_are_found_by_names_and_JSON_as_by_descriptors_and_values()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("ra"), Core.Tags, "E", new Tag("x")));
        foreach (var account in new[] { "boss", "olga", "tom" })
        {
            var view = t.Read(account);
            Assert.AreEqual(Names(view.OfType(Recorder)), Names(view.OfType("Cctv.Recorder")));
            Assert.AreEqual(Names(view.Where(Host, "10.0.0.A")), Names(view.Where("Cctv.Host", "\"10.0.0.A\"")));
            Assert.AreEqual(Names(view.Where(State, RecorderState.Unknown)), Names(view.Where("Cctv.State", "\"unknown\"")));
            Assert.AreEqual(Names(view.Where(Core.Tags, "E")), Names(view.WhereKey("Strom.Tags", "E")));
            Assert.AreEqual(Names(view.Where(Channels, Id("a1"))), Names(view.WhereNode("Cctv.Channels", Id("a1"))));
            Assert.AreEqual(Names(view.Where(Core.Roles, Id("operator"))), Names(view.WhereNode("Strom.Roles", Id("operator"))));
        }
        var server = t.Read();
        Assert.AreEqual("ra rb", Names(server.OfType("Cctv.Recorder")));
        Assert.AreEqual("ra", Names(server.Where("Cctv.Host", "\"10.0.0.A\"")));
        Assert.AreEqual("", Names(server.Where("Cctv.Host", null)));
        Assert.AreEqual("ra", Names(server.WhereKey("Strom.Tags", "E")));
        Assert.AreEqual("ga", Names(server.WhereNode("Cctv.Channels", Id("a1"))));
        foreach (var (name, find) in new (string, Func<IEnumerable<Node>>)[]
        {
            ("Strom.NoType", () => server.OfType("Cctv.Recordr")),
            ("Strom.NoProperty", () => server.Where("Cctv.Hots", "\"h\"")),
            ("Strom.NoValue", () => server.Where("Cctv.Port", "\"8000\"")),
            ("Strom.NotLookedUp", () => server.Where("Cctv.Password", "\"device\"")),
            ("Strom.NotLookedUp", () => server.Where("Strom.Tags", "\"E\"")),
            ("Strom.NotLookedUp", () => server.Where("Cctv.Channels", $"\"{A1}\"")),
            ("Strom.NotLookedUp", () => server.WhereKey("Cctv.Host", "E")),
            ("Strom.NotLookedUp", () => server.WhereKey("Cctv.Channels", A1)),
            ("Strom.NotLookedUp", () => server.WhereNode("Cctv.Host", Id("a1"))),
            ("Strom.NotLookedUp", () => server.WhereNode("Strom.Tags", Id("a1"))),
        })
            Assert.AreEqual(name, Assert.ThrowsExactly<Refused>(() => find().ToList(), name).Name);
    }

    [TestMethod]
    public void The_schema_finds_what_the_loaded_modules_declare_by_name()
    {
        var schema = Schema.Of(Cctv.Module, Probe);
        Assert.AreEqual((Recorder, Export, Restarted, LiveView), (schema.FindType("Cctv.Recorder"), schema.FindAction("Cctv.Export"), schema.FindSignal("Cctv.Restarted"), schema.FindPermission("Cctv.LiveView")));
        Assert.AreEqual(("Cctv.Host", typeof(Property<string>)), (schema.FindProperty("Cctv.Host")?.Name, schema.FindProperty("Cctv.Host")?.GetType()));
        Assert.AreEqual("Cctv.Retention", schema.FindProperty("Cctv.Retention")?.Name);   // of an extension
        Assert.AreEqual((Core.Ambit, Core.ChangePassword), (schema.FindType("Strom.Ambit"), schema.FindAction("Strom.ChangePassword")));
        Assert.IsTrue(schema.FindType("Cctv.recorder") is null && schema.FindProperty("Cctv.Hots") is null && schema.FindAction("Cctv.Count") is null && schema.FindSignal("Cctv.Export") is null && schema.FindPermission("Cctv.Host") is null);
    }
}
