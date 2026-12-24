using System.Reflection;
using System.Text.Json;

namespace Nodi;

/// <summary>Reads a description back into the modules that it describes, the reverse of <see cref="Description"/>: what it leaves out (T2) they do not have.</summary>
internal sealed class Described
{
    private static readonly MethodInfo ValuedOf = typeof(Described).GetMethod(nameof(Valued), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly Dictionary<string, Permission> _permissions = new[] { Permission.Anyone, Permission.Nobody, Permission.Self }.ToDictionary(p => p.Name);
    private readonly Dictionary<string, NodeType> _types = [];

    /// <remarks>If it is not a description, it throws one of the exceptions that <see cref="Schema.FromJson"/> catches.</remarks>
    public static IReadOnlyList<Module> Read(string description)
    {
        using var document = JsonDocument.Parse(description, new() { MaxDepth = 256 });   // three levels for each level of a value, and a value can have 64
        return new Described().Read(document.RootElement);
    }

    /// <returns>A module for each name that permissions and types start with. Each type has what extensions add to it.</returns>
    private List<Module> Read(JsonElement description)
    {
        var permissions = All(description, "permissions").ToDictionary(NameOf);
        List<string> names = [.. permissions.Keys];
        foreach (var name in names)
            Find(name);
        foreach (var type in All(description, "types"))
            _types.Add(NameOf(type), TypeOf(type));
        foreach (var type in _types.Values)   // the types that references name are looked up now, rather than when one is first used
            _ = type.Properties.Concat(type.Actions.SelectMany(a => a.Arguments.Concat(a.Results))).Concat(type.Signals.SelectMany(s => s.Payload)).Select(p => (p as IReference)?.Targets.Types).ToList();
        return [.. names.Concat(_types.Keys).Select(ModuleOf).Distinct().Select(m => new Module(m)
        {
            Permissions = [.. names.Where(n => ModuleOf(n) == m).Select(n => _permissions[n])],
            Types = [.. _types.Values.Where(t => ModuleOf(t.Name) == m)],
        })];

        // a permission is made after those that it implies, wherever the description lists them
        Permission Find(string name)
        {
            if (_permissions.TryGetValue(name, out var permission))
                return permission;
            if (!permissions.Remove(name, out var json))
                throw new FormatException($"{name} is not described, or implies itself.");
            _permissions.Add(name, permission = new Permission(name, [.. Names(json, "implies").Select(Find)]) { DisplayName = DisplayNameOf(json) });
            return permission;
        }

        static string ModuleOf(string name) => name[..name.IndexOf('.')];
    }

    private NodeType TypeOf(JsonElement type)
    {
        var (under, properties) = (Names(type, "under"), All(type, "properties").Select(PropertyOf).ToList());
        return new(NameOf(type))
        {
            DisplayName = DisplayNameOf(type), Under = () => [.. under.Select(n => _types[n])], Manage = _permissions[Text(type, "manage")], Memory = Is(type, "memory"), Properties = properties,
            Rules = [.. All(type, "rules").Select(r => new Rule(NameOf(r), Text(r, "text"), _ => 0))],
            Actions = [.. All(type, "actions").Select(a => new NodeAction(NameOf(a), _permissions[Text(a, "permission")])
            {
                DisplayName = DisplayNameOf(a), Arguments = [.. All(a, "arguments").Select(PropertyOf)], Results = [.. All(a, "results").Select(PropertyOf)],
                When = [.. All(a, "when").Select(c => new Condition(properties.First(p => p.Name == Text(c, "property")), [.. All(c, "values").Select(v => v.GetRawText())]))],
            })],
            Signals = [.. All(type, "signals").Select(s => new Signal(NameOf(s), _permissions[Text(s, "permission")]) { DisplayName = DisplayNameOf(s), Payload = [.. All(s, "payload").Select(PropertyOf)] })],
        };
    }

    private Property PropertyOf(JsonElement property)
    {
        var (name, shape) = (NameOf(property), Text(property, "shape"));
        var made = property.TryGetProperty("value_type", out var type) ? (Property)ValuedOf.MakeGenericMethod(ValueTypeOf(type)).Invoke(this, [property, shape])!
            : shape == "ref" ? new Ref(name) { Needs = PermissionOf(property, "needs"), To = TargetsOf(property), Essential = Is(property, "essential") }
            : shape == "refs" ? new Refs(name) { Needs = PermissionOf(property, "needs"), To = TargetsOf(property), MaxCount = MaxCountOf(property) }
            : throw new FormatException($"{name} has no value type.");
        return made with { DisplayName = DisplayNameOf(property), Read = PermissionOf(property, "read"), Write = PermissionOf(property, "write"), Memory = Is(property, "memory"), Required = Is(property, "required") };
    }

    private Valued<T> Valued<T>(JsonElement property, string shape)
    {
        var name = NameOf(property);
        Valued<T> made = shape switch
        {
            "property" => new Property<T>(name),
            "map" => new Map<T>(name) { MaxCount = MaxCountOf(property) },
            "refs" => new Refs<T>(name) { Needs = PermissionOf(property, "needs"), To = TargetsOf(property), MaxCount = MaxCountOf(property) },
            _ => throw new FormatException($"{name} has an unknown shape."),
        };
        if (property.TryGetProperty("min", out var min))
            made = made with { Min = Value(min) };
        if (property.TryGetProperty("max", out var max))
            made = made with { Max = Value(max) };
        if (property.TryGetProperty("max_length", out var length))
            made = made with { MaxLength = length.GetInt32() };
        if (property.TryGetProperty("pattern", out var pattern))
            made = made with { Pattern = pattern.GetString() };
        if (property.TryGetProperty("choices", out var choices))
            made = made with { Choices = [.. choices.EnumerateArray().Select(Value)] };
        if (property.TryGetProperty("max_size", out var size))
            made = made with { MaxSize = size.GetInt64() };
        if (property.TryGetProperty("accept", out _))
            made = made with { Accept = Names(property, "accept") };
        return made;

        static T Value(JsonElement json) => json.Deserialize<T>(NodiJson.Options)!;
    }

    /// <summary>The .NET type that a <c>value_type</c> names. The members of an enum are strings, and what is composed stays JSON, because a client may have no .NET type for either.</summary>
    private static Type ValueTypeOf(JsonElement type)
        => type.ValueKind == JsonValueKind.String ? ValueTypes.Named(type.GetString()!) ?? throw new FormatException($"{type} is not a type of value.")
            : type.TryGetProperty("enum", out _) ? typeof(string)
            : typeof(JsonElement);

    private Permission? PermissionOf(JsonElement of, string member) => of.TryGetProperty(member, out var name) ? _permissions[name.GetString()!] : null;
    private Func<NodeType[]>? TargetsOf(JsonElement reference) => reference.TryGetProperty("to", out _) && Names(reference, "to") is var to ? () => [.. to.Select(n => _types[n])] : null;
    private static int MaxCountOf(JsonElement property) => property.GetProperty("max_count").GetInt32();
    private static string NameOf(JsonElement of) => Text(of, "name");
    private static string DisplayNameOf(JsonElement of) => Text(of, "display_name");
    private static string Text(JsonElement of, string member) => of.GetProperty(member).GetString() ?? throw new FormatException($"{member} is null.");
    private static bool Is(JsonElement of, string member) => of.TryGetProperty(member, out var value) && value.GetBoolean();
    private static List<JsonElement> All(JsonElement of, string member) => [.. of.GetProperty(member).EnumerateArray()];
    private static List<string> Names(JsonElement of, string member) => [.. All(of, member).Select(n => n.GetString()!)];
}
