using System.Text.Json;

namespace Strom;

/// <summary>A request, read strictly (G7, G9): every field that its operation defines, once, in its form.</summary>
internal abstract record Op
{
    /// <summary>Whether its answer names a commit, before which the copy must reach it (G8).</summary>
    public virtual bool NamesCommit => false;
}

internal sealed record HelloRequest(long Protocol, string Token) : Op;
internal sealed record FollowRequest(IReadOnlyList<Part> Parts) : Op { public override bool NamesCommit => true; }
internal sealed record RenewRequest : Op;
internal sealed record CancelRequest(long Request) : Op;
internal sealed record PingRequest : Op;

/// <param name="Value">The JSON of the value looked for, if the search has one. <c>null</c> as JSON finds nothing.</param>
internal sealed record SearchRequest(string? Type, string? Property, string? Value, bool HasValue, string? Key, Uuid? Node) : Op { public override bool NamesCommit => true; }

/// <param name="Form">A <c>form</c>, which never commits.</param>
internal sealed record WriteRequest(IReadOnlyList<Written> Writes, bool Form) : Op { public override bool NamesCommit => !Form; }

/// <param name="Form">An <c>action_form</c>, which invokes nothing.</param>
internal sealed record InvokeRequest(Uuid Node, string Action, string? Arguments, bool Form) : Op { public override bool NamesCommit => !Form; }

/// <summary>One write of a <c>write</c> or a <c>form</c>, as the kernel's way in for JSON takes it (W9).</summary>
internal abstract record Written
{
    public abstract void Apply(Scope s);
}

internal sealed record Creating(string Type, Uuid Parent, Uuid Node, string? Values) : Written { public override void Apply(Scope s) => s.Create(Type, Parent, Values, Node); }
internal sealed record Setting(Uuid Node, string Property, string? Value) : Written { public override void Apply(Scope s) => s.Set(Node, Property, Value); }
internal sealed record Putting(Uuid Node, string Property, string Key, string? Value, Uuid? Before, Uuid? After) : Written { public override void Apply(Scope s) => s.Put(Node, Property, Key, Value, Before, After); }
internal sealed record Removing(Uuid Node, string Property, string Key) : Written { public override void Apply(Scope s) => s.Remove(Node, Property, Key); }
internal sealed record Deleting(Uuid Node) : Written { public override void Apply(Scope s) => s.Delete(Node); }
internal sealed record Expecting(Uuid Node, string Property, string? Key, string? Value) : Written { public override void Apply(Scope s) => s.Expect(Node, Property, Key, Value); }
internal sealed record ExpectingNothing(Uuid Node, string Property) : Written { public override void Apply(Scope s) => s.ExpectNothing(Node, Property); }

internal static class Requests
{
    /// <summary>The largest id, which JavaScript represents exactly.</summary>
    public const long MaxId = (1L << 53) - 1;

    /// <summary>Of a part (G5): all levels below its node.</summary>
    public const int MaxDepth = 100;

    /// <summary>Nodes in the answer to a search.</summary>
    public const int MaxFound = 10_000;

    /// <summary>G7: the id of a request, if it has exactly one of the form that the Gateway can answer.</summary>
    public static bool TryGetId(JsonElement request, out long id)
    {
        id = -1;
        if (request.ValueKind != JsonValueKind.Object)
            return false;
        var found = 0;
        foreach (var field in request.EnumerateObject())
        {
            if (field.Name != "id")
                continue;
            if (++found > 1 || field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt64(out id) || id is < 0 or > MaxId)
                return false;
        }
        return found == 1;
    }

    /// <exception cref="Refusing">It is malformed, or asks for more than the limits allow.</exception>
    public static Op Read(JsonElement request, GatewaySettings settings, Schema schema)
    {
        var op = request.TryGetProperty("op", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()! : null;
        switch (op)
        {
            case "hello":
            {
                var f = new Fields(request, "The request", "id", "op", "protocol", "token");
                return new HelloRequest(f.Integer("protocol", long.MinValue, long.MaxValue), f.String("token"));
            }
            case "follow":
            {
                var f = new Fields(request, "The request", "id", "op", "parts");
                var parts = f.Array("parts");
                if (parts.GetArrayLength() > settings.MaxParts)
                    throw new Refusing(Trouble.TooMany($"A follow has at most {settings.MaxParts} parts."));
                return new FollowRequest([.. parts.EnumerateArray().Select(p => PartOf(p, settings, schema))]);
            }
            case "search":
            {
                var f = new Fields(request, "The request", "id", "op", "type", "property", "value", "key", "node");
                var (type, property, key, node) = (f.OptionalString("type"), f.OptionalString("property"), f.OptionalString("key"), f.OptionalId("node"));
                var hasValue = f.Has("value");
                var conditions = (hasValue ? 1 : 0) + (key is null ? 0 : 1) + (node is null ? 0 : 1);
                if (property is null ? conditions > 0 || type is null : conditions != 1)
                    throw new Refusing(Trouble.Malformed("A search has a type, a property with one of value, key and node, or both."));
                return new SearchRequest(type, property, hasValue ? f.Json("value") : null, hasValue, key, node);
            }
            case "write" or "form":
            {
                var f = new Fields(request, "The request", "id", "op", "writes");
                var writes = f.Array("writes");
                if (writes.GetArrayLength() > settings.MaxWrites)
                    throw new Refusing(Trouble.TooMany($"A {op} has at most {settings.MaxWrites} writes."));
                return new WriteRequest([.. writes.EnumerateArray().Select(WrittenOf)], op == "form");
            }
            case "invoke" or "action_form":
            {
                var f = new Fields(request, "The request", "id", "op", "node", "action", "arguments");
                var arguments = f.Optional("arguments") is { } given ? given.ValueKind == JsonValueKind.Object ? given.GetRawText() : throw f.WrongForm("arguments") : null;
                return new InvokeRequest(f.Id("node"), f.String("action"), arguments, op == "action_form");
            }
            case "renew":
                _ = new Fields(request, "The request", "id", "op");
                return new RenewRequest();
            case "cancel":
                return new CancelRequest(new Fields(request, "The request", "id", "op", "request").Integer("request", 0, MaxId));
            case "ping":
                _ = new Fields(request, "The request", "id", "op");
                return new PingRequest();
            default:
                _ = new Fields(request, "The request", "id", "op");   // an op given twice is malformed for that
                throw new Refusing(Trouble.Malformed(op is null ? "The request has no op." : $"There is no op {op}."));
        }
    }

    private static Part PartOf(JsonElement element, GatewaySettings settings, Schema schema)
    {
        var f = new Fields(element, "A part", "node", "depth", "properties");
        var node = f.Id("node");
        var depth = f.Has("depth") ? (int)f.Integer("depth", 0, MaxDepth) : MaxDepth;
        if (f.Optional("properties") is not { } listed)
            return new Part(node) { Depth = depth };
        if (listed.ValueKind != JsonValueKind.Array)
            throw f.WrongForm("properties");
        if (listed.GetArrayLength() > settings.MaxParts)
            throw new Refusing(Trouble.TooMany($"A part has at most {settings.MaxParts} properties."));
        var properties = new List<Property>();
        foreach (var name in listed.EnumerateArray())
        {
            var text = name.ValueKind == JsonValueKind.String ? name.GetString()! : throw f.WrongForm("properties");
            properties.Add(schema.FindProperty(text) ?? throw new Refusing(new Trouble("invalid", "Strom.NoProperty", $"A node has no {text}.", node, text)));
        }
        return new Part(node) { Depth = depth, Properties = properties };
    }

    private static Written WrittenOf(JsonElement element)
    {
        var what = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("do", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
        switch (what)
        {
            case "create":
            {
                var f = new Fields(element, "A create", "do", "type", "parent", "node", "values");
                var values = f.Optional("values") is { } given ? given.ValueKind == JsonValueKind.Object ? given.GetRawText() : throw f.WrongForm("values") : null;
                return new Creating(f.String("type"), f.Id("parent"), f.Id("node"), values);
            }
            case "set":
            {
                var f = new Fields(element, "A set", "do", "node", "property", "value");
                return new Setting(f.Id("node"), f.String("property"), f.Json("value"));
            }
            case "put":
            {
                var f = new Fields(element, "A put", "do", "node", "property", "key", "value", "before", "after");
                var (before, after) = (f.OptionalId("before"), f.OptionalId("after"));
                if (before is not null && after is not null)
                    throw new Refusing(Trouble.Malformed("A put has before or after, not both."));
                return new Putting(f.Id("node"), f.String("property"), f.String("key"), f.Has("value") ? f.Json("value") ?? throw f.WrongForm("value") : null, before, after);
            }
            case "remove":
            {
                var f = new Fields(element, "A remove", "do", "node", "property", "key");
                return new Removing(f.Id("node"), f.String("property"), f.String("key"));
            }
            case "delete":
                return new Deleting(new Fields(element, "A delete", "do", "node").Id("node"));
            case "expect":
            {
                var f = new Fields(element, "An expect", "do", "node", "property", "key", "value");
                return new Expecting(f.Id("node"), f.String("property"), f.OptionalString("key"), f.Json("value"));
            }
            case "expect_nothing":
            {
                var f = new Fields(element, "An expect_nothing", "do", "node", "property");
                return new ExpectingNothing(f.Id("node"), f.String("property"));
            }
            default:
                if (element.ValueKind == JsonValueKind.Object)
                    _ = new Fields(element, "A write", "do");
                throw new Refusing(Trouble.Malformed(what is null ? "A write has no do." : $"There is no write {what}."));
        }
    }

    /// <summary>The fields of an object, each of which the protocol defines and that is given once.</summary>
    private sealed class Fields
    {
        private readonly Dictionary<string, JsonElement> _fields = [];
        private readonly string _what;

        public Fields(JsonElement element, string what, params string[] defined)
        {
            _what = what;
            if (element.ValueKind != JsonValueKind.Object)
                throw new Refusing(Trouble.Malformed($"{what} is no object."));
            foreach (var field in element.EnumerateObject())
            {
                if (!defined.Contains(field.Name))
                    throw new Refusing(Trouble.Malformed($"{what} has no field {field.Name}."));
                if (!_fields.TryAdd(field.Name, field.Value))
                    throw new Refusing(Trouble.Malformed($"{what} has {field.Name} twice."));
            }
        }

        public bool Has(string name) => _fields.ContainsKey(name);

        public JsonElement? Optional(string name) => _fields.TryGetValue(name, out var value) ? value : null;

        public JsonElement Required(string name) => Optional(name) ?? throw new Refusing(Trouble.Malformed($"{_what} needs {name}."));

        public Refusing WrongForm(string name) => new(Trouble.Malformed($"{_what} has {name} of the wrong form."));

        public string String(string name) => Required(name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : throw WrongForm(name);

        public string? OptionalString(string name) => Has(name) ? String(name) : null;

        public Uuid Id(string name) => Uuid.TryParse(String(name), out var id) ? id : throw WrongForm(name);

        public Uuid? OptionalId(string name) => Has(name) ? Id(name) : null;

        public long Integer(string name, long min, long max)
            => Required(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) && number >= min && number <= max ? number : throw WrongForm(name);

        public JsonElement Array(string name) => Required(name) is { ValueKind: JsonValueKind.Array } value ? value : throw WrongForm(name);

        /// <summary>A value as JSON. Null: it is <c>null</c>.</summary>
        public string? Json(string name) => Required(name) is var value && value.ValueKind == JsonValueKind.Null ? null : value.GetRawText();
    }
}
