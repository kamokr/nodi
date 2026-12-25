using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nodi.GuiConsole;

/// <summary>The shape of a property (T2).</summary>
internal enum Shape { Property, Map, Ref, Refs }

/// <summary>
/// What the server's modules declare, as the server's description says (Type descriptions, T1 to T4): with the copy, everything
/// that a generic client knows. Every list is in the order of the description.
/// </summary>
internal sealed class Description
{
    private static readonly ConditionalWeakTable<Schema, Description> OfSchemas = [];

    /// <summary>How values in the description are written to compare them with the JSON in a copy, which is Nodi's JSON text (W8).</summary>
    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dictionary<string, TypeInfo> _types;
    private readonly Dictionary<string, int> _order;

    private Description(JsonNode description)
    {
        Permissions = [.. description["permissions"]!.AsArray().Select(p => new PermissionInfo((string)p!["name"]!, (string)p["display_name"]!, Names(p["implies"])))];
        Types = [.. description["types"]!.AsArray().Select(t => TypeOf(t!))];
        _types = Types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _order = Types.Select((t, i) => (t.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal);
    }

    /// <summary>Every permission that the modules declare.</summary>
    public IReadOnlyList<PermissionInfo> Permissions { get; }

    /// <summary>Every type, with what extensions add to it.</summary>
    public IReadOnlyList<TypeInfo> Types { get; }

    /// <summary>The description of the schema that a copy has, read once for each schema.</summary>
    public static Description Of(Schema schema) => OfSchemas.GetValue(schema, s => new Description(JsonNode.Parse(s.ToJson())!));

    /// <summary>The description in its JSON (T5).</summary>
    public static Description FromJson(string json) => new(JsonNode.Parse(json)!);

    public TypeInfo? FindType(string name) => _types.GetValueOrDefault(name);

    /// <summary>Where the type is in the description. A type that it does not describe comes last.</summary>
    public int OrderOf(string type) => _order.GetValueOrDefault(type, int.MaxValue);

    private static TypeInfo TypeOf(JsonNode t) => new(
        (string)t["name"]!, (string)t["display_name"]!, Names(t["under"]), (string)t["manage"]!, (bool?)t["memory"] ?? false,
        [.. t["properties"]!.AsArray().Select(p => PropertyOf(p!))],
        [.. t["rules"]!.AsArray().Select(r => new RuleInfo((string)r!["name"]!, (string)r["text"]!))],
        [.. t["actions"]!.AsArray().Select(a => new ActionInfo(
            (string)a!["name"]!, (string)a["display_name"]!, (string)a["permission"]!,
            [.. a["when"]!.AsArray().Select(c => new ConditionInfo((string)c!["property"]!, [.. c["values"]!.AsArray().Select(v => v?.ToJsonString(Json) ?? "null")]))],
            [.. a["arguments"]!.AsArray().Select(p => PropertyOf(p!))],
            [.. a["results"]!.AsArray().Select(p => PropertyOf(p!))]))]);

    private static PropertyInfo PropertyOf(JsonNode p) => new((string)p["name"]!, (string)p["display_name"]!, (string)p["shape"]! switch
    {
        "map" => Shape.Map,
        "ref" => Shape.Ref,
        "refs" => Shape.Refs,
        _ => Shape.Property,
    })
    {
        ValueType = p["value_type"]?.DeepClone(),
        Read = (string?)p["read"],
        Write = (string?)p["write"],
        Needs = (string?)p["needs"],
        To = p["to"] is { } to ? Names(to) : null,
        Essential = (bool?)p["essential"] ?? false,
        Memory = (bool?)p["memory"] ?? false,
        Required = (bool?)p["required"] ?? false,
        Min = p["min"]?.DeepClone(),
        Max = p["max"]?.DeepClone(),
        MaxLength = (int?)p["max_length"],
        Pattern = (string?)p["pattern"],
        Choices = p["choices"]?.AsArray().Select(c => c?.ToJsonString(Json) ?? "null").ToList(),
        MaxCount = (int?)p["max_count"],
        MaxSize = (long?)p["max_size"],
        Accept = p["accept"] is { } accept ? Names(accept) : null,
    };

    private static IReadOnlyList<string> Names(JsonNode? names) => names is null ? [] : [.. names.AsArray().Select(n => (string)n!)];
}

internal sealed record PermissionInfo(string Name, string DisplayName, IReadOnlyList<string> Implies);

internal sealed record RuleInfo(string Name, string Text);

/// <summary>A type, with its properties, rules and actions in the order of the description.</summary>
internal sealed record TypeInfo(string Name, string DisplayName, IReadOnlyList<string> Under, string Manage, bool Memory,
    IReadOnlyList<PropertyInfo> Properties, IReadOnlyList<RuleInfo> Rules, IReadOnlyList<ActionInfo> Actions)
{
    public PropertyInfo? FindProperty(string name) => Properties.FirstOrDefault(p => p.Name == name);

    public ActionInfo? FindAction(string name) => Actions.FirstOrDefault(a => a.Name == name);
}

/// <summary>A property of a type, an argument or a result of an action, or a member of a signal's payload.</summary>
internal sealed record PropertyInfo(string Name, string DisplayName, Shape Shape)
{
    /// <summary>The value type (T4) of a <c>Property&lt;T&gt;</c>, a <c>Map&lt;T&gt;</c> or a <c>Refs&lt;T&gt;</c>, and null otherwise.</summary>
    public JsonNode? ValueType { get; init; }

    /// <summary>For a property of a type: the permission that reads it.</summary>
    public string? Read { get; init; }

    /// <summary>For a property of a type: the permission that writes it.</summary>
    public string? Write { get; init; }

    /// <summary>For a reference: the permission that the writer needs on the node that it refers to.</summary>
    public string? Needs { get; init; }

    /// <summary>For a reference: the types that it can refer to. Null: any type.</summary>
    public IReadOnlyList<string>? To { get; init; }

    public bool Essential { get; init; }
    public bool Memory { get; init; }
    public bool Required { get; init; }
    public JsonNode? Min { get; init; }
    public JsonNode? Max { get; init; }
    public int? MaxLength { get; init; }
    public string? Pattern { get; init; }

    /// <summary>The values that it can hold, as JSON texts. Null: any.</summary>
    public IReadOnlyList<string>? Choices { get; init; }

    public int? MaxCount { get; init; }

    /// <summary>For a property that holds files: the largest size of one, in bytes.</summary>
    public long? MaxSize { get; init; }

    /// <summary>For a property that holds files: the media types that one can have, such as <c>image/png</c> or <c>image/*</c>. Null: any.</summary>
    public IReadOnlyList<string>? Accept { get; init; }

    /// <summary>Whether its values name files (Files' B2).</summary>
    public bool HoldsFiles => ValueType is JsonValue single && single.TryGetValue(out string? name) && name == "file";

    /// <summary>A map, or a list of nodes: it holds elements.</summary>
    public bool HasElements => Shape is Shape.Map or Shape.Refs;
}

/// <summary>An action, with the conditions under which it can be invoked (C1).</summary>
internal sealed record ActionInfo(string Name, string DisplayName, string Permission, IReadOnlyList<ConditionInfo> When,
    IReadOnlyList<PropertyInfo> Arguments, IReadOnlyList<PropertyInfo> Results);

/// <summary>A property of the node, and the values, as JSON texts, of which it must hold one.</summary>
internal sealed record ConditionInfo(string Property, IReadOnlyList<string> Values);
