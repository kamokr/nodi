using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Strom.GuiConsole;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The editors of values: what an untouched editor gives back, what typed text becomes, and that the server keeps what an editor sends.</summary>
[TestClass]
public sealed class EditorTests
{
    private static async Task<Connected> StartAsync()
    {
        var test = await TestServer.StartAsync(Kinds.LoadInto);
        await test.Do(null, s => s.Create(Kinds.Box, Id("A"), v => v.Set(Core.Name, "box"), Id("box")));
        return await Connected.StartAsync(test, "ada");
    }

    private static GuiConsole.TypeInfo BoxOf(Connected setup) => setup.TypeOf(Kinds.Box.Name);

    [TestMethod]
    public async Task An_untouched_editor_gives_back_what_the_copy_holds()
    {
        await using var setup = await StartAsync();
        var random = new Random(3);
        var properties = BoxOf(setup).Properties.Where(p => p.Shape == Shape.Property && p.ValueType is not null).ToList();
        var compared = 0;
        for (var round = 0; round < 20; round++)
        {
            await setup.Connection.WriteAsync(w =>
            {
                foreach (var property in properties)
                    w.Set(Id("box"), property.Name, ValueFor(property));
            });
            foreach (var property in properties)
            {
                var held = setup.Held(Id("box"), property.Name)!;
                var editor = Editor.For(property.ValueType, held, nullable: false, choices: property.Choices);
                Assert.AreEqual((held, (string?)null), (editor.Json, editor.Error), property.Name);
                compared++;
            }
            Assert.IsFalse(new EditSession(setup.Copy, Id("box")).IsDirty, "so the fields of an edit start clean");
        }
        Assert.AreEqual(20 * properties.Count, compared);

        string ValueFor(GuiConsole.PropertyInfo property)
        {
            while (true)
            {
                var json = (property.Choices is { } choices ? JsonNode.Parse(Randomly.Pick(random, choices))! : RandomValues.AnyOf(property.ValueType!, [], random)).ToJsonString();
                if (!property.Required || json is not ("\"\"" or "[]"))   // a required property is not empty
                    return json;
            }
        }
    }

    [TestMethod]
    public async Task What_is_typed_becomes_the_value_that_the_server_keeps()
    {
        await using var setup = await StartAsync();
        (string Property, string Text, string Json)[] typed =
        [
            ("Kinds.S", "a \"quoted\" ž😀", "\"a \\\"quoted\\\" ž\\uD83D\\uDE00\""),
            ("Kinds.B8", "255", "255"), ("Kinds.S8", " -128 ", "-128"), ("Kinds.I32", "+42", "42"), ("Kinds.U64", "18446744073709551615", "18446744073709551615"),
            ("Kinds.F", "0.1", "0.1"), ("Kinds.D", "1e3", "1000"), ("Kinds.M", "1.50", "1.50"), ("Kinds.M", "-1E-2", "-0.01"),
            ("Kinds.Day", "2026-12-31", "\"2026-12-31\""), ("Kinds.Time", "7:05", "\"07:05:00\""), ("Kinds.Time", "23:59:59.5", "\"23:59:59.5000000\""),
            ("Kinds.At", "2026-12-04T14:30+01:00", "\"2026-12-04T14:30:00+01:00\""), ("Kinds.For", "1.02:03:04.5", "\"1.02:03:04.5000000\""), ("Kinds.For", "-0:0:1", "\"-00:00:01\""),
            ("Kinds.Id", Core.RootId.ToString(), $"\"{Core.RootId}\""),
        ];
        foreach (var (property, text, json) in typed)
        {
            var editor = (TextEditor)Editor.For(BoxOf(setup).FindProperty(property)!.ValueType, null, nullable: true);
            editor.Text = text;

            Assert.AreEqual((json, (string?)null), (editor.Json, editor.Error), $"{property}: {text}");
            await setup.Connection.WriteAsync(w => w.Set(Id("box"), property, editor.Json));
            Assert.AreEqual(json, setup.Held(Id("box"), property), $"{property}: the server keeps it as it is (W8)");
        }
    }

    [TestMethod]
    [DataRow("int", "1.5")]
    [DataRow("int", "2147483648")]
    [DataRow("byte", "-1")]
    [DataRow("uint", "1,000")]
    [DataRow("float", "1e39", DisplayName = "a float that would be infinite")]
    [DataRow("double", "NaN")]
    [DataRow("decimal", "1e29")]
    [DataRow("date_only", "31.12.2026")]
    [DataRow("time_only", "25:00")]
    [DataRow("date_time_offset", "tomorrow")]
    [DataRow("time_span", "an hour")]
    [DataRow("uuid", "not an id")]
    [DataRow("int", "", DisplayName = "nothing, where a value is needed")]
    public void Text_that_is_not_a_value_of_the_type_is_an_error(string type, string text)
    {
        var editor = new TextEditor(type, null, nullable: false) { Text = text };

        Assert.IsNotNull(editor.Error);
        Assert.IsNull(editor.Json);
    }

    [TestMethod]
    public void Empty_text_is_nothing_where_nothing_is_allowed_and_an_empty_string_otherwise()
    {
        Assert.AreEqual((null, null), (new TextEditor("int", "5", nullable: true) { Text = "" }.Json, new TextEditor("int", "5", nullable: true) { Text = "" }.Error));
        Assert.AreEqual("\"\"", new TextEditor("string", "\"a\"", nullable: false) { Text = "" }.Json);
        Assert.IsNull(new TextEditor("string", "\"a\"", nullable: true) { Text = "" }.Json);
        Assert.AreEqual("0", new TextEditor("int", null, nullable: false).Json, "a value to start from");
        Assert.IsNotNull(new TextEditor("uuid", null, nullable: false).Error, "an id has none");
    }

    [TestMethod]
    public void A_secret_is_kept_replaced_or_cleared()
    {
        var kept = new SecretEditor("true", nullable: true);
        var replaced = new SecretEditor("true", nullable: true) { Text = "new \"one\"" };
        var cleared = new SecretEditor("true", nullable: true) { Cleared = true };
        var required = new SecretEditor("true", nullable: false) { Cleared = true };

        Assert.AreEqual("true", kept.Json, "what the copy holds, so the field is not changed");
        Assert.AreEqual("\"new \\\"one\\\"\"", replaced.Json);
        Assert.IsNull(cleared.Json);
        Assert.AreEqual("true", required.Json, "a secret that cannot be nothing is not cleared");
        Assert.IsFalse(new SecretEditor(null, nullable: true).IsSet);
    }

    [TestMethod]
    public async Task Random_edits_of_every_value_type_are_kept_as_the_editors_send_them()
    {
        await using var setup = await StartAsync();
        var random = new Random(4);
        var all = BoxOf(setup).FindProperty("Kinds.All")!;
        var zones = BoxOf(setup).FindProperty("Kinds.Zones")!;
        var edits = 0;
        for (var round = 0; round < 100; round++)
        {
            foreach (var property in new[] { all, zones })
            {
                var editor = Editor.For(property.ValueType, setup.Held(Id("box"), property.Name), nullable: true);
                edits += Edit(editor, random);
                if (editor.Error is not null)
                    continue;   // an id that the edit left empty, which the user has to enter
                await setup.Connection.WriteAsync(w => w.Set(Id("box"), property.Name, editor.Json));
                Assert.AreEqual(editor.Json, setup.Held(Id("box"), property.Name), property.Name);
            }
        }
        Assert.IsGreaterThan(500, edits);
    }

    /// <summary>Changes values at random, everywhere inside the editor, as a user could.</summary>
    /// <returns>How many it changed.</returns>
    private static int Edit(Editor editor, Random random)
    {
        switch (editor)
        {
            case TextEditor text when random.Next(3) == 0:
                var json = Randomly.Pick(random, RandomValues.Samples[text.Type == "json" ? "string" : text.Type]);
                text.Text = JsonNode.Parse(json) is JsonValue value && value.TryGetValue(out string? s) ? s : json;
                return 1;
            case BoolEditor flag when random.Next(3) == 0:
                flag.Value = !(flag.Value ?? false);
                return 1;
            case EnumEditor members when random.Next(3) == 0:
                members.Selected = Randomly.Pick(random, members.Members).Json;
                return 1;
            case NullableEditor maybe:
                if (random.Next(4) == 0)
                {
                    maybe.IsNothing = !maybe.IsNothing;
                    return 1 + (maybe.Inner is { } fresh ? Edit(fresh, random) : 0);
                }
                return maybe.Inner is { } inner ? Edit(inner, random) : 0;
            case RecordEditor record:
                return record.Members.Sum(m => Edit(m.Editor, random));
            case ArrayEditor array:
                var changed = 0;
                if (array.Elements.Count > 0 && random.Next(4) == 0)
                {
                    array.Elements.RemoveAt(random.Next(array.Elements.Count));
                    changed++;
                }
                if (array.Elements.Count < 4 && random.Next(3) == 0)
                {
                    array.Add();
                    changed++;
                }
                if (array.Elements.Count > 1 && random.Next(4) == 0)
                {
                    array.Elements.Move(0, array.Elements.Count - 1);
                    changed++;
                }
                return changed + array.Elements.ToList().Sum(e => Edit(e, random));
            default:
                return 0;
        }
    }

    [TestMethod]
    public void Records_that_contain_records_of_their_own_type_start_from_values_that_end()
    {
        var link = JsonNode.Parse("""
            {"record": [{"name": "next", "display_name": "Next", "nullable": true, "value_type": {"record": [
                {"name": "chain", "display_name": "Chain", "value_type": {"enclosing": 2}},
                {"name": "number", "display_name": "Number", "value_type": "int"},
                {"name": "other", "display_name": "Other", "value_type": {"enclosing": 1}, "nullable": true}]}}]}
            """);
        var endless = JsonNode.Parse("""{"record": [{"name": "again", "display_name": "Again", "value_type": {"enclosing": 1}}]}""");

        var chain = (RecordEditor)Editor.For(link, null, nullable: false);
        ((NullableEditor)chain.Members[0].Editor).IsNothing = false;

        Assert.AreEqual("""{"next":{"chain":{"next":null},"number":0,"other":null}}""", chain.Json);
        Assert.IsNotNull(Editor.For(endless, null, nullable: false).Error, "a record that never ends: the user has to enter JSON");
    }

    [TestMethod]
    public void A_value_that_the_choices_no_longer_allow_stays_selectable()
    {
        var editor = new ChoiceEditor(JsonNode.Parse("\"int\""), ["1", "2"], "3", nullable: false);

        Assert.AreEqual("1 2 3", string.Join(" ", editor.Choices.Select(c => c.Json)), "R2");
        Assert.AreEqual("3", editor.Json);
        editor.Selected = null;
        Assert.AreEqual("3", editor.Json, "a value that cannot be nothing is not cleared");
    }
}
