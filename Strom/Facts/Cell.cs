namespace Strom;

/// <summary>What an element is found by: the key in a map, or the node that a list refers to. Also what nodes are looked up by: a value as JSON, or a node.</summary>
internal readonly struct Key : IEquatable<Key>, IComparable<Key>
{
    private Key(string? text, Uuid node) => (Text, Node) = (text, node);

    public string? Text { get; }
    public Uuid Node { get; }
    public bool IsNone => Text is null && Node.IsEmpty;

    public static implicit operator Key(string text) => new(text, default);
    public static implicit operator Key(Uuid node) => new(null, node);

    public bool Equals(Key other) => Node == other.Node && Text == other.Text;
    public override bool Equals(object? obj) => obj is Key other && Equals(other);
    public override int GetHashCode() => Text?.GetHashCode() ?? Node.GetHashCode();
    public int CompareTo(Key other) => Text is null && other.Text is null ? Node.CompareTo(other.Node) : string.CompareOrdinal(Text, other.Text);
    public override string ToString() => Text ?? Node.ToString();
}

internal enum CellKind : byte
{
    /// <summary>What a property of a node holds, or one element of it.</summary>
    Fact,

    /// <summary>All elements of a property of a node.</summary>
    Elements,

    /// <summary>The nodes that hold a value, a key or a reference.</summary>
    Having,

    /// <summary>Whether a node exists.</summary>
    Existence,

    /// <summary>What the reader may do on a node (V5).</summary>
    May,
}

/// <summary>A question that a world answers, and whose answer a commit can change. Facts are cells, and the other kinds are derived from them.</summary>
internal readonly record struct Cell(CellKind Kind, Uuid Node, string Property, Key Key)
{
    public static Cell Fact(Uuid node, string property, Key key = default) => new(CellKind.Fact, node, property, key);
    public static Cell Elements(Uuid node, string property) => new(CellKind.Elements, node, property, default);
    public static Cell Having(string property, Key value) => new(CellKind.Having, default, property, value);
    public static Cell Existence(Uuid node) => new(CellKind.Existence, node, "", default);
    public static Cell May(Uuid node) => new(CellKind.May, node, "", default);

    public bool Equals(Cell other) => Kind == other.Kind && Node == other.Node && Key.Equals(other.Key) && Property == other.Property;
    public override int GetHashCode() => HashCode.Combine(Kind, Node, Property, Key);
}

/// <summary>What is written to a cell. Null: the cell is removed, as if nothing had ever been written there.</summary>
internal readonly record struct Write(Cell Cell, Held? Held)
{
    /// <summary>A fact that was stored or sent. What no declaration covers stays as it is.</summary>
    public static Write Of(Fact fact, Schema schema)
    {
        var (id, name, key, json) = fact;
        if (schema.FindProperty(name) is { } property)
            return new(Cell.Fact(id, property.Name, property.KeyOf(key)), property.HeldOf(json));
        if (name == EveryNode.Parent)
            return new(Cell.Fact(id, EveryNode.Parent), new Held(json).TryRead<Uuid>(out var parent) ? new Held(parent) : Held.Nothing);
        return new(Cell.Fact(id, string.Intern(name), key is null ? default(Key) : key), json is null ? Held.Nothing : new Held(json));
    }

    /// <summary>A stored fact. A value counts as the JSON serialized from what it deserializes to now (W8).</summary>
    public static Write Kept(Fact fact, Schema schema)
    {
        var write = Of(fact, schema);
        return write.Held is { } held && schema.FindProperty(fact.Property) is { } property ? write with { Held = property.AsWrittenNow(held) } : write;
    }

    public Fact ToFact() => new(Cell.Node, Cell.Property, Cell.Key.IsNone ? null : Cell.Key.ToString(), Held?.ToJson());
}
