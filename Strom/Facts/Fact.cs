namespace Strom;

/// <summary>A fact as it is stored and sent: what one cell of a node holds.</summary>
/// <param name="Key">For an element: the key in a map, or the id of the node that a list refers to.</param>
/// <param name="Json">The value. For a <see cref="Ref"/>: the id. For an element of a <see cref="Refs"/>: its rank. Null: the cell holds nothing.</param>
public sealed record Fact(Uuid Node, string Property, string? Key, string? Json);
