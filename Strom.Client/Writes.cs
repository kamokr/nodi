using System.Text.Json;

namespace Strom;

/// <summary>The writes of one <c>write</c> or <c>form</c>, with the modules' own declarations, or with names and JSON. The server performs them in one scope for the connection's account, in their order.</summary>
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
        CreateJson(type.Name, parent, json, node);
        return node;
    }

    /// <summary>Sets a property that holds one value.</summary>
    /// <param name="value">Null: it holds nothing any more.</param>
    public void Set<T>(Uuid node, Property<T> property, T? value) => SetJson(node, property.Name, value is null ? null : Wire.Json(value));

    /// <summary>Sets a reference.</summary>
    /// <param name="target">Null: it no longer refers to a node.</param>
    public void Set(Uuid node, Ref reference, Uuid? target) => SetJson(node, reference.Name, target is { IsEmpty: false } id ? Wire.Json(id.ToString()) : null);

    /// <summary>Empties a property that holds one value.</summary>
    public void Clear(Uuid node, Property property) => SetJson(node, property.Name, null);

    /// <summary>Puts an element in a map, or replaces the element with the same key.</summary>
    public void Put<T>(Uuid node, Map<T> map, string key, T value) => PutJson(node, map.Name, key, Wire.Json(value), null, null);

    /// <summary>Puts a node in a list: at the end, or before or after a node that the list contains. A node that the list already contains is moved.</summary>
    public void Put(Uuid node, Refs list, Uuid target, Uuid? before = null, Uuid? after = null) => PutJson(node, list.Name, target.ToString(), null, before, after);

    /// <summary>Puts a node in a list with a value of its own, or replaces its value if the list already contains it.</summary>
    public void Put<T>(Uuid node, Refs<T> list, Uuid target, T value) => PutJson(node, list.Name, target.ToString(), Wire.Json(value), null, null);

    /// <summary>Removes the element with this key from a map.</summary>
    public void Remove<T>(Uuid node, Map<T> map, string key) => RemoveKey(node, map.Name, key);

    /// <summary>Removes a node from a list.</summary>
    public void Remove(Uuid node, Refs list, Uuid target) => RemoveKey(node, list.Name, target.ToString());

    /// <summary>Removes a node from a list.</summary>
    public void Remove<T>(Uuid node, Refs<T> list, Uuid target) => RemoveKey(node, list.Name, target.ToString());

    /// <summary>Deletes a node and everything under it (N4).</summary>
    public void Delete(Uuid node) => Add("delete", w => w.WriteString("node", node.ToString()));

    /// <summary>Refuses the commit unless the property holds what the user saw: for a secret, only whether there is one.</summary>
    public void Expect<T>(Uuid node, Property<T> property, T? seen) => ExpectJson(node, property.Name, null, seen is null ? null : Wire.Json(seen));

    /// <summary>Refuses the commit unless the reference refers to the node that the user saw.</summary>
    /// <param name="seen">Null: to none.</param>
    public void Expect(Uuid node, Ref reference, Uuid? seen) => ExpectJson(node, reference.Name, null, seen is { IsEmpty: false } id ? Wire.Json(id.ToString()) : null);

    /// <summary>Refuses the commit unless the element with this key holds what the user saw.</summary>
    /// <param name="seen">Null: there was no such element.</param>
    public void Expect<T>(Uuid node, Map<T> map, string key, T? seen) => ExpectJson(node, map.Name, key, seen is null ? null : Wire.Json(seen));

    /// <summary>Refuses the commit unless the list contains the node, or does not, as the user saw. The order is not compared.</summary>
    public void Expect(Uuid node, Refs list, Uuid target, bool named) => ExpectJson(node, list.Name, target.ToString(), named ? "true" : "false");

    /// <summary>Refuses the commit unless the list holds for the node what the user saw.</summary>
    /// <param name="seen">Null: the list did not contain the node.</param>
    public void Expect<T>(Uuid node, Refs<T> list, Uuid target, T? seen) => ExpectJson(node, list.Name, target.ToString(), seen is null ? null : Wire.Json(seen));

    /// <summary>Refuses the commit unless the property holds no value and no element.</summary>
    public void ExpectNothing(Uuid node, Property property) => ExpectNothing(node, property.Name);

    // ---- the same with names and JSON (W9): the server refuses a name that its modules do not declare, and a value that does not fit ----

    /// <inheritdoc cref="Create(NodeType, Uuid, Action{Values}?, Uuid?)"/>
    /// <param name="values">A values object: a member for each property, by its name, that holds the property's JSON. Null for a member: the property holds nothing.</param>
    /// <exception cref="ArgumentException">It is not JSON.</exception>
    public Uuid Create(string type, Uuid parent, string? values = null, Uuid? id = null)
    {
        var node = id ?? Uuid.NewRandom();
        CreateJson(type, parent, Checked(values), node);
        return node;
    }

    /// <param name="json">The value, or for a <see cref="Ref"/>, the id of the node that it refers to. Null: it holds nothing any more.</param>
    /// <exception cref="ArgumentException">It is not JSON.</exception>
    public void Set(Uuid node, string property, string? json) => SetJson(node, property, Checked(json));

    /// <param name="key">The key of an element of a map, or the id of the node that an element of a list refers to.</param>
    /// <param name="json">The value of the element. Null for a <see cref="Refs"/>, which puts the node at the end, or directly before or after another one.</param>
    /// <exception cref="ArgumentException">It is not JSON.</exception>
    public void Put(Uuid node, string property, string key, string? json, Uuid? before = null, Uuid? after = null) => PutJson(node, property, key, Checked(json), before, after);

    /// <summary>Removes an element of the property with this name.</summary>
    /// <param name="key">The key of an element of a map, or the id of the node that an element of a list refers to.</param>
    public void Remove(Uuid node, string property, string key) => RemoveKey(node, property, key);

    /// <param name="key">The key of an element. Null: for a property that holds one value.</param>
    /// <param name="json">What the user saw, as the JSON that the copy holds. For an element of a <see cref="Refs"/>: <c>true</c> if the list contains the node, <c>false</c> if not. Null: nothing.</param>
    /// <exception cref="ArgumentException">It is not JSON.</exception>
    public void Expect(Uuid node, string property, string? key, string? json) => ExpectJson(node, property, key, Checked(json));

    /// <inheritdoc cref="ExpectNothing(Uuid, Property)"/>
    public void ExpectNothing(Uuid node, string property) => Add("expect_nothing", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property);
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

    private static string? Checked(string? json) => json is null ? null : Wire.Checked(json);

    private void CreateJson(string type, Uuid parent, string? values, Uuid node) => Add("create", w =>
    {
        w.WriteString("type", type);
        w.WriteString("parent", parent.ToString());
        w.WriteString("node", node.ToString());
        if (values is not null)
        {
            w.WritePropertyName("values");
            w.WriteRawValue(values, skipInputValidation: true);
        }
    });

    private void SetJson(Uuid node, string property, string? json) => Add("set", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property);
        WriteValue(w, json);
    });

    private void PutJson(Uuid node, string property, string key, string? json, Uuid? before, Uuid? after) => Add("put", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property);
        w.WriteString("key", key);
        if (json is not null)
            WriteValue(w, json);
        if (before is { } b)
            w.WriteString("before", b.ToString());
        if (after is { } a)
            w.WriteString("after", a.ToString());
    });

    private void RemoveKey(Uuid node, string property, string key) => Add("remove", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property);
        w.WriteString("key", key);
    });

    private void ExpectJson(Uuid node, string property, string? key, string? json) => Add("expect", w =>
    {
        w.WriteString("node", node.ToString());
        w.WriteString("property", property);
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
