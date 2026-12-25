using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nodi.GuiConsole;

/// <summary>The text with which a value is shown, from its JSON (W7) and its value type (T4).</summary>
internal static class ValueText
{
    /// <summary>The most elements of an array that a text shows.</summary>
    public const int MostElements = 10;

    /// <param name="json">The JSON that the copy holds.</param>
    /// <param name="valueType">Null: the JSON is shown as it is.</param>
    public static string Of(string json, JsonNode? valueType)
    {
        JsonNode? value;
        try
        {
            value = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }
        return Of(value, valueType, [], nested: false);
    }

    /// <param name="records">The members of the records around the value, innermost first, for the form <c>enclosing</c>.</param>
    /// <param name="nested">Whether the value is inside another one, so that a record is put in parentheses.</param>
    private static string Of(JsonNode? value, JsonNode? type, IReadOnlyList<JsonArray> records, bool nested)
    {
        if (value is null)
            return Strings.Nothing;
        switch (type)
        {
            case JsonValue single when single.TryGetValue(out string? name):
                return SingleOf(value, name);
            case JsonObject { } form when form["enum"] is JsonArray members && value is JsonValue member && member.TryGetValue(out string? memberName):
                return members.FirstOrDefault(m => (string?)m?["name"] == memberName)?["display_name"]?.GetValue<string>() ?? memberName;
            case JsonObject { } form when form["record"] is JsonArray members && value is JsonObject record:
                return RecordOf(record, members, records, nested);
            case JsonObject { } form when form["array"] is { } elements && value is JsonArray array:
                var shown = array.Take(MostElements).Select(e => Of(e, elements, records, nested: true));
                var more = array.Count > MostElements ? $", … ({array.Count})" : "";
                return $"[{string.Join(", ", shown)}{more}]";
            case JsonObject { } form when form["enclosing"] is JsonValue up && up.TryGetValue(out int levels) && levels >= 1 && levels <= records.Count && value is JsonObject record:
                return RecordOf(record, records[levels - 1], [.. records.Skip(levels)], nested);
            default:
                return value.ToJsonString(Description.Json);
        }
    }

    /// <param name="outside">The members of the records around this one, innermost first.</param>
    private static string RecordOf(JsonObject record, JsonArray members, IReadOnlyList<JsonArray> outside, bool nested)
    {
        IReadOnlyList<JsonArray> inner = [members, .. outside];
        var parts = members.Select(m => $"{(string)m!["display_name"]!}: {Of(record[(string)m["name"]!], m["value_type"], inner, nested: true)}");
        var text = string.Join("; ", parts);
        return nested ? $"({text})" : text;
    }

    private static string SingleOf(JsonNode value, string type)
    {
        if (type == "file" && Files.Of(value) is { } file)
            return Files.TextOf(file);
        if (value is not JsonValue scalar)
            return value.ToJsonString(Description.Json);
        switch (type)
        {
            case "bool" when scalar.TryGetValue(out bool flag):
                return flag ? Strings.Yes : Strings.No;
            case "secret":
                return Strings.SecretSet;   // an account reads only that a secret is set (V3)
            case "date_time_offset" when scalar.TryGetValue(out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time):
                return time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture);
            default:
                return scalar.TryGetValue(out string? s) ? s : scalar.ToJsonString(Description.Json);
        }
    }
}
