using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Nodi;

/// <summary>What properties hold that belong to no node: the arguments and results of an action, the payload of a signal, and the values given to a new node.</summary>
public sealed class Values : Holder
{
    private readonly Func<Uuid, Node?> _find;
    private readonly Dictionary<string, Property> _declared = [];   // of what it holds, so that it can be serialized as JSON

    /// <summary>Values that hold nothing yet.</summary>
    public Values() : this(null, null) { }

    internal Values(NodeFacts? facts = null, Func<Uuid, Node?>? find = null) => (Facts, _find) = (facts ?? NodeFacts.None, find ?? (_ => null));

    /// <summary>Facts with the properties that they were given with, so that they can be serialized.</summary>
    internal Values(NodeFacts facts, IEnumerable<Property> declared, Func<Uuid, Node?> find) : this(facts, find)
    {
        var held = facts.All.Select(f => f.Property).ToHashSet();
        foreach (var property in declared.Where(p => held.Contains(p.Name)))
            _declared.TryAdd(property.Name, property);
    }

    internal NodeFacts Facts { get; private set; }

    // ---- as JSON: a values object, with a member for each property, by its name ----

    /// <summary>A values object as the server sends it, deserialized as the declarations say, and as leniently as stored values (W8). What they do not declare is left out.</summary>
    /// <param name="find">The nodes that it refers to, for <see cref="Holder.Target"/> and the like.</param>
    public static Values FromJson(string json, IEnumerable<Property> declared, Func<Uuid, Node?>? find = null)
    {
        var (values, known) = (new Values(find: find), new Dictionary<string, Property>());
        foreach (var property in declared)
            known.TryAdd(property.Name, property);
        using var document = JsonDocument.Parse(json);
        foreach (var member in document.RootElement.EnumerateObject())
        {
            if (known.TryGetValue(member.Name, out var property))
                values.Read(property, member.Value, strictly: false);
        }
        return values;
    }

    /// <summary>As a values object. A property that holds nothing is left out, as the server sends it.</summary>
    /// <exception cref="InvalidOperationException">It holds a value that was not given with its property, and so cannot be serialized.</exception>
    /// <param name="withNothing">A property that was given nothing is a member that is <c>null</c>, as clients send it, so that it does not get its initial value.</param>
    public string ToJson(bool withNothing = false)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            foreach (var name in Facts.All.Select(f => f.Property).Distinct())
            {
                var property = _declared.GetValueOrDefault(name) ?? throw new InvalidOperationException($"For {name}, the values hold only the facts.");
                if (!Has(property))
                {
                    if (withNothing)
                        writer.WriteNull(name);
                    continue;
                }
                writer.WritePropertyName(name);
                if (property is Refs list)
                {
                    writer.WriteStartArray();
                    foreach (var target in Get(list))
                        writer.WriteStringValue(target.ToString());
                    writer.WriteEndArray();
                }
                else if (property.HasElements)
                {
                    writer.WriteStartObject();
                    foreach (var (key, held) in ElementsOf(property))
                    {
                        writer.WritePropertyName(key.ToString());
                        writer.WriteRawValue(held.ToJson()!, skipInputValidation: true);
                    }
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteRawValue(HeldIn(property)!.ToJson()!, skipInputValidation: true);
                }
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>W9: a values object from outside the server, with each member deserialized strictly as its property's declared type.</summary>
    /// <param name="find">The property that may be given under a name. Null: none.</param>
    /// <param name="unknown">The problem to report for a name under which no property may be given.</param>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: a member is not a valid value, is given twice, or has a name that is not declared here.</exception>
    internal void ReadStrictly(string json, Func<string, Property?> find, Func<string, Problem> unknown)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("A values object is a JSON object.", nameof(json));
        var given = new HashSet<string>();
        foreach (var member in document.RootElement.EnumerateObject())
        {
            var property = find(member.Name) ?? throw new Refused(unknown(member.Name));
            if (!given.Add(member.Name))
                throw new Refused(NoValue(property));
            Read(property, member.Value, strictly: true);
        }
    }

    /// <summary>What a member holds. When deserializing strictly, what cannot be deserialized is refused; otherwise it is left out or held as it is, as stored values are.</summary>
    private void Read(Property property, JsonElement json, bool strictly)
    {
        if (json.ValueKind == JsonValueKind.Null)
        {
            if (!property.HasElements)
                With(property, default, Held.Nothing);
            return;
        }
        if (property.HasElements && json.ValueKind != (property is Refs ? JsonValueKind.Array : JsonValueKind.Object))
        {
            Fail();
            return;
        }
        if (property is Refs list)
        {
            foreach (var element in json.EnumerateArray())
            {
                if (TargetIn(element.ValueKind == JsonValueKind.String ? element.GetString() : null) is { } target && Facts[list.Name, target] is null)
                    Put(list, target);
                else
                    Fail();
            }
        }
        else if (property.HasElements)
        {
            foreach (var element in json.EnumerateObject())
            {
                Key key = property is IReference ? TargetIn(element.Name) ?? default : KeyIn(property, element.Name);
                if (!key.IsNone && Facts[property.Name, key] is null)
                    With(property, key, HeldOf(element.Value));
                else
                    Fail();
            }
        }
        else
        {
            With(property, default, HeldOf(json));
        }

        Held HeldOf(JsonElement value) => strictly ? property.ReadStrictly(value.GetRawText()) : property.HeldOf(value.GetRawText());

        void Fail()
        {
            if (strictly)
                throw new Refused(NoValue(property));
        }
    }

    private static Uuid? TargetIn(string? text) => Uuid.TryParse(text, out var target) && !target.IsEmpty ? target : null;

    private static Problem NoValue(Property property) => Refusals.NoValue(property);

    /// <summary>Sets a property that holds one value, and returns these values.</summary>
    /// <param name="value">Null: it holds nothing.</param>
    public Values Set<T>(Property<T> property, T? value) => With(property, default, value is null ? Held.Nothing : property.Hold(value));
    /// <summary>Sets a reference, and returns these values.</summary>
    /// <param name="target">Null: it refers to no node.</param>
    public Values Set(Ref reference, Uuid? target) => With(reference, default, target is { IsEmpty: false } id ? new Held(id) : Held.Nothing);
    /// <summary>Puts an element in a map, and returns these values.</summary>
    public Values Put<T>(Map<T> map, string key, T value) => With(map, KeyIn(map, key), map.Hold(value));

    /// <summary>At the end.</summary>
    public Values Put(Refs list, Uuid target) => With(list, target, new Held(RankIn(this, list, target)));

    /// <summary>Puts a node in a list with a value of its own, and returns these values.</summary>
    public Values Put<T>(Refs<T> list, Uuid target, T value) => With(list, target, list.Hold(value));

    /// <summary>A key that a map can have, or <see cref="Why.Invalid"/>.</summary>
    internal static Key KeyIn(Property map, string key) => key is { Length: >= 1 and <= Bounds.KeyLength } && IsText(key) ? key : throw new Refused(Refusals.NoKey(map));

    /// <summary>Whether it contains no unpaired surrogate: a store holds text as UTF-8, and JSON is sent as UTF-8, which cannot represent one.</summary>
    internal static bool IsText(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(text, out _, out var used) != OperationStatus.Done)
                return false;
            text = text[used..];
        }
        return true;
    }

    /// <summary>The rank, as JSON, that puts a node at a position among the nodes that the writer sees: at the end, or directly before or after another node.</summary>
    /// <returns>Null if the other one is not there.</returns>
    internal static string? RankIn(Holder holder, Refs list, Uuid target, Uuid? before = null, Uuid? after = null)
    {
        var others = holder.ElementsOf(list).Where(e => e.Key.Node != target).Select(e => (Id: e.Key.Node, Rank: e.Value.TryRead<string>(out var rank) ? rank : "")).ToList();
        var ranks = others.Select(o => o.Rank);
        if ((before ?? after) is not { } other)
            return Json(Rank.For(target, ranks.Max(StringComparer.Ordinal), null));
        if (others.FirstOrDefault(o => o.Id == other) is not { Rank: { } at })
            return null;
        // two nodes can have the same rank, though hardly ever: then the position is next to both
        return Json(before is not null
            ? Rank.For(target, ranks.Where(r => string.CompareOrdinal(r, at) < 0).Max(StringComparer.Ordinal), at)
            : Rank.For(target, at, ranks.Where(r => string.CompareOrdinal(r, at) > 0).Min(StringComparer.Ordinal)));

        static string Json(string rank) => JsonSerializer.Serialize(rank);
    }

    internal Values With(Property property, Key key, Held? held)
    {
        Facts = Facts.With(property.Name, key, held);
        _declared[property.Name] = property;
        return this;
    }

    internal override Held? HeldIn(Property property) => Facts[property.Name] is { IsNothing: false } held && Reads(property, held) ? held : null;
    internal override IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Property property) => Facts.Elements(property.Name).Where(e => Reads(property, e.Value));
    private bool Reads(Property property, Held held) => (_declared.GetValueOrDefault(property.Name)?.IsLike(property) ?? true) && property.CanHold(held);
    private protected override Node? Named(Uuid id) => _find(id);
}
