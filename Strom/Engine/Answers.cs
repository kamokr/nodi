namespace Strom;

/// <summary>The answers that cells give to a reader.</summary>
internal static class Answers
{
    /// <summary>Whether two readers receive the same answer: one account at two moments, or the server.</summary>
    public static bool AreSame(Cell cell, Reader then, Reader now) => cell.Kind switch
    {
        CellKind.Fact => Held.AreSame(Fact(cell, then), Fact(cell, now)),
        CellKind.Elements => Elements(cell, then).SequenceEqual(Elements(cell, now), SameElement.Comparer),
        CellKind.Having => Found(cell, then).SequenceEqual(Found(cell, now)),
        CellKind.May => May(cell, then).SetEquals(May(cell, now)),
        _ => then.Contains(cell.Node) == now.Contains(cell.Node),
    };

    private static Held? Fact(Cell cell, Reader reader)
        => reader.Find(cell.Node) is { } node && node.Members.Find(cell.Property) is { } property ? reader.HeldIn(node, property, cell.Key) : null;

    private static IEnumerable<KeyValuePair<Key, Held>> Elements(Cell cell, Reader reader)
        => reader.Find(cell.Node) is { } node && node.Members.Find(cell.Property) is { } property ? reader.ElementsOf(node, property) : [];

    private static IEnumerable<Uuid> Found(Cell cell, Reader reader) => reader.Found(cell.Property, cell.Key).Select(n => n.Id);

    private static HashSet<string> May(Cell cell, Reader reader) => reader.Find(cell.Node) is { } node ? [.. node.May.Select(p => p.Name)] : [];

    private sealed class SameElement : IEqualityComparer<KeyValuePair<Key, Held>>
    {
        public static readonly SameElement Comparer = new();
        public bool Equals(KeyValuePair<Key, Held> one, KeyValuePair<Key, Held> other) => one.Key.Equals(other.Key) && Held.AreSame(one.Value, other.Value);
        public int GetHashCode(KeyValuePair<Key, Held> element) => element.Key.GetHashCode();
    }
}
