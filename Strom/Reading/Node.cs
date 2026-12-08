namespace Strom;

/// <summary>A node as whoever reads sees it. Of a scope, it shows what the scope has written to it.</summary>
public sealed class Node : Holder, IEquatable<Node>
{
    private readonly Reader _reader;

    internal Node(Reader reader, Uuid id, Members members) => (_reader, Id, Members) = (reader, id, members);

    public Uuid Id { get; }
    public NodeType Type => Members.Type;

    /// <summary>Null for the root, and at the top of a client's copy.</summary>
    public Node? Parent => _reader.Find(ParentId);

    /// <summary>In no particular order.</summary>
    public IEnumerable<Node> Children => _reader.Found(EveryNode.Parent, Id);

    /// <summary>The permissions that whoever reads holds on it, of those that do something on it or create something under it (V5).</summary>
    public IReadOnlyCollection<Permission> May => _reader.MayOn(this);

    internal Members Members { get; }
    internal Reader Reader => _reader;
    internal Uuid ParentId => _reader.World.Find(Id)?.Parent ?? default;

    /// <summary>What it holds in a property that its type no longer declares. For initial values.</summary>
    public T? Old<T>(string name) => _reader.Old(this, name) is { } held && held.TryRead<T>(out var value) ? value : default;

    /// <summary>All that a copy holds of it, as change messages carry it: its type, its parent, what an account that reads may do on it (V5), and all that whoever reads may read of it.</summary>
    public IReadOnlyList<Fact> Facts() => [.. Writes(withMay: true, properties: null).Select(w => w.ToFact())];

    /// <param name="withMay">With what an account that reads may do on it.</param>
    /// <param name="properties">Only these. Null: all.</param>
    internal IEnumerable<Write> Writes(bool withMay, IReadOnlySet<string>? properties)
    {
        var facts = _reader.World.Find(Id)!;
        yield return new(Cell.Fact(Id, EveryNode.Type), facts[EveryNode.Type]);
        if (facts[EveryNode.Parent] is { } parent)
            yield return new(Cell.Fact(Id, EveryNode.Parent), parent);
        foreach (var permission in withMay && _reader.Access is not null ? May : [])
            yield return new(Cell.Fact(Id, EveryNode.May, permission.Name), Held.True);
        foreach (var property in Members.Properties.Where(p => properties?.Contains(p.Name) ?? true))
        {
            foreach (var (key, held) in property.HasElements ? _reader.ElementsOf(this, property) : [])
                yield return new(Cell.Fact(Id, property.Name, key), held);
            if (!property.HasElements && _reader.HeldIn(this, property) is { } value)
                yield return new(Cell.Fact(Id, property.Name), value);
        }
    }

    // ---- other nodes: the same as from whom the node was read ----

    public Node? Find(Uuid id) => _reader.Find(id);
    public IEnumerable<Node> OfType(NodeType type) => _reader.OfType(type);
    public IEnumerable<Node> Where<T>(Property<T> property, T? value) => _reader.Where(property, value);
    public IEnumerable<Node> Where<T>(Map<T> map, string key) => _reader.Where(map, key);
    public IEnumerable<Node> Where(Ref reference, Uuid target) => _reader.Where(reference, target);
    public IEnumerable<Node> Where(Refs list, Uuid target) => _reader.Where(list, target);
    public IEnumerable<Node> Where<T>(Refs<T> list, Uuid target) => _reader.Where(list, target);

    internal override Held? HeldIn(Property property) => _reader.HeldIn(this, property);
    internal override IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Property property) => _reader.ElementsOf(this, property);
    private protected override Node? Named(Uuid id) => _reader.Find(id);

    // ---- one node is the same, whoever reads it ----

    public bool Equals(Node? other) => other?.Id == Id;
    public override bool Equals(object? obj) => Equals(obj as Node);
    public override int GetHashCode() => Id.GetHashCode();
    public static bool operator ==(Node? left, Node? right) => left?.Id == right?.Id;
    public static bool operator !=(Node? left, Node? right) => !(left == right);
    public override string ToString() => $"{Type.Name} {Id}";
}
