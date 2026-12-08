namespace Strom;

/// <summary>A reference to one node.</summary>
public sealed record Ref : Property, IReference
{
    private Targets _targets = new(null);
    private Func<Node, Uuid?>? _initial;

    public Ref(string name) : base(name) { }

    /// <summary>The types of the node it may name. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>What whoever names a node needs on it. Null: to see it. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

    /// <summary>The node is nothing without the one it names: it exists only as long as that one does.</summary>
    public bool Essential { get; init; }

    /// <summary>What it names if nothing was ever written. Of this and <see cref="InitialFrom"/>, the one that is set last counts.</summary>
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
    internal override IEnumerable<string> Problems() => !Essential ? [] : Memory ? ["what is essential is kept, and Memory is not"] : To is null ? ["what is essential says what it may be"] : [];
    Targets IReference.Targets => _targets;
}

/// <summary>References to nodes in an order, each node once.</summary>
public sealed record Refs : Property, IReference
{
    private Targets _targets = new(null);

    public Refs(string name) : base(name) { }

    /// <summary>The types of the nodes it may name. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>What whoever names a node needs on it. Null: to see it. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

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

    public Refs(string name) : base(name) { }

    /// <summary>The types of the nodes it may name. Null: any.</summary>
    public Func<NodeType[]>? To { get; init { field = value; _targets = new(value); } }

    /// <summary>What whoever names a node needs on it. Null: to see it. For an argument: the action's permission.</summary>
    public Permission? Needs { get; init; }

    public int MaxCount { get; init; } = Bounds.Count;

    internal override bool HasElements => true;
    internal override Key KeyOf(string? key) => Uuid.TryParse(key, out var id) ? id : default;
    private protected override IEnumerable<T> ValuesOf(Holder holder) => holder.Get(this).Values;
    private protected override IEnumerable<Limit> DeclareLimits() => [.. base.DeclareLimits(), Limit.OfCount(this, MaxCount)];
    Targets IReference.Targets => _targets;
}
