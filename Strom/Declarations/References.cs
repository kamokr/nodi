namespace Strom;

/// <summary>A reference to one node.</summary>
public sealed record Ref : Property, IReference
{
    private Targets _targets = new(null);
    private Func<Node, Uuid?>? _initial;

    /// <param name="name">It starts with the module's name and a dot.</param>
    public Ref(string name) : base(name) { }

    /// <summary>The types of the node it can refer to. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>The permission that a writer needs on each node it refers to. Null: seeing the node is enough. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

    /// <summary>The node cannot exist without the node it refers to: it exists only as long as that one does.</summary>
    public bool Essential { get; init; }

    /// <summary>What it refers to if nothing was ever written. Of this and <see cref="InitialFrom"/>, the one set last applies.</summary>
    public Uuid? Initial { get; init { field = value; _initial = _ => value; } }

    /// <summary>The same, computed from the node. If it throws, there is none.</summary>
    public Func<Node, Uuid?>? InitialFrom { get; init { field = value; _initial = value; } }

    internal override bool HasElements => false;
    internal override bool HasInitial => _initial is not null;
    internal override Held? InitialOf(Node node) => _initial?.Invoke(node) is { IsEmpty: false } target ? new Held(target) : null;
    internal override Key KeyOf(string? key) => default;
    internal override Held HeldOf(string? json) => new Held(json).TryRead<Uuid>(out var target) ? new Held(target) : Held.Nothing;
    internal override Held ReadStrictly(string json) => StromJson.TryRead<Uuid>(json, StromJson.Strict, out var target) ? target.IsEmpty ? Held.Nothing : new Held(target) : throw new Refused(Refusals.NoValue(this));
    internal override Held? SeenStrictly(string json) => ReadStrictly(json) is { IsNothing: false } held ? held : null;
    internal override IEnumerable<string> Problems() => !Essential ? [] : Memory ? ["what is essential is stored, and Memory is not"] : To is null ? ["what is essential says which types it can refer to"] : [];
    Targets IReference.Targets => _targets;
}

/// <summary>References to nodes in an order, each node once.</summary>
public sealed record Refs : Property, IReference
{
    private Targets _targets = new(null);

    /// <param name="name">It starts with the module's name and a dot.</param>
    public Refs(string name) : base(name) { }

    /// <summary>The types of the nodes it can refer to. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>The permission that a writer needs on each node it refers to. Null: seeing the node is enough. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

    /// <summary>The largest number of nodes that it refers to.</summary>
    public int MaxCount { get; init; } = Bounds.Count;

    internal override bool HasElements => true;
    internal override Key KeyOf(string? key) => Uuid.TryParse(key, out var id) ? id : default;
    internal override Held HeldOf(string? json) => new(json ?? "\"\"");
    private protected override IEnumerable<Limit> DeclareLimits() => [.. base.DeclareLimits(), Limit.OfCount(this, MaxCount)];
    Targets IReference.Targets => _targets;
}

/// <summary>References to nodes, each node once, and each with a value of its own, such as a position.</summary>
public sealed record Refs<T> : Valued<T>, IReference
{
    private Targets _targets = new(null);

    /// <param name="name">It starts with the module's name and a dot.</param>
    public Refs(string name) : base(name) { }

    /// <summary>The types of the nodes it can refer to. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>The permission that a writer needs on each node it refers to. Null: seeing the node is enough. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

    /// <summary>The largest number of nodes that it refers to.</summary>
    public int MaxCount { get; init; } = Bounds.Count;

    internal override bool HasElements => true;
    internal override Key KeyOf(string? key) => Uuid.TryParse(key, out var id) ? id : default;
    private protected override IEnumerable<T> ValuesOf(Holder holder) => holder.Get(this).Values;
    private protected override IEnumerable<Limit> DeclareLimits() => [.. base.DeclareLimits(), Limit.OfCount(this, MaxCount)];
    Targets IReference.Targets => _targets;
}
