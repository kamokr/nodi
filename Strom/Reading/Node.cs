namespace Strom;

/// <summary>A node as the reader sees it. In a scope, it shows what the scope has written to it.</summary>
public sealed class Node : Holder, IEquatable<Node>
{
    private readonly Reader _reader;

    internal Node(Reader reader, Uuid id, Members members) => (_reader, Id, Members) = (reader, id, members);

    /// <summary>Its id.</summary>
    public Uuid Id { get; }
    /// <summary>Its type.</summary>
    public NodeType Type => Members.Type;

    /// <summary>Null for the root.</summary>
    public Node? Parent => _reader.Find(ParentId);

    /// <summary>In no particular order.</summary>
    public IEnumerable<Node> Children => _reader.Found(EveryNode.Parent, Id);

    /// <summary>The permissions that the reader holds on it, of those that do something on it or create something under it (V5).</summary>
    public IReadOnlyCollection<Permission> May => _reader.MayOn(this);

    internal Members Members { get; }
    internal Reader Reader => _reader;
    internal Uuid ParentId => _reader.World.Find(Id)?.Parent ?? default;

    /// <summary>What it holds in a property that its type no longer declares. For initial values.</summary>
    public T? Old<T>(string name) => _reader.Old(this, name) is { } held && held.TryRead<T>(out var value) ? value : default;

    /// <summary>Everything that a copy holds of it, as change messages carry it: its type, its parent, what a reading account may do on it (V5), and everything that the reader may read of it.</summary>
    public IReadOnlyList<Fact> Facts() => [.. Writes(withMay: true).Select(w => w.ToFact())];

    /// <param name="withMay">Including what a reading account may do on it.</param>
    internal IEnumerable<Write> Writes(bool withMay)
    {
        var facts = _reader.World.Find(Id)!;
        yield return new(Cell.Fact(Id, EveryNode.Type), facts[EveryNode.Type]);
        if (facts[EveryNode.Parent] is { } parent)
            yield return new(Cell.Fact(Id, EveryNode.Parent), parent);
        foreach (var permission in withMay && _reader.Access is not null ? May : [])
            yield return new(Cell.Fact(Id, EveryNode.May, permission.Name), Held.True);
        foreach (var property in Members.Properties)
        {
            foreach (var (key, held) in property.HasElements ? _reader.ElementsOf(this, property) : [])
                yield return new(Cell.Fact(Id, property.Name, key), held);
            if (!property.HasElements && _reader.HeldIn(this, property) is { } value)
                yield return new(Cell.Fact(Id, property.Name), value);
        }
    }

    // ---- other nodes: read by the same reader as this node ----

    /// <summary>Another node, read by the same reader as this one.</summary>
    /// <returns>Null if the node is not there for the reader.</returns>
    public Node? Find(Uuid id) => _reader.Find(id);
    /// <summary>The nodes of the type, read by the same reader as this one.</summary>
    public IEnumerable<Node> OfType(NodeType type) => _reader.OfType(type);
    /// <summary>The nodes that hold exactly this value, read by the same reader as this one.</summary>
    public IEnumerable<Node> Where<T>(Property<T> property, T? value) => _reader.Where(property, value);
    /// <summary>The nodes that have an element with this key, read by the same reader as this one.</summary>
    public IEnumerable<Node> Where<T>(Map<T> map, string key) => _reader.Where(map, key);
    /// <summary>The nodes that refer to the target, read by the same reader as this one.</summary>
    public IEnumerable<Node> Where(Ref reference, Uuid target) => _reader.Where(reference, target);
    /// <summary>The nodes that refer to the target, read by the same reader as this one.</summary>
    public IEnumerable<Node> Where(Refs list, Uuid target) => _reader.Where(list, target);
    /// <summary>The nodes that refer to the target, read by the same reader as this one.</summary>
    public IEnumerable<Node> Where<T>(Refs<T> list, Uuid target) => _reader.Where(list, target);

    internal override Held? HeldIn(Property property) => _reader.HeldIn(this, property);
    internal override IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Property property) => _reader.ElementsOf(this, property);
    private protected override Node? Named(Uuid id) => _reader.Find(id);

    // ---- one node is the same, whoever reads it ----

    /// <summary>Whether it is the same node, whoever reads it.</summary>
    public bool Equals(Node? other) => other?.Id == Id;
    /// <summary>Whether it is the same node, whoever reads it.</summary>
    public override bool Equals(object? obj) => Equals(obj as Node);
    /// <inheritdoc/>
    public override int GetHashCode() => Id.GetHashCode();
    /// <summary>Whether the two are the same node, whoever reads them.</summary>
    public static bool operator ==(Node? left, Node? right) => left?.Id == right?.Id;
    /// <summary>Whether the two are different nodes.</summary>
    public static bool operator !=(Node? left, Node? right) => !(left == right);
    /// <summary>Its type's name and its id.</summary>
    public override string ToString() => $"{Type.Name} {Id}";
}
