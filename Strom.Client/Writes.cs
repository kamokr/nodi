using System.Text.Json;

namespace Strom;

/// <summary>The writes of one <c>write</c> or <c>form</c>, with the modules' own declarations. The server performs them in one scope for the connection's account, in their order.</summary>
public sealed class Writes
{
    private readonly List<Action<Utf8JsonWriter>> _writes = [];

    /// <summary>How many there are.</summary>
    public int Count => _writes.Count;

    /// <summary>Creates a node (N1).</summary>
    /// <param name="values">The values it is given. A property left out gets its initial value.</param>
    /// <param name="id">The id of the new node. Null: a new random one.</param>
    /// <returns>The id of the new node.</returns>
    public Uuid Create(NodeType type, Uuid parent, Action<Values>? values = null, Uuid? id = null)
    {
        var node = id ?? Uuid.NewRandom();
        string? json = null;
        if (values is not null)
        {
            var given = new Values();
            values(given);
            json = given.ToJson(withNothing: true);
        }
        Add("create", w =>
        {
            w.WriteString("type", type.Name);
            w.WriteString("parent", parent.ToString());
            w.WriteString("node", node.ToString());
            if (json is not null)
            {
                w.WritePropertyName("values");
                w.WriteRawValue(json, skipInputValidation: true);
            }
        });
        return node;
    }

    public void Set<T>(Uuid node, Property<T> property, T? value) => SetJson(node, property, value is null ? null : Wire.Json(value));

    public void Set(Uuid node, Ref reference, Uuid? target) => SetJson(node, reference, target is { IsEmpty: false } id ? Wire.Json(id.ToString()) : null);

    /// <summary>Empties a property that holds one value.</summary>
    public void Clear(Uuid node, Property property) => SetJson(node, property, null);

    public void Put<T>(Uuid node, Map<T> map, string key, T value) => PutJson(node, map, key, Wire.Json(value), null, null);

    /// <summary>Puts a node in a list: at the end, or before or after a node that the list contains. A node that the list already contains is moved.</summary>
    public void Put(Uuid node, Refs list, Uuid target, Uuid? before = null, Uuid? after = null) => PutJson(node, list, target.ToString(), null, before, after);

    public void Put<T>(Uuid node, Refs<T> list, Uuid target, T value) => PutJson(node, list, target.ToString(), Wire.Json(value), null, null);

    public void Remove<T>(Uuid node, Map<T> map, string key) => RemoveKey(node, map, key);

    public void Remove(Uuid node, Refs list, Uuid target) => RemoveKey(node, list, target.ToString());

    public void Remove<T>(Uuid node, Refs<T> list, Uuid target) => RemoveKey(node, list, target.ToString());

    /// <summary>Deletes a node and everything under it (N4).</summary>
    public void Delete(Uuid node) => Add("delete", w => w.WriteString("node", node.ToString()));

    /// <summary>Refuses the commit unless the property holds what the user saw: for a secret, only whether there is one.</summary>
    public void Expect<T>(Uuid node, Property<T> property, T? seen) => ExpectJson(node, property, null, seen is null ? null : Wire.Json(seen));

    public void Expect(Uuid node, Ref reference, Uuid? seen) => ExpectJson(node, reference, null, seen is { IsEmpty: false } id ? Wire.Json(id.ToString()) : null);

    public void Expect<T>(Uuid node, Map<T> map, string key, T? seen) => ExpectJson(node, map, key, seen is null ? null : Wire.Json(seen));

    /// <summary>Refuses the commit unless the list contains the node, or does not, as the user saw. The order is not compared.</summary>
    public void Expect(Uuid node, Refs list, Uuid target, bool named) => ExpectJson(node, list, target.ToString(), named ? "true" : "false");

    public void Expect<T>(Uuid node, Refs<T> list, Uuid target, T? seen) => ExpectJson(node, list, target.ToString(), seen is null ? null : Wire.Json(seen));

    /// <summary>Refuses the commit unless the property holds no value and no element.</summary>
    public void ExpectNothing(Uuid node, Property property) => Add("expect_nothing", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property.Name);
    });

    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartArray("writes");
        foreach (var write in _writes)
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private void SetJson(Uuid node, Property property, string? json) => Add("set", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property.Name);
        WriteValue(w, json);
    });

    private void PutJson(Uuid node, Property property, string key, string? json, Uuid? before, Uuid? after) => Add("put", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property.Name);
        w.WriteString("key", key);
        if (json is not null)
            WriteValue(w, json);
        if (before is { } b)
            w.WriteString("before", b.ToString());
        if (after is { } a)
            w.WriteString("after", a.ToString());
    });

    private void RemoveKey(Uuid node, Property property, string key) => Add("remove", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property.Name);
        w.WriteString("key", key);
    });

    private void ExpectJson(Uuid node, Property property, string? key, string? json) => Add("expect", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property.Name);
        if (key is not null)
            w.WriteString("key", key);
        WriteValue(w, json);
    });

    private static void WriteValue(Utf8JsonWriter w, string? json)
    {
        w.WritePropertyName("value");
        if (json is null)
            w.WriteNullValue();
        else
            w.WriteRawValue(json, skipInputValidation: true);
    }

    private void Add(string what, Action<Utf8JsonWriter> fields) => _writes.Add(w =>
    {
        w.WriteString("do", what);
        fields(w);
    });
}
