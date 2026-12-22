namespace Strom;

/// <summary>
/// Reads a world: all of it for the server, and an account's view for an account. What is not there for the reader is never
/// found, and nothing refers to it. Everything that is computed from a world reads it here, so that the kernel knows what it
/// was computed from.
/// </summary>
public abstract class Reader
{
    internal Reader(Schema schema) => Schema = schema;

    /// <summary>What the loaded modules declare. For a client's copy, it comes from the description that the server sent.</summary>
    public Schema Schema { get; }

    /// <summary>Of the world that is read.</summary>
    internal abstract Existence Existence { get; }

    internal World World => Existence.World;

    /// <summary>The number of the commit that it reads.</summary>
    public long Sequence => World.Sequence;

    /// <summary>What the reading account may do. Null: the server reads, and it may do everything.</summary>
    internal virtual Access? Access => null;

    /// <summary>Whether a node shows what the reading account may do on it (V5): not where the server reads, for which no such facts exist.</summary>
    internal virtual bool ShowsMay => Access is not null;

    /// <summary>Called with every cell that is read.</summary>
    internal virtual void Note(Cell cell) { }

    // ---- nodes ----

    /// <returns>Null if the node is not there for the reader.</returns>
    public Node? Find(Uuid id)
    {
        Note(Cell.Existence(id));
        return Contains(id) ? new Node(this, id, MembersOf(id)!) : null;
    }

    /// <exception cref="Refused"><see cref="Why.NotFound"/>: the node is not there for the reader.</exception>
    public Node Get(Uuid id) => Find(id) ?? throw new Refused(Refusals.NotFound(id));

    /// <summary>The nodes of the type that are there for the reader.</summary>
    public IEnumerable<Node> OfType(NodeType type) => Schema.Find(type) is { } members ? Found(EveryNode.Type, members.TypeJson) : [];

    /// <summary>The nodes that hold exactly this value, if the reader may read it there.</summary>
    public IEnumerable<Node> Where<T>(Property<T> property, T? value)
        => !ValueTypes.IsSimple(typeof(T)) ? throw new Refused(Refusals.NotLookedUp(property)) : value is null ? [] : Found(property.Name, property.Hold(value).Json!);

    /// <summary>The nodes that have an element with this key.</summary>
    public IEnumerable<Node> Where<T>(Map<T> map, string key) => Found(map.Name, key);

    /// <summary>The nodes that refer to this one.</summary>
    public IEnumerable<Node> Where(Ref reference, Uuid target) => Found(reference.Name, target);

    /// <inheritdoc cref="Where(Ref, Uuid)"/>
    public IEnumerable<Node> Where(Refs list, Uuid target) => Found(list.Name, target);

    /// <inheritdoc cref="Where(Ref, Uuid)"/>
    public IEnumerable<Node> Where<T>(Refs<T> list, Uuid target) => Found(list.Name, target);

    // ---- the same with names and JSON from outside the server (W9) ----

    /// <summary>The nodes of the type with this name.</summary>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: no loaded module declares it.</exception>
    public IEnumerable<Node> OfType(string type) => Schema.FindMembers(type) is { } members ? Found(EveryNode.Type, members.TypeJson) : throw new Refused(Refusals.NoType(type));

    /// <summary>The nodes that hold exactly this value, deserialized strictly as the declared type, if the reader may read it there. Null finds none.</summary>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: no loaded module declares the property, nodes cannot be looked up by what it holds, or it is not a valid value.</exception>
    public IEnumerable<Node> Where(string property, string? json)
    {
        var declared = Named(property);
        return !declared.IsLookedUpByValue ? throw new Refused(Refusals.NotLookedUp(declared)) : json is null ? [] : Found(declared.Name, declared.ReadStrictly(json).Json!);
    }

    /// <summary>The nodes whose map with this name has an element with this key.</summary>
    public IEnumerable<Node> WhereKey(string property, string key)
    {
        var declared = Named(property);
        return declared is IReference || !declared.HasElements ? throw new Refused(Refusals.NotLookedUp(declared)) : Found(declared.Name, key);
    }

    /// <summary>The nodes whose <see cref="Ref"/>, <see cref="Refs"/> or <see cref="Refs{T}"/> with this name refers to this node.</summary>
    public IEnumerable<Node> WhereNode(string property, Uuid node)
    {
        var declared = Named(property);
        return declared is IReference ? Found(declared.Name, node) : throw new Refused(Refusals.NotLookedUp(declared));
    }

    private Property Named(string property) => Schema.FindProperty(property) ?? throw new Refused(Refusals.NoProperty(null, "A node", property));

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

    // ---- what is there for the reader (N3, V1, V2) ----

    internal virtual bool Contains(Uuid id) => Existence.Of(id) && (Access is null || Access.Sees(this, id));

    /// <summary>V4, and who holds the server's own permissions.</summary>
    internal bool Holds(Uuid id, Permission permission)
        => Access is null || (permission == Permission.Anyone ? Contains(id) : permission != Permission.Nobody && Access.On(World, id).Holds(permission.Name));

    /// <summary>V3: whether it reads the properties of a node that this permission reads.</summary>
    private bool MayRead(Uuid id, Permission read) => Holds(id, read) || (read != Permission.Nobody && Holds(id, Core.Audit));

    /// <summary>N5: whether a reference to a node is there.</summary>
    internal virtual bool IsThere(IReference reference, Uuid target)
    {
        Note(Cell.Existence(target));
        return Contains(target) && reference.Allows(MembersOf(target)!.Type);
    }

    // ---- what it holds (V3): everything that is read of a node comes through here ----

    /// <remarks>What may not be read is recorded too, because it is read when access changes.</remarks>
    internal Held? HeldIn(Node node, Property property, Key key = default)
    {
        if (node.Members.Find(property.Name) is not { } declared)
            return null;
        Note(Cell.Fact(node.Id, declared.Name, key));
        return MayRead(node.Id, declared.Read!) && Shown(declared, key, World.Find(node.Id)?[declared.Name, key]) is { } shown && Reads(property, declared, shown) ? shown : null;
    }

    internal IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Node node, Property property)
    {
        if (node.Members.Find(property.Name) is not { } declared)
            yield break;
        Note(Cell.Elements(node.Id, declared.Name));
        if (!MayRead(node.Id, declared.Read!))
            yield break;
        foreach (var (key, held) in (World.Find(node.Id) ?? NodeFacts.None).Elements(declared.Name))
        {
            if (Shown(declared, key, held) is { } shown && Reads(property, declared, shown))
                yield return new(key, shown);
        }
    }

    /// <summary>Whether the declaration that is read with can hold what the loaded one shows. An application may have another declaration than the server.</summary>
    private static bool Reads(Property property, Property declared, Held shown) => ReferenceEquals(property, declared) || (property.IsLike(declared) && property.CanHold(shown));

    /// <summary>What a cell shows to a reader that may read it: nothing that its type cannot hold, no reference to what is not there for the reader, and of a secret, accounts learn only that it is set.</summary>
    internal virtual Held? Shown(Property declared, Key key, Held? held)
        => held is null or { IsNothing: true } || !declared.CanHold(held) || (declared is IReference reference && !IsThere(reference, key.IsNone ? held.Target : key.Node)) ? null
            : held.IsSecret && Access is not null ? Held.Withheld
            : held;

    /// <summary>Only what no declaration covers, and only for the server: no declaration says who may read it.</summary>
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
/// <param name="reads">Receives every cell that is read.</param>
internal sealed class WorldReader(Schema schema, Existence existence, Access? access = null, ICollection<Cell>? reads = null) : Reader(schema)
{
    public WorldReader(Schema schema, World world, Access? access = null, ICollection<Cell>? reads = null) : this(schema, new Existence(schema, world), access, reads) { }

    internal override Existence Existence => existence;
    internal override Access? Access => access;
    internal override void Note(Cell cell) => reads?.Add(cell);
}
