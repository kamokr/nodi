using System.Text.Json.Nodes;
using Nodi.GuiConsole;

namespace Nodi.Tests;

/// <summary>The text with which the console shows a value, for each of the five forms of value types (T4) and each single type of W7.</summary>
[TestClass]
public sealed class ValueTextTests
{
    private const string Tag = """{"record": [{"name": "value", "display_name": "Value", "value_type": "string", "nullable": true}, {"name": "description", "display_name": "Description", "value_type": "string", "nullable": true}]}""";
    private const string Zone = """{"record": [{"name": "name", "display_name": "Name", "value_type": "string"}, {"name": "zones", "display_name": "Zones", "value_type": {"array": {"enclosing": 1}}}]}""";

    private static string Text(string json, string? valueType) => ValueText.Of(json, valueType is null ? null : JsonNode.Parse(valueType));

    [TestMethod]
    [DataRow("true", "\"bool\"", "Yes")]
    [DataRow("false", "\"bool\"", "No")]
    [DataRow("\"a \\\"quoted\\\" text\"", "\"string\"", "a \"quoted\" text", DisplayName = "a text without its quotes")]
    [DataRow("8000", "\"int\"", "8000")]
    [DataRow("-9223372036854775808", "\"long\"", "-9223372036854775808")]
    [DataRow("18446744073709551615", "\"ulong\"", "18446744073709551615")]
    [DataRow("1.00", "\"decimal\"", "1.00", DisplayName = "a decimal with its digits")]
    [DataRow("1E+20", "\"double\"", "1E+20")]
    [DataRow("\"2026-12-31\"", "\"date_only\"", "2026-12-31")]
    [DataRow("\"23:59:59.9999999\"", "\"time_only\"", "23:59:59.9999999")]
    [DataRow("\"1.02:03:04.5000000\"", "\"time_span\"", "1.02:03:04.5000000")]
    [DataRow("\"2026-12-04T14:30:00.1234567-11:30\"", "\"date_time_offset\"", "2026-12-04 14:30:00.1234567 -11:30")]
    [DataRow("\"2026-12-04T14:30:00+01:00\"", "\"date_time_offset\"", "2026-12-04 14:30:00 +01:00")]
    [DataRow("\"XRzUypPutuomZYpfqYBY6W\"", "\"uuid\"", "XRzUypPutuomZYpfqYBY6W")]
    [DataRow("{\"id\":\"XRzUypPutuomZYpfqYBY6W\",\"name\":\"north.png\",\"media_type\":\"image/png\",\"size\":482133}", "\"file\"", "north.png (470.8 KiB)", DisplayName = "a file by its name and size")]
    [DataRow("{\"name\":\"north.png\"}", "\"file\"", "{\"name\":\"north.png\"}", DisplayName = "what does not name a file, as it is")]
    [DataRow("true", "\"secret\"", "Set", DisplayName = "a secret, of which an account reads only that it is set")]
    public void A_single_value_is_shown_as_its_type_reads(string json, string valueType, string text) => Assert.AreEqual(text, Text(json, valueType));

    [TestMethod]
    public void An_enum_member_is_shown_by_its_display_name()
    {
        const string type = """{"enum": [{"name": "unknown", "display_name": "Unknown"}, {"name": "MJPEG", "display_name": "Motion JPEG"}]}""";

        Assert.AreEqual("Motion JPEG", Text("\"MJPEG\"", type));
        Assert.AreEqual("later", Text("\"later\"", type), "a member that the description does not list, by its name");
    }

    [TestMethod]
    public void A_record_names_its_members_in_their_order()
    {
        Assert.AreEqual("Value: north; Description: —", Text("""{"description": null, "value": "north"}""", Tag));
    }

    [TestMethod]
    public void A_record_inside_another_value_is_in_parentheses()
    {
        var zone = """{"name": "site", "zones": [{"name": "hall", "zones": []}, {"name": "yard", "zones": [{"name": "gate", "zones": []}]}]}""";

        Assert.AreEqual("Name: site; Zones: [(Name: hall; Zones: []), (Name: yard; Zones: [(Name: gate; Zones: [])])]", Text(zone, Zone));
        Assert.AreEqual("[(Value: a; Description: —)]", Text("""[{"value": "a", "description": null}]""", $$"""{"array": {{Tag}}}"""));
    }

    [TestMethod]
    public void Enclosing_refers_to_the_record_that_many_levels_out()
    {
        // A holds a B, which holds a C, whose members are an A, a B and a C again.
        const string type = """
            {"record": [{"name": "a", "display_name": "A", "value_type": "int"},
                        {"name": "b", "display_name": "B", "value_type": {"record": [
                            {"name": "b", "display_name": "B", "value_type": "int"},
                            {"name": "c", "display_name": "C", "value_type": {"record": [
                                {"name": "c", "display_name": "C", "value_type": "int"},
                                {"name": "up1", "display_name": "Up 1", "value_type": {"enclosing": 1}, "nullable": true},
                                {"name": "up2", "display_name": "Up 2", "value_type": {"enclosing": 2}, "nullable": true},
                                {"name": "up3", "display_name": "Up 3", "value_type": {"enclosing": 3}, "nullable": true}]}}]}}]}
            """;
        // The B that Up 2 holds looks out past itself: its C's Up 3 is the outermost record.
        const string value = """
            {"a": 1, "b": {"b": 2, "c": {"c": 3, "up1": null, "up2": null, "up3":
                {"a": 4, "b": {"b": 5, "c": {"c": 6, "up1": null, "up3": null, "up2":
                    {"b": 7, "c": {"c": 8, "up1": null, "up2": null, "up3":
                        {"a": 9, "b": {"b": 10, "c": {"c": 11, "up1": null, "up2": null, "up3": null}}}}}}}}}}}
            """;
        var z = "(A: 9; B: (B: 10; C: (C: 11; Up 1: —; Up 2: —; Up 3: —)))";
        var y = $"(B: 7; C: (C: 8; Up 1: —; Up 2: —; Up 3: {z}))";
        var x = $"(A: 4; B: (B: 5; C: (C: 6; Up 1: —; Up 2: {y}; Up 3: —)))";

        Assert.AreEqual($"A: 1; B: (B: 2; C: (C: 3; Up 1: —; Up 2: —; Up 3: {x}))", Text(value, type));
    }

    [TestMethod]
    public void A_long_array_shows_its_first_elements_and_its_length()
    {
        Assert.AreEqual("[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, … (12)]", Text($"[{string.Join(", ", Enumerable.Range(0, 12))}]", """{"array": "int"}"""));
        Assert.AreEqual("[]", Text("[]", """{"array": "int"}"""));
    }

    [TestMethod]
    public void Null_is_shown_as_nothing() => Assert.AreEqual("—", Text("null", "\"string\""));

    [TestMethod]
    public void JSON_that_does_not_fit_its_value_type_is_shown_as_it_is()
    {
        Assert.AreEqual("{\"x\":1}", Text("""{"x": 1}""", "\"int\""));
        Assert.AreEqual("[1,2]", Text("[1, 2]", null));
        const string file = "{\"id\":\"XRzUypPutuomZYpfqYBY6W\",\"name\":\"north.png\",\"media_type\":\"image/png\",\"size\":5}";
        Assert.AreEqual(file, Text(file, "\"string\""), "only a value of the type file names one");
        Assert.AreEqual("not JSON", Text("not JSON", "\"string\""));
        Assert.AreEqual("\"ż\"", Text("\"ż\"", null), "as Nodi writes JSON (W8), not escaped");
    }
}
