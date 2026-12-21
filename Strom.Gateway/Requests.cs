using System.Text.Json;

namespace Strom;

/// <summary>A request, parsed strictly (G7, G9): every field that its operation defines, given once, in the right form.</summary>
internal abstract record Op
{
    /// <summary>Whether its answer names a commit, before which the copy must reach it (G8).</summary>
    public virtual bool NamesCommit => false;
}

internal sealed record HelloRequest(long Protocol, string Token) : Op;
internal sealed record RenewRequest : Op;
internal sealed record CancelRequest(long Request) : Op;
internal sealed record PingRequest : Op;
internal sealed record DescribeRequest : Op;

/// <param name="Form">A <c>form</c>, which never commits.</param>
internal sealed record WriteRequest(IReadOnlyList<Written> Writes, bool Form) : Op { public override bool NamesCommit => !Form; }

/// <param name="Form">An <c>action_form</c>, which invokes nothing.</param>
internal sealed record InvokeRequest(Uuid Node, string Action, string? Arguments, bool Form) : Op { public override bool NamesCommit => !Form; }

/// <param name="Search">The search that it continues. Null: it starts one.</param>
/// <param name="LooksFor">What the search that it starts looks for.</param>
internal sealed record LogRequest(Uuid? Search, LogSearch? LooksFor) : Op;

/// <summary>One write of a <c>write</c> or a <c>form</c>, as the kernel's entry point for JSON accepts it (W9).</summary>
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

    /// <summary>G7: the id of a request, if it has exactly one id, in a form to which the Gateway can answer.</summary>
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
    public static Op Read(JsonElement request, GatewaySettings settings)
    {
        var op = request.TryGetProperty("op", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()! : null;
        switch (op)
        {
            case "hello":
            {
                var f = new Fields(request, "The request", "id", "op", "protocol", "token");
                return new HelloRequest(f.Integer("protocol", long.MinValue, long.MaxValue), f.String("token"));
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
            case "log":
            {
                var f = new Fields(request, "The request", "id", "op", "search", "from", "to", "account", "node", "refused", "limit");
                if (f.OptionalId("search") is { } search)
                    return f.Count == 3 ? new LogRequest(search, null) : throw new Refusing(Trouble.Malformed("A log request names a search, or what to look for, not both."));
                return new LogRequest(null, new LogSearch
                {
                    From = f.OptionalTime("from"), To = f.OptionalTime("to"), Account = f.OptionalId("account"), Node = f.OptionalId("node"),
                    Refused = f.OptionalBoolean("refused") ?? false, Limit = f.Has("limit") ? (int)f.Integer("limit", 1, LogSearch.MostEntries) : new LogSearch().Limit,
                });
            }
            case "renew":
                _ = new Fields(request, "The request", "id", "op");
                return new RenewRequest();
            case "cancel":
                return new CancelRequest(new Fields(request, "The request", "id", "op", "request").Integer("request", 0, MaxId));
            case "ping":
                _ = new Fields(request, "The request", "id", "op");
                return new PingRequest();
            case "describe":
                _ = new Fields(request, "The request", "id", "op");
                return new DescribeRequest();
            default:
                _ = new Fields(request, "The request", "id", "op");   // an op given twice makes the request malformed
                throw new Refusing(Trouble.Malformed(op is null ? "The request has no op." : $"There is no op {op}."));
        }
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

    /// <summary>The fields of an object, each defined by the protocol and given once.</summary>
    private sealed class Fields
    {
        private readonly Dictionary<string, JsonElement> _fields = [];
        private readonly string _what;

        public Fields(JsonElement element, string what, params string[] defined)
        {
            _what = what;
            if (element.ValueKind != JsonValueKind.Object)
                throw new Refusing(Trouble.Malformed($"{what} is not an object."));
            foreach (var field in element.EnumerateObject())
            {
                if (!defined.Contains(field.Name))
                    throw new Refusing(Trouble.Malformed($"{what} has no field {field.Name}."));
                if (!_fields.TryAdd(field.Name, field.Value))
                    throw new Refusing(Trouble.Malformed($"{what} has {field.Name} twice."));
            }
        }

        public int Count => _fields.Count;

        public bool Has(string name) => _fields.ContainsKey(name);

        public JsonElement? Optional(string name) => _fields.TryGetValue(name, out var value) ? value : null;

        public JsonElement Required(string name) => Optional(name) ?? throw new Refusing(Trouble.Malformed($"{_what} needs {name}."));

        public Refusing WrongForm(string name) => new(Trouble.Malformed($"In {_what}, {name} has the wrong form."));

        public string String(string name) => Required(name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : throw WrongForm(name);

        public string? OptionalString(string name) => Has(name) ? String(name) : null;

        public Uuid Id(string name) => Uuid.TryParse(String(name), out var id) ? id : throw WrongForm(name);

        public Uuid? OptionalId(string name) => Has(name) ? Id(name) : null;

        public bool? OptionalBoolean(string name) => Optional(name)?.ValueKind switch { null => null, JsonValueKind.True => true, JsonValueKind.False => false, _ => throw WrongForm(name) };

        /// <summary>In the form in which W7 serializes a time.</summary>
        public DateTimeOffset? OptionalTime(string name)
        {
            if (Optional(name) is not { } value)
                return null;
            try
            {
                return value.Deserialize<DateTimeOffset>(StromJson.Options);
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
            {
                throw WrongForm(name);
            }
        }

        public long Integer(string name, long min, long max)
            => Required(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) && number >= min && number <= max ? number : throw WrongForm(name);

        public JsonElement Array(string name) => Required(name) is { ValueKind: JsonValueKind.Array } value ? value : throw WrongForm(name);

        /// <summary>A value as JSON. Null: it is <c>null</c>.</summary>
        public string? Json(string name) => Required(name) is var value && value.ValueKind == JsonValueKind.Null ? null : value.GetRawText();
    }
}
