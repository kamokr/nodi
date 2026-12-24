using System.Collections.Immutable;

namespace Nodi;

/// <summary>The names of the facts that nodes have besides the properties of their types.</summary>
internal static class EveryNode
{
    public const string Type = "Nodi.Type", Parent = "Nodi.Parent";

    /// <summary>Only in the messages of an account's followers: an element for each permission that the account holds on the node.</summary>
    public const string May = "Nodi.May";

    public static readonly IReadOnlyList<string> Names = [Type, Parent, May];
}

/// <summary>The facts of one node. They never change: a write creates new ones.</summary>
internal sealed class NodeFacts
{
    public static readonly NodeFacts None = new([], []);

    private static readonly ImmutableSortedDictionary<Key, Held> NoElements = ImmutableSortedDictionary<Key, Held>.Empty;

    private readonly string[] _names;    // in ordinal order
    private readonly object[] _slots;    // what a property holds (Held), or its elements by key

    private NodeFacts(string[] names, object[] slots)
    {
        (_names, _slots) = (names, slots);
        (TypeJson, Parent) = (this[EveryNode.Type]?.Json, this[EveryNode.Parent]?.Target ?? default);
    }

    // what every step up the tree asks

    /// <summary>The name of the type, in quotes.</summary>
    public string? TypeJson { get; }

    /// <summary>Empty for the root.</summary>
    public Uuid Parent { get; }

    public bool IsEmpty => _names.Length == 0;

    public Held? this[string property, Key key = default] => Slot(property) switch
    {
        Held held when key.IsNone => held,
        ImmutableSortedDictionary<Key, Held> elements => elements.GetValueOrDefault(key),
        _ => null,
    };

    public ImmutableSortedDictionary<Key, Held> Elements(string property) => Slot(property) as ImmutableSortedDictionary<Key, Held> ?? NoElements;

    /// <summary>What the cells of a property hold.</summary>
    public IEnumerable<Held> Of(Property property) => property.HasElements ? Elements(property.Name).Values : this[property.Name] is { } held ? [held] : [];

    public IEnumerable<(string Property, Key Key, Held Held)> All
        => _names.SelectMany((name, i) => _slots[i] is Held held ? [(name, default, held)] : ((ImmutableSortedDictionary<Key, Held>)_slots[i]).Select(e => (name, e.Key, e.Value)));

    /// <param name="held">Null: as if nothing had ever been written there.</param>
    public NodeFacts With(string property, Key key, Held? held)
    {
        object? slot = held;
        if (!key.IsNone)
        {
            var elements = held is null ? Elements(property).Remove(key) : Elements(property).SetItem(key, held);
            slot = elements.IsEmpty ? null : elements;
        }
        var at = Array.BinarySearch(_names, property, StringComparer.Ordinal);
        if (at >= 0 && slot is not null)
        {
            var slots = _slots.AsSpan().ToArray();
            slots[at] = slot;
            return new(_names, slots);
        }
        if (at >= 0)
            return _names.Length == 1 ? None : new([.. _names[..at], .. _names[(at + 1)..]], [.. _slots[..at], .. _slots[(at + 1)..]]);
        return slot is null ? this : new([.. _names[..~at], property, .. _names[~at..]], [.. _slots[..~at], slot, .. _slots[~at..]]);
    }

    private object? Slot(string property) => Array.BinarySearch(_names, property, StringComparer.Ordinal) is >= 0 and var at ? _slots[at] : null;
}
