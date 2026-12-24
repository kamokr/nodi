using System.Collections.Immutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

internal sealed record Nest<T>(T In);
internal enum OlderState { Unknown, Online }

/// <summary>
/// Schemas that are built from a description (T2 of the document on type descriptions), and declarations that have the same names
/// as the loaded ones: those of a description, those of an application, and those of nobody in particular.
/// </summary>
[TestClass]
public sealed class DescribedTests
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static Schema Loaded(params Module[] modules)
    {
        var schema = Schema.Of(modules);
        Assert.IsEmpty(schema.NotLoaded, string.Join("\n", schema.NotLoaded.SelectMany(n => n.Problems)));
        return schema;
    }

    private static Module With(params Property[] properties) => new("X") { Types = [new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = properties }] };

    // ---- a schema from a description ----

    [TestMethod]
    public void A_schema_that_is_built_from_a_description_is_described_in_the_same_way()
    {
        var json = Loaded(Plan.Module, Plan.Extra, Cctv.Module).ToJson();
        var built = Schema.FromJson(json);
        Assert.AreEqual(json, built.ToJson());
        Assert.IsEmpty(built.NotLoaded);

        Assert.AreEqual(Simplified(json), Simplified(Description.Of(built)));
    }

    /// <summary>A description on lines, with its enums as strings, as a schema that is built from it has them, and without the types of its records and arrays, which such a schema has as JSON.</summary>
    private static string Simplified(string json)
    {
        var description = JsonNode.Parse(json)!;
        foreach (var property in All(description).OfType<JsonObject>().Where(o => o["value_type"] is JsonObject).ToList())
        {
            if (property["value_type"]!["enum"] is not null)
                property["value_type"] = "string";
            else
                property.Remove("value_type");
        }
        return description.ToJsonString(Relaxed).Replace("{\"name\"", "\n{\"name\"");
    }

    [TestMethod]
    public void Each_setting_of_a_property_is_described_again()
    {
        foreach (var property in new Property[]
        {
            new Refs<int>("X.A") { Needs = Core.SeeAccess, To = () => [Core.Role], MaxCount = 3 }, new Refs("X.A") { Needs = Core.SeeAccess, To = () => [Core.Role], MaxCount = 3 }, new Ref("X.A") { Needs = Core.SeeAccess, To = () => [Core.Role] },
            new Map<int>("X.A") { MaxCount = 3, Min = 1, Max = 2 }, new Property<DateOnly>("X.A") { Min = new(2026, 1, 1), Max = new(2026, 12, 31), Choices = [new(2026, 12, 19)] },
            new Property<FileRef>("X.A"), new Refs<FileRef>("X.A") { MaxSize = 5L << 30, Accept = ["image/*", "application/pdf"] },
        })
        {
            var json = Loaded(With(property)).ToJson();
            Assert.AreEqual(Simplified(json), Simplified(Description.Of(Schema.FromJson(json))), $"{property.GetType()}");
        }
    }

    private static IEnumerable<JsonNode> All(JsonNode? node)
        => node is null ? [] : (node switch { JsonObject o => o.SelectMany(m => All(m.Value)), JsonArray a => a.SelectMany(All), _ => [] }).Prepend(node);

    [TestMethod]
    public void Its_modules_have_the_types_with_what_extensions_add_and_nothing_that_stays_on_the_server()
    {
        var built = Schema.FromJson(Loaded(Plan.Module, Plan.Extra).ToJson());
        CollectionAssert.AreEqual(new[] { "Nodi", "Plan", "Extra" }, built.Modules.Select(m => m.Name).ToList());
        CollectionAssert.AreEqual(new[] { Plan.Note, Plan.Sheet }, built.Modules[1].Types.ToList());
        CollectionAssert.AreEqual(new[] { Plan.Look, Plan.Draw }, built.Modules[1].Permissions.ToList());
        CollectionAssert.AreEqual(new[] { Plan.Sign }, built.Modules[2].Permissions.ToList());
        Assert.AreEqual(0, built.Modules[2].Types.Count + built.Modules.Sum(m => m.Extensions.Count));

        var sheet = built.FindType("Plan.Sheet")!;
        Assert.IsTrue(sheet.Properties.Any(p => p.Name == Plan.Signed.Name) && sheet.Actions.Contains(Plan.Countersign) && sheet.Signals.Contains(Plan.Released));
        Assert.IsFalse(sheet.Properties.Any(p => p.HasInitial), "an initial value");
        Assert.IsFalse(built.FindAction("Plan.Print")!.AsServer, "which actions act as the server");
        Assert.AreEqual(("has no overlaps", 0), (sheet.Rules[0].Text, sheet.Rules[0].Broken(null!)), "a rule without its function, which is never broken");
        CollectionAssert.AreEqual(new[] { Core.Ambit, sheet }, sheet.Under());
        Assert.AreSame(sheet, sheet.Under()[1]);
        Assert.IsTrue(built.FindPermission("Plan.Draw")!.Implies.Single() == Plan.Look);
        Assert.IsTrue(built.FindPermission("Nodi.Self") == Permission.Self && built.FindProperty("Plan.Scale")!.Read == Permission.Self && built.FindProperty("Plan.Scale")!.Write == Permission.Nobody);
    }

    [TestMethod]
    public void A_property_that_only_an_action_or_a_signal_uses_is_found_there()
    {
        var loaded = Loaded(Plan.Module, Plan.Extra);
        foreach (var schema in new[] { loaded, Schema.FromJson(loaded.ToJson()) })
        {
            Assert.IsNull(schema.FindProperty("Plan.On"));
            Assert.IsNotNull(schema.FindAction("Plan.Print")!.Arguments.SingleOrDefault(p => p.Name == "Plan.On"));
            Assert.IsNotNull(schema.FindAction("Plan.Print")!.Results.SingleOrDefault(p => p.Name == "Plan.On"));
            Assert.IsNotNull(schema.FindSignal("Plan.Torn")!.Payload.SingleOrDefault(p => p.Name == "Plan.On"));
            Assert.IsNotNull(schema.FindProperty("Plan.Scale"), "a property that a type has too");
        }
    }

    [TestMethod]
    public void Its_properties_have_the_types_of_value_that_the_description_names()
    {
        foreach (var property in new Property[]
        {
            new Property<string>("X.A"), new Property<bool>("X.A"), new Property<byte>("X.A"), new Property<sbyte>("X.A"), new Property<short>("X.A"), new Property<ushort>("X.A"), new Property<int>("X.A"),
            new Property<uint>("X.A"), new Property<long>("X.A"), new Property<ulong>("X.A"), new Property<float>("X.A"), new Property<double>("X.A"), new Property<decimal>("X.A"), new Property<DateOnly>("X.A"),
            new Property<TimeOnly>("X.A"), new Property<DateTimeOffset>("X.A"), new Property<TimeSpan>("X.A"), new Property<Uuid>("X.A"), new Property<Secret>("X.A"), new Map<int>("X.A"), new Refs<Secret>("X.A"), new Property<FileRef>("X.A"), new Map<FileRef>("X.A"),
        })
            Assert.AreEqual(property.GetType(), Schema.FromJson(Loaded(With(property)).ToJson()).FindProperty("X.A")!.GetType());
        Assert.IsInstanceOfType<Property<string>>(Schema.FromJson(Loaded(With(new Property<Codec>("X.A"))).ToJson()).FindProperty("X.A"));
        Assert.IsInstanceOfType<Property<JsonElement>>(Schema.FromJson(Loaded(With(new Property<Zone>("X.A"))).ToJson()).FindProperty("X.A"));
        Assert.IsInstanceOfType<Map<JsonElement>>(Schema.FromJson(Loaded(With(new Map<ImmutableArray<string>>("X.A"))).ToJson()).FindProperty("X.A"));
    }

    [TestMethod]
    public void A_value_nested_as_deep_as_values_can_be_has_a_description_that_can_be_read()
    {
        var type = typeof(int);
        for (var i = 0; i < 60; i++)
            type = typeof(Nest<>).MakeGenericType(type);
        var deep = (Property)Activator.CreateInstance(typeof(Property<>).MakeGenericType(type), "X.A")!;
        deep.ReadStrictly(string.Concat(Enumerable.Repeat("""{"in":""", 60)) + "1" + new string('}', 60));
        Assert.IsNotNull(Schema.FromJson(Loaded(With(deep)).ToJson()).FindProperty("X.A"));
    }

    [TestMethod]
    public void What_is_not_a_description_is_refused()
    {
        const string type = """{"name": "X.T", "display_name": "T", "under": [], "manage": "X.P", "properties": [], "rules": [], "actions": [], "signals": []}""";
        static string Of(string permissions, string types) => $$"""{"permissions": [{{permissions}}], "types": [{{types}}]}""";
        static string Permission(string name, string implies = "") => $$"""{"name": "{{name}}", "display_name": "P", "implies": [{{implies}}]}""";
        string OfProperty(string fields) => Of(Permission("X.P"), type.Replace("\"properties\": []", $$"""
            "properties": [{"name": "X.A", "display_name": "A", "read": "X.P", "write": "X.P", {{fields}}}]
            """));

        Schema.FromJson(Of(Permission("X.P"), type));
        Schema.FromJson(OfProperty("""
            "shape": "property", "value_type": "int", "min": 1
            """));
        foreach (var wrong in new[]
        {
            "", "{", "1", "null", "{}", """{"permissions": [], "types": {}}""", Of("", "1"), Of("", type), Of(Permission("X.P"), $"{type}, {type}"), Of($"{Permission("X.P")}, {Permission("X.P")}", ""),
            Of(Permission("X"), ""), Of(Permission("X.P", "\"X.Q\""), ""), Of(Permission("X.P", "\"X.P\""), ""), Of($"{Permission("X.P", "\"X.Q\"")}, {Permission("X.Q", "\"X.P\"")}", ""), Of(Permission("X.P", "null"), ""),
            OfProperty("\"shape\": \"refs\", \"max_count\": 1}, {\"name\": \"X.A\", \"display_name\": \"A\", \"read\": \"X.P\", \"write\": \"X.P\", \"shape\": \"ref\""),
            Of(Permission("X.P").Replace("\"P\"", "null"), ""), OfProperty("\"shape\": \"refs\", \"max_count\": 1, \"to\": [null]"), Of(Permission("X.P"), type.Replace("\"under\": []", "\"under\": [null]")),
            Of(Permission("X.P"), type.Replace("\"actions\": []", """
                "actions": [{"name": "X.Act", "display_name": "Act", "permission": "X.P", "when": [], "arguments": [], "results": [{"name": "X.R", "display_name": "R", "shape": "ref", "to": ["X.U"]}]}]
                """)),
            Of(Permission("X.P"), type.Replace("\"signals\": []", """
                "signals": [{"name": "X.Sent", "display_name": "Sent", "permission": "X.P", "payload": [{"name": "X.R", "display_name": "R", "shape": "ref", "to": ["X.U"]}]}]
                """)),
            Of(Permission("X.P"), type.Replace("\"under\": []", "\"under\": [\"X.U\"]")), Of(Permission("X.P"), type.Replace("\"X.T\"", "null")), Of(Permission("X.P"), type.Replace("\"manage\": \"X.P\", ", "")),
            OfProperty("\"shape\": \"property\""), OfProperty("\"shape\": \"list\", \"value_type\": \"int\""), OfProperty("\"shape\": \"property\", \"value_type\": \"integer\""), OfProperty("\"shape\": \"property\", \"value_type\": null"),
            OfProperty("\"shape\": \"property\", \"value_type\": \"int\", \"min\": \"a\""), OfProperty("\"shape\": \"map\", \"value_type\": \"int\""), OfProperty("\"shape\": \"ref\", \"to\": [\"X.U\"]"), OfProperty("\"shape\": \"ref\", \"needs\": \"X.Q\""),
        })
            Assert.AreEqual("description", Assert.ThrowsExactly<ArgumentException>(() => Schema.FromJson(wrong), wrong).ParamName, wrong);
        Assert.ThrowsExactly<ArgumentException>(() => Schema.FromJson(null!));
    }

    [TestMethod]
    public void A_description_that_is_changed_at_random_is_read_or_refused()
    {
        var (json, random, refused) = (Loaded(Plan.Module, Plan.Extra, Cctv.Module).ToJson(), new Random(5), 0);
        string[] others = ["null", "1", "\"\"", "\"X\"", "\"Plan.Look\"", "\"Plan.Sheet\"", "[]", "{}", "true", "[null]"];
        for (var i = 0; i < 3_000; i++)
        {
            var description = JsonNode.Parse(json)!;
            for (var n = random.Next(1, 4); n > 0; n--)
            {
                var at = Randomly.Pick(random, All(description).Skip(1).Where(d => d.Parent is not null).ToList());
                if (random.Next(2) == 0)
                    at.ReplaceWith(JsonNode.Parse(Randomly.Pick(random, others)));
                else if (at.Parent is JsonObject parent)
                    parent.Remove(at.GetPropertyName());
                else if (at.Parent is JsonArray list && random.Next(2) == 0)
                    list.Remove(at);
                else
                    at.Parent!.AsArray().Add(at.DeepClone());
            }
            try
            {
                var built = Schema.FromJson(description.ToJsonString());
                Assert.IsNotNull(built.Modules);
            }
            catch (ArgumentException e)   // and nothing else
            {
                Assert.AreEqual("description", e.ParamName);
                refused++;
            }
        }
        Assert.IsInRange(1_000, 2_900, refused);
    }

    // ---- a name identifies what it declares ----

    [TestMethod]
    public async Task Declarations_with_the_same_name_are_equal_whether_they_come_from_a_module_or_a_description()
    {
        var test = await TestServer.StartAsync();
        var copy = test.NewCopy();
        copy.Apply(test.Follow("tom").Next()!);
        var (recorder, schema) = (copy.Read().Get(Id("ra")), copy.Read().Schema);
        Assert.AreNotSame(Cctv.Recorder, recorder.Type);
        Assert.IsTrue(recorder.Type == Cctv.Recorder && Cctv.Recorder == recorder.Type && recorder.Type.Equals(Cctv.Recorder) && !(recorder.Type != Cctv.Recorder));
        Assert.IsTrue(recorder.Type != Cctv.Channel && !(recorder.Type == null) && null != recorder.Type && !recorder.Type.Equals(null));
        Assert.AreEqual("recorder", recorder.Type.Name switch { var n when recorder.Type.Equals(Cctv.Recorder) => "recorder", var n => n });
        Assert.IsTrue(recorder.May.Contains(Cctv.Management), "in a list");
        Assert.IsTrue(new HashSet<Permission> { Cctv.Management, Cctv.Ptz }.Overlaps(recorder.May), "in a set");
        Assert.AreEqual("a", new Dictionary<NodeType, string> { [Cctv.Recorder] = "a" }[recorder.Type], "as a key");
        Assert.IsTrue(schema.FindAction("Cctv.Export") == Cctv.Export && schema.FindSignal("Cctv.Restarted") == Cctv.Restarted && recorder.Type.Rules.Contains(Cctv.OwnHost));
        Assert.AreEqual("Cctv.Recorder", $"{recorder.Type}");
        Assert.AreEqual(Names(test.Read("tom").OfType(Cctv.Recorder)), Names(copy.Read().OfType(Cctv.Recorder)));

        Assert.IsFalse(new NodeAction("X.A", Cctv.Ptz).Equals(new Signal("X.A", Cctv.Ptz)), "declarations of two kinds");
        Assert.IsFalse((Descriptor)new Permission("X.A") == new NodeType("X.A") { Under = () => [], Manage = Cctv.Ptz });
        Assert.IsTrue((NodeType?)null == null);
        Assert.AreNotEqual(Core.Name, Core.Name with { DisplayName = "Title" }, "properties, which types share and give settings of their own");
    }

    // ---- the server uses the loaded declarations, whatever it is given ----

    [TestMethod]
    public async Task An_action_is_invoked_as_the_loaded_modules_declare_it()
    {
        var test = await TestServer.StartAsync();
        var open = new NodeAction("Cctv.Export", Permission.Anyone);   // needs no permission and no arguments
        Assert.AreEqual("Nodi.Forbidden", (await Fails(Why.Forbidden, () => test.Invoke("olga", "ra", open))).Name);
        Assert.AreEqual("Nodi.Forbidden", Assert.ThrowsExactly<Refused>(() => test.Engine.FormOf(Id("olga"), Id("ra"), open)).Name);
        Assert.AreEqual("Nodi.Required", (await Fails(Why.Invalid, () => test.Invoke("tom", "ra", open))).Name);
        var form = test.Engine.FormOf(Id("tom"), Id("ra"), open, v => v.Put(Cctv.Exported, Id("a1")));
        Assert.IsEmpty(form.Problems);
        Assert.AreEqual(Id("a1"), form.Arguments.Get(Cctv.Exported).Single(), "the argument that the loaded one declares");
        Assert.AreEqual("Nodi.NotNow", (await Fails(Why.NotNow, () => test.Invoke("tom", "ra", new NodeAction("Cctv.GetDeviceInfo", Cctv.DeviceInfo)))).Name);    // has no conditions

        var identified = await test.Invoke("tom", "ra", new NodeAction("Cctv.Identify", Cctv.DeviceInfo));   // does not act as the server, and has no results
        Assert.AreEqual("of 10.0.0.A", identified.Results.Get(Cctv.Firmware));
        Assert.AreEqual("of 10.0.0.A", test.Read().Get(Id("ra")).Get(Cctv.Firmware));

        Assert.AreEqual("Nodi.NoAction", (await Fails(Why.Invalid, () => test.Invoke("tom", "ra", new NodeAction("Cctv.Move", Permission.Anyone)))).Name, "the action of another type");
    }

    [TestMethod]
    public async Task A_signal_is_sent_as_the_loaded_modules_declare_it()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s => AddAccount(s, "A", "informed", "ian", ["A"], Cctv.DeviceInfo.Name));
        var (olga, ian) = (test.Follow("olga"), test.Follow("ian"));
        olga.Next();
        ian.Next();
        var open = new Signal("Cctv.Restarted", Permission.Anyone);   // needs no permission, and carries nothing
        await test.Do(null, s => s.Send(Id("ra"), open, v => v.Set(Cctv.At, test.Time.Now).Put(Cctv.Interrupted, Id("b1"))));
        Assert.IsNull(olga.Next());
        var received = ian.Next()!.Signals.Single();
        Assert.AreEqual(test.Time.Now, received.Values.Get(Cctv.At));
        Assert.IsEmpty(received.Values.Get(Cctv.Interrupted), "ian does not see b1");
        Assert.AreEqual("Nodi.Required", (await test.Fails(Why.Invalid, null, s => s.Send(Id("ra"), open))).Name);
        Assert.AreEqual("Nodi.NoSignal", (await test.Fails(Why.Invalid, null, s => s.Send(Id("a1"), open))).Name);
        Assert.AreEqual("Nodi.NoSignal", (await test.Fails(Why.Invalid, null, s => s.Send(Id("ra"), new Signal("Cctv.Stopped", Permission.Anyone)))).Name);
    }

    [TestMethod]
    public async Task Nodes_are_created_written_and_read_as_the_loaded_modules_declare_them()
    {
        var test = await TestServer.StartAsync();
        var open = new NodeType("Cctv.Recorder") { Under = () => [Core.Ambit, Cctv.Recorder], Manage = Permission.Anyone };   // needs no permission, and has no rules
        Assert.AreEqual(Why.Forbidden, (await test.Fails(Why.Forbidden, "olga", s => s.Create(open, Id("A"), v => v.Set(Cctv.Host, "h")))).Why);
        Assert.AreEqual("Nodi.Required", (await test.Fails(Why.Invalid, "tom", s => s.Create(open, Id("A")))).Name);
        await test.Fails(Why.Invalid, "tom", s => s.Create(open, Id("ra"), v => v.Set(Cctv.Host, "h")));

        var host = new Property<string>("Cctv.Host") { Read = Permission.Anyone, Write = Permission.Anyone };
        Assert.IsNull(test.Read("olga").Get(Id("ra")).Get(host));
        Assert.IsEmpty(test.Read("olga").Where(host, "10.0.0.A"));
        await test.Fails(Why.Forbidden, "olga", s => s.Set(Id("ra"), host, "h"));
        Assert.AreEqual("Nodi.MaxLength", (await test.Fails(Why.Invalid, "tom", s => s.Set(Id("ra"), host, new string('h', 256)))).Name);
    }

    [TestMethod]
    public void A_module_that_uses_another_declaration_with_the_name_of_a_loaded_one_does_not_fit()
    {
        var (level, ptz) = (new Property<int>("X.Level"), new Permission("Cctv.Ptz"));
        NodeType Type(Func<NodeType[]>? under = null, Permission? manage = null, Property? property = null, NodeAction? action = null, Signal? signal = null, Rule? rule = null) => new("X.T")
        {
            Under = under ?? (() => [Core.Ambit]), Manage = manage ?? Cctv.Ptz, Properties = property is null ? [] : [property], Actions = action is null ? [] : [action], Signals = signal is null ? [] : [signal], Rules = rule is null ? [] : [rule],
        };
        var recorder = new NodeType("Cctv.Recorder") { Under = () => [], Manage = ptz };
        foreach (var (type, problem) in new (NodeType, string)[]
        {
            (Type(), ""), (Type(() => [recorder]), "Cctv.Recorder is not loaded"), (Type(manage: ptz), "Cctv.Ptz is not loaded"), (Type(property: level with { Read = ptz }), "Cctv.Ptz is not loaded"),
            (Type(property: new Ref("X.R") { To = () => [recorder] }), "Cctv.Recorder is not loaded"), (Type(action: new NodeAction("Cctv.Export", Cctv.Playback)), "Cctv.Export: the name is used twice, for different things"),
            (Type(signal: new Signal("Cctv.Restarted", Cctv.DeviceInfo)), "Cctv.Restarted: the name is used twice, for different things"), (Type(rule: new Rule("Cctv.OwnHost", "", _ => 0)), "Cctv.OwnHost: the name is used twice, for different things"),
            (Type(action: Cctv.Export, signal: Cctv.Restarted, rule: Cctv.OwnHost), ""),
        })
        {
            var notLoaded = Schema.Of(Cctv.Module, new Module("X") { Types = [type] }).NotLoaded;
            StringAssert.Contains(string.Join(" | ", notLoaded.SelectMany(n => n.Problems)), problem);
            Assert.HasCount(problem == "" ? 0 : 1, notLoaded, problem);
        }
        var implying = new Module("X") { Permissions = [new Permission("X.A"), new Permission("X.B", new Permission("X.A"))] };
        StringAssert.Contains(Schema.Of(implying).NotLoaded.Single().Problems.Single(), "X.B: implies X.A, which is not one of X");
        var extending = new Module("X") { Extensions = [new Extension(recorder) { Read = Cctv.Ptz, Manage = Cctv.Ptz, Properties = [level] }] };
        StringAssert.Contains(Schema.Of(Cctv.Module, extending).NotLoaded.Single().Problems.Single(), "Cctv.Recorder is not loaded");
    }

    // ---- an application whose declarations are not the server's ----

    [TestMethod]
    public async Task What_the_declaration_of_an_application_cannot_hold_reads_as_nothing()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s =>
        {
            s.Put(Id("ra"), Core.Tags, "floor", new Tag("2", null));
            s.Set(Id("ra"), Cctv.State, RecorderState.Offline);
            s.Set(Id("rb"), Cctv.State, RecorderState.Online);
            s.Create(Cctv.Tile, Id("ga"), v => v.Set(Core.Name, "t").Set(Cctv.Shown, Id("a1")), Id("t"));
        });
        var copy = test.NewCopy();
        copy.Apply(test.Follow("tom").Next()!);
        foreach (var reader in new[] { copy.Read(), test.Read("tom"), test.Read() })
        {
            var (recorder, other, group, tile) = (reader.Get(Id("ra")), reader.Get(Id("rb")), reader.Get(Id("ga")), reader.Get(Id("t")));
            Assert.AreEqual((8000, 8000L, "10.0.0.A"), (recorder.Get(Cctv.Port), recorder.Get(new Property<long>("Cctv.Port")), recorder.Get(Cctv.Host)));
            Assert.AreEqual((RecorderState.Offline, OlderState.Online), (recorder.Get(Cctv.State), other.Get(new Property<OlderState>("Cctv.State"))));
            Nothing(recorder, new Property<OlderState>("Cctv.State"));   // a member that the server's enum has gained
            Nothing(recorder, new Property<string>("Cctv.Port"));
            Nothing(recorder, new Property<int>("Cctv.Host"));
            Nothing(recorder, new Property<int>("Cctv.Gone"));
            Nothing(recorder, new Property<Tag>("Nodi.Tags"));
            Nothing(tile, new Property<string>("Cctv.Shown"));
            Nothing(tile, new Property<Uuid>("Cctv.Shown"));

            foreach (var map in new Property[] { new Map<int>("Nodi.Tags"), new Map<string>("Cctv.Host"), new Refs("Nodi.Tags"), new Refs<Tag>("Nodi.Tags") })
                Assert.IsFalse(recorder.Has(map), $"{map.GetType()}");
            Assert.IsEmpty(recorder.Get(new Map<int>("Nodi.Tags")));
            Assert.IsEmpty(recorder.Get(new Refs("Nodi.Tags")));
            Assert.HasCount(1, recorder.Get(Core.Tags));
            Assert.IsEmpty(group.Get(new Refs<string>("Cctv.Channels")), "the rank of an element");
            Assert.IsEmpty(group.Get(new Map<string>("Cctv.Channels")));
            Assert.HasCount(2, group.Get(Cctv.Channels));
            Assert.IsNull(recorder.Get(new Ref("Cctv.Host")));
            Assert.IsFalse(recorder.Has(new Ref("Cctv.Host")));
            Assert.AreEqual(Id("a1"), tile.Get(Cctv.Shown));
        }
        foreach (var node in test.Read("tom").OfType(Cctv.Group))
            Assert.IsEmpty(node.Get(new Refs<string>("Cctv.Channels")));

        // and in what belongs to no node
        var values = Values.FromJson("""{"Cctv.Port": 5, "Cctv.Host": "h", "Nodi.Tags": {"a": {"value": "1", "description": null}}}""", [Cctv.Port, Cctv.Host, Core.Tags]);
        Assert.AreEqual((5, "h", 1), (values.Get(Cctv.Port), values.Get(Cctv.Host), values.Get(Core.Tags).Count));
        Nothing(values, new Property<string>("Cctv.Port"));
        Assert.IsNull(values.Get(new Ref("Cctv.Host")));
        Assert.IsEmpty(values.Get(new Refs("Nodi.Tags")));
        Assert.IsEmpty(values.Get(new Map<int>("Nodi.Tags")));

        static void Nothing<T>(Holder holder, Property<T> property)
        {
            Assert.IsFalse(holder.Has(property), $"{property} as {typeof(T).Name}");
            Assert.AreEqual(default, holder.Get(property), $"{property} as {typeof(T).Name}");
        }
    }
}
