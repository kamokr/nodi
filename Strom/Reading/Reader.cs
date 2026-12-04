namespace Strom;

/// <summary>
/// Reads a world: all of it for the server, and an account's view for an account. What is not there for whoever reads is
/// neither found nor named by anything. Everything that is computed from a world reads it here, so the kernel knows what it
/// was computed from.
/// </summary>
public abstract class Reader
{
    internal Reader(Schema schema) => Schema = schema;

    internal Schema Schema { get; }

    /// <summary>Of the world that is read.</summary>
    internal abstract Existence Existence { get; }

    internal World World => Existence.World;

    /// <summary>What the account that reads may do. Null: the server reads, which may do everything.</summary>
    internal virtual Access? Access => null;

    /// <summary>Told of every cell that is read.</summary>
    internal virtual void Note(Cell cell) { }

    // ---- nodes ----

    /// <returns>Null if the node is not there for whoever reads.</returns>
    public Node? Find(Uuid id)
    {
        Note(Cell.Existence(id));
        return Contains(id) ? new Node(this, id, MembersOf(id)!) : null;
    }

    /// <exception cref="Refused"><see cref="Why.NotFound"/>: the node is not there for whoever reads.</exception>
    public Node Get(Uuid id) => Find(id) ?? throw new Refused(Refusals.NotFound(id));

    public IEnumerable<Node> OfType(NodeType type) => Schema.Find(type) is { } members ? Found(EveryNode.Type, members.TypeJson) : [];

    /// <summary>The nodes that hold exactly this value, if whoever reads may read it there.</summary>
    public IEnumerable<Node> Where<T>(Property<T> property, T? value)
        => !ValueTypes.IsSimple(typeof(T)) ? throw new Refused(Refusals.NotLookedUp(property)) : value is null ? [] : Found(property.Name, property.Hold(value).Json!);

    /// <summary>The nodes that have an element with this key.</summary>
    public IEnumerable<Node> Where<T>(Map<T> map, string key) => Found(map.Name, key);

    /// <summary>The nodes that name this one.</summary>
    public IEnumerable<Node> Where(Ref reference, Uuid target) => Found(reference.Name, target);

    /// <inheritdoc cref="Where(Ref, Uuid)"/>
    public IEnumerable<Node> Where(Refs list, Uuid target) => Found(list.Name, target);

    /// <inheritdoc cref="Where(Ref, Uuid)"/>
    public IEnumerable<Node> Where<T>(Refs<T> list, Uuid target) => Found(list.Name, target);

    internal IEnumerable<Node> Found(string property, Key value)
    {
        if (value.IsNone)
            yield break;
        Note(Cell.Having(property, value));
        foreach (var id in World.Having(property, value))
        {
            if (Find(id) is { } node && (property is EveryNode.Type or EveryNode.Parent || Says(node)))
                yield return node;
        }

        bool Says(Node node) => node.Members.Find(property) is { } declared && HeldIn(node, declared, declared.HasElements ? value : default) is not null;
    }

    internal Members? MembersOf(Uuid id) => Schema.Find(World.Find(id));

    // ---- what is there for whoever reads (N3, V1, V2) ----

    internal virtual bool Contains(Uuid id) => Existence.Of(id) && (Access is null || Access.Sees(this, id));

    /// <summary>V4, and of the server's own permissions who holds them.</summary>
    internal bool Holds(Uuid id, Permission permission)
        => Access is null || (permission == Permission.Anyone ? Contains(id) : permission != Permission.Nobody && Access.On(World, id).Holds(permission.Name));

    /// <summary>N5: whether a reference to a node is there.</summary>
    internal virtual bool IsThere(IReference reference, Uuid target)
    {
        Note(Cell.Existence(target));
        return Contains(target) && reference.Allows(MembersOf(target)!.Type);
    }

    // ---- what it holds (V3): everything that is read of a node comes through here ----

    /// <remarks>What may not be read is noted too, as it is read when access changes.</remarks>
    internal Held? HeldIn(Node node, Property property, Key key = default)
    {
        if (node.Members.Find(property.Name) is not { } declared)
            return null;
        Note(Cell.Fact(node.Id, declared.Name, key));
        return Holds(node.Id, declared.Read!) ? Shown(declared, key, World.Find(node.Id)?[declared.Name, key]) : null;
    }

    internal IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Node node, Property property)
    {
        if (node.Members.Find(property.Name) is not { } declared)
            yield break;
        Note(Cell.Elements(node.Id, declared.Name));
        if (!Holds(node.Id, declared.Read!))
            yield break;
        foreach (var (key, held) in (World.Find(node.Id) ?? NodeFacts.None).Elements(declared.Name))
        {
            if (Shown(declared, key, held) is { } shown)
                yield return new(key, shown);
        }
    }

    /// <summary>What a cell says to whoever may read it: not what its type cannot hold, no reference to what is not there for them, and of a secret accounts learn only that it is set.</summary>
    internal Held? Shown(Property declared, Key key, Held? held)
        => held is null or { IsNothing: true } || !declared.CanHold(held) || (declared is IReference reference && !IsThere(reference, key.IsNone ? held.Target : key.Node)) ? null
            : held.IsSecret && Access is not null ? Held.Withheld
            : held;

    /// <summary>Only what no declaration speaks of, and only for the server: no one says who may read it.</summary>
    internal Held? Old(Node node, string name) => Access is null && node.Members.Find(name) is null ? World.Find(node.Id)?[name] : null;

    /// <summary>V5.</summary>
    internal virtual IReadOnlyCollection<Permission> MayOn(Node node)
    {
        Note(Cell.May(node.Id));
        if (Access is null)
            return node.Members.Here;
        var held = Access.On(World, node.Id);
        return [.. node.Members.Here.Where(p => held.Holds(p.Name))];
    }
}

/// <summary>Reads one world.</summary>
/// <param name="access">Null: for the server.</param>
/// <param name="reads">Gets every cell that is read.</param>
internal sealed class WorldReader(Schema schema, Existence existence, Access? access = null, ICollection<Cell>? reads = null) : Reader(schema)
{
    public WorldReader(Schema schema, World world, Access? access = null, ICollection<Cell>? reads = null) : this(schema, new Existence(schema, world), access, reads) { }

    internal override Existence Existence => existence;
    internal override Access? Access => access;
    internal override void Note(Cell cell) => reads?.Add(cell);
}
