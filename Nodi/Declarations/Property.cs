namespace Nodi;

/// <summary>
/// What a node can hold, what an action takes or returns, or what a signal carries. Types share properties, and each type can
/// give a property settings of its own: <c>Core.Name with { Initial = "Camera" }</c>. The shapes are <see cref="Property{T}"/>, <see cref="Map{T}"/>,
/// <see cref="Ref"/>, <see cref="Refs"/> and <see cref="Refs{T}"/>.
/// </summary>
public abstract record Property
{
    private Declared? _declared;

    private protected Property(string name) => Name = name;

    /// <summary>The name that identifies it. It starts with the module's name and a dot, and means the same in every type that has it (W2).</summary>
    public string Name { get; }
    /// <summary>The name that a client shows where it has no translation. By default, it is derived from the name.</summary>
    public string DisplayName { get => field ?? Names.Display(Name); init; }

    /// <summary>The permission that reads it. Null: the type's <see cref="NodeType.Read"/>.</summary>
    public Permission? Read { get; init; }

    /// <summary>The permission that writes it. Null: the type's <see cref="NodeType.Manage"/>.</summary>
    public Permission? Write { get; init; }

    /// <summary>What it holds is not stored.</summary>
    public bool Memory { get; init; }

    /// <summary>It is not empty: it holds something other than an empty string, secret or array, or at least one element.</summary>
    public bool Required { get; init; }

    /// <summary>Its name.</summary>
    public sealed override string ToString() => Name;

    // ---- for the kernel ----

    /// <summary>It has a cell for each element.</summary>
    internal abstract bool HasElements { get; }

    /// <summary>The type of its values. Null: it holds only references.</summary>
    internal virtual Type? ValueType => null;

    /// <summary>Whether its values name files (Files' B2).</summary>
    internal bool HoldsFiles => ValueType == typeof(FileRef);

    /// <summary>Whether it holds values, references or both, as another declaration of the same name does. Only then can it read what the cells of the other one hold.</summary>
    internal bool IsLike(Property other) => this is IReference == other is IReference && ValueType is null == other.ValueType is null;

    internal virtual bool HasInitial => false;

    /// <summary>Null: there is none. An exception that a formula throws is left to the caller.</summary>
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
        => Required ? [new Limit("Nodi.Required", true, $"{Name} is needed.", h => IsEmptyIn(h) ? 1 : 0)] : [];

    /// <summary>Whether it is empty in what holds it, as <see cref="Required"/> means it: it holds nothing, or no elements.</summary>
    private protected virtual bool IsEmptyIn(Holder holder) => !holder.Has(this);

    /// <summary>What is wrong with its settings themselves (M3).</summary>
    internal virtual IEnumerable<string> Problems() => [];

    /// <summary>Whether its type can hold the value that is there. A value that it can no longer hold reads as nothing.</summary>
    internal virtual bool CanHold(Held held) => true;

    /// <summary>From the text in which it is stored and sent.</summary>
    internal abstract Key KeyOf(string? key);

    /// <summary>From the JSON in which it is stored and sent.</summary>
    internal abstract Held HeldOf(string? json);

    /// <summary>W9: the JSON of a value from outside the server, deserialized strictly as the declared type and serialized again. For a <see cref="Ref"/>: the id of a node.</summary>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: it is not such a value, or the property holds no value of its own.</exception>
    internal virtual Held ReadStrictly(string json) => throw new Refused(Refusals.NoValue(this));

    /// <summary>The same, for what a person saw: for a secret, only that there is one. Null: nothing.</summary>
    internal virtual Held? SeenStrictly(string json) => throw new Refused(Refusals.NoValue(this));

    /// <summary>Whether nodes can be looked up by the value that it holds.</summary>
    internal virtual bool IsLookedUpByValue => false;

    /// <summary>W8: a stored value, as it counts now.</summary>
    internal virtual Held AsWrittenNow(Held held) => held;

    private sealed record Declared(Property Of, IReadOnlyList<Limit> Limits);
}

/// <summary>A rule about what one property holds.</summary>
/// <param name="Setting">What the declaration sets: a value, a length, a pattern and so on. Clients receive it in the description (T2).</param>
/// <param name="Text">A sentence that says what the rule requires.</param>
/// <param name="Broken">How badly it is broken; 0 if it holds.</param>
internal sealed record Limit(string Name, object Setting, string Text, Func<Holder, int> Broken)
{
    public static Limit OfCount(Property property, int max)
        => new("Nodi.MaxCount", max, $"{property} has at most {max} elements.", h => Math.Max(0, h.CountOf(property) - max));
}

/// <summary>A property that refers to nodes.</summary>
internal interface IReference
{
    Permission? Needs { get; }
    Targets Targets { get; }
    bool Allows(NodeType type) => Targets.Types?.Contains(type) ?? true;
}

/// <summary>The types of the nodes that a reference can refer to, computed when they are first needed.</summary>
internal sealed class Targets(Func<NodeType[]>? to)
{
    /// <summary>In the order in which the declaration lists them. Null: any.</summary>
    public IReadOnlyList<NodeType>? Types => to is null ? null : field ??= to();
}
