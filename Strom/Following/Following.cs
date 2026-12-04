namespace Strom;

/// <summary>What is followed: nodes with what is under them.</summary>
/// <param name="tops">They need not be there. They are sent when they are.</param>
public sealed class Following(params Uuid[] tops)
{
    private readonly HashSet<Uuid> _tops = [.. tops];
    private HashSet<string>? _properties;

    public IReadOnlyCollection<Uuid> Tops => _tops;

    /// <summary>The number of levels under each of them. 0: none. By default all.</summary>
    public int Depth { get; init; } = Bounds.Depth;

    /// <summary>Only these, of all that nodes have. Null: everything.</summary>
    public IReadOnlyList<Property>? Properties { get; init { field = value; _properties = value?.Select(p => p.Name).ToHashSet(); } }

    internal bool Has(Property property) => _properties?.Contains(property.Name) ?? true;

    /// <summary>Whether a node is among it, as it is in this world.</summary>
    internal bool Has(World world, Uuid id)
    {
        for (var level = 0; level <= Depth && !id.IsEmpty; level++)
        {
            if (_tops.Contains(id))
                return true;
            id = world.Find(id)?.Parent ?? default;
        }
        return false;
    }
}

/// <summary>The difference between what a follower was sent last and what there is now.</summary>
/// <param name="Sequence">The commit that the copy has reached with this.</param>
/// <param name="Gone">Nodes that are gone, each with all that is under it in the copy. They go before the facts come.</param>
/// <param name="Facts">New and different ones. Without JSON: the fact is gone. Of a secret, an account gets <c>true</c>, and what it may do on a node (V5) are elements of <c>Strom.May</c>.</param>
/// <param name="Signals">Those of the commits in between, in their order.</param>
/// <param name="SignalsLost">It was too far behind, and may have missed signals.</param>
public sealed record Change(long Sequence, IReadOnlyList<Uuid> Gone, IReadOnlyList<Fact> Facts, IReadOnlyList<SentSignal> Signals, bool SignalsLost)
{
    internal bool IsEmpty => Gone.Count + Facts.Count + Signals.Count == 0 && !SignalsLost;
}
