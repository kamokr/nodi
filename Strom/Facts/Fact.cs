namespace Strom;

/// <summary>A fact as it is kept and sent: what one cell of a node holds.</summary>
/// <param name="Key">For an element: the key in a map, or the id of the node that a list names.</param>
/// <param name="Json">The value. Of a <see cref="Ref"/>: the id. Of an element of a <see cref="Refs"/>: its rank. Null: there is nothing.</param>
public sealed record Fact(Uuid Node, string Property, string? Key, string? Json);
