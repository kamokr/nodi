namespace Strom;

/// <summary>
/// What a node can hold, or an action take or answer, or a signal tell. Types share properties, each with settings of its own
/// if it wants: <c>Core.Name with { Initial = "Camera" }</c>. The shapes are <see cref="Property{T}"/>, <see cref="Map{T}"/>,
/// <see cref="Ref"/>, <see cref="Refs"/> and <see cref="Refs{T}"/>.
/// </summary>
public abstract record Property
{
    private Declared? _declared;

    private protected Property(string name) => Name = name;

    public string Name { get; }
    public string DisplayName { get => field ?? Names.Display(Name); init; }

    /// <summary>The permission that reads it. Null: the type's <see cref="NodeType.Read"/>.</summary>
    public Permission? Read { get; init; }

    /// <summary>The permission that writes it. Null: the type's <see cref="NodeType.Manage"/>.</summary>
    public Permission? Write { get; init; }

    /// <summary>What it holds is gone after a restart.</summary>
    public bool Memory { get; init; }

    /// <summary>It holds something.</summary>
    public bool Required { get; init; }

    public sealed override string ToString() => Name;

    // ---- for the kernel ----

    /// <summary>It has a cell for each element.</summary>
    internal abstract bool HasElements { get; }

    internal virtual bool HasInitial => false;

    /// <summary>Null: there is none. What a formula throws is for the caller.</summary>
    internal virtual Held? InitialOf(Node node) => null;

    /// <summary>Rules about what it holds. They are evaluated for a node like any rule, and for arguments, results and payloads too.</summary>
    internal IReadOnlyList<Limit> Limits
    {
        get
        {
            if (_declared is { } known && ReferenceEquals(known.Of, this))   // `with` copies this field too
                return known.Limits;
            _declared = new Declared(this, [.. DeclareLimits()]);
            return _declared.Limits;
        }
    }

    private protected virtual IEnumerable<Limit> DeclareLimits()
        => Required ? [new Limit("Strom.Required", $"{Name} is needed.", h => h.Has(this) ? 0 : 1)] : [];

    /// <summary>What is wrong with its settings themselves (M3).</summary>
    internal virtual IEnumerable<string> Problems() => [];

    /// <summary>Whether its type can hold what is there. What it cannot hold any more reads as if there were nothing.</summary>
    internal virtual bool CanHold(Held held) => true;

    /// <summary>From the text in which it is kept and sent.</summary>
    internal abstract Key KeyOf(string? key);

    /// <summary>From the JSON in which it is kept and sent.</summary>
    internal abstract Held HeldOf(string? json);

    /// <summary>W9: the JSON of a value from outside the server, read strictly as the declared type and written again. Of a <see cref="Ref"/>: the id of a node.</summary>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: it is no such value, or the property holds none of its own.</exception>
    internal virtual Held ReadStrictly(string json) => throw new Refused(Refusals.NoValue(this));

    /// <summary>The same, for what a person saw: of a secret, only that there is one. Null: nothing.</summary>
    internal virtual Held? SeenStrictly(string json) => throw new Refused(Refusals.NoValue(this));

    /// <summary>Whether nodes can be looked up by the value that it holds.</summary>
    internal virtual bool IsLookedUpByValue => false;

    /// <summary>W8: what was kept, as it counts now.</summary>
    internal virtual Held AsWrittenNow(Held held) => held;

    private sealed record Declared(Property Of, IReadOnlyList<Limit> Limits);
}

/// <summary>A rule about what one property holds.</summary>
/// <param name="Text">A sentence that says what is wanted.</param>
/// <param name="Broken">How badly it is broken; 0 if it holds.</param>
internal sealed record Limit(string Name, string Text, Func<Holder, int> Broken)
{
    public static Limit OfCount(Property property, int max)
        => new("Strom.MaxCount", $"{property} has at most {max} elements.", h => Math.Max(0, h.CountOf(property) - max));
}

/// <summary>A property that names nodes.</summary>
internal interface IReference
{
    Permission? Needs { get; }
    Targets Targets { get; }
    bool Allows(NodeType type) => Targets.Types?.Contains(type) ?? true;
}

/// <summary>The types of the nodes that a reference may name, once someone asks.</summary>
internal sealed class Targets(Func<NodeType[]>? to)
{
    /// <summary>Null: any.</summary>
    public IReadOnlySet<NodeType>? Types => to is null ? null : field ??= to().ToHashSet();
}
