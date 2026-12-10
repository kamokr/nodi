using System.Collections;
using System.Collections.Immutable;

namespace Strom;

/// <summary>
/// An immutable set of nodes. They are in the order of their ids, so that the order of the nodes that a reader sees reveals
/// nothing about the others.
/// </summary>
internal sealed class Ids : IReadOnlyCollection<Uuid>
{
    private const int Few = 16;   // most sets have one or two, for which an array is smaller and faster

    public static readonly Ids None = new([], null);

    private readonly Uuid[] _few;
    private readonly ImmutableSortedSet<Uuid>? _many;

    private Ids(Uuid[] few, ImmutableSortedSet<Uuid>? many) => (_few, _many) = (few, many);

    public int Count => _many?.Count ?? _few.Length;

    public bool Contains(Uuid id) => _many?.Contains(id) ?? Array.BinarySearch(_few, id) >= 0;

    public Ids Add(Uuid id)
    {
        if (Contains(id))
            return this;
        if (_many is not null)
            return new([], _many.Add(id));
        if (_few.Length == Few)
            return new([], [.. _few, id]);
        var at = ~Array.BinarySearch(_few, id);
        return new([.. _few.AsSpan(0, at), id, .. _few.AsSpan(at)], null);
    }

    public Ids Remove(Uuid id)
    {
        if (!Contains(id))
            return this;
        if (Count == 1)
            return None;
        if (_many is null)
            return new([.. _few.Where(i => i != id)], null);
        return _many.Count > Few / 2 + 1 ? new([], _many.Remove(id)) : new([.. _many.Where(i => i != id)], null);
    }

    public IEnumerator<Uuid> GetEnumerator() => (_many ?? (IEnumerable<Uuid>)_few).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
