using System.Text.Json;

namespace Strom.GuiConsole;

/// <summary>A node that a value refers to, as the console links to it.</summary>
/// <param name="Value">For an element of a <c>Refs&lt;T&gt;</c>: the text of its value.</param>
internal sealed record NodeLink(Uuid Id, string Label, string? Value = null);

/// <summary>A property of a node as the console shows it.</summary>
/// <param name="Readable">Whether the account reads it (V3). If not, the copy holds nothing of it, whatever the node holds.</param>
/// <param name="Text">What it holds, as text: one line for each element of a map. Empty: it holds nothing.</param>
/// <param name="Links">The nodes that a reference or a list refers to, in their order.</param>
internal sealed record PropertyRow(PropertyInfo Property, bool Readable, string Text, IReadOnlyList<NodeLink> Links);

/// <summary>A node as the details of the console show it: its properties, in the order of the description, and all its facts.</summary>
internal sealed record NodeDetails(Uuid Id, string Label, string TypeName, string TypeDisplayName, IReadOnlyList<PropertyRow> Properties, IReadOnlyList<Fact> Facts)
{
    /// <returns>Null: the copy does not have the node.</returns>
    public static NodeDetails? Of(Reader copy, Uuid id)
    {
        if (copy.Find(id) is not { } node)
            return null;
        var type = Description.Of(copy.Schema).FindType(node.Type.Name);
        var facts = FactsOf(node);
        var byProperty = facts.ToLookup(f => f.Property);
        var rows = type?.Properties.Select(p => RowOf(copy, node, p, [.. byProperty[p.Name]])).ToList() ?? [];
        return new NodeDetails(id, NodeTree.LabelOf(node), node.Type.Name, type?.DisplayName ?? node.Type.DisplayName, rows, facts);
    }

    /// <summary>The row of a property, from the node's facts of it.</summary>
    internal static PropertyRow RowOf(Reader copy, Node node, PropertyInfo property, IReadOnlyList<Fact> facts)
    {
        if (!Offers.Reads(node, property))
            return new PropertyRow(property, false, "", []);
        switch (property.Shape)
        {
            case Shape.Ref:
                var target = facts.FirstOrDefault(f => f.Key is null)?.Json is { } json ? LinkOf(copy, IdOf(json)) : null;
                return new PropertyRow(property, true, target?.Label ?? "", target is null ? [] : [target]);
            case Shape.Refs when property.ValueType is null:   // ordered by rank, then by id (W13)
                var listed = facts.Where(f => f.Key is not null && f.Json is not null)
                    .OrderBy(f => JsonSerializer.Deserialize<string>(f.Json!), StringComparer.Ordinal).ThenBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => LinkOf(copy, Uuid.Parse(f.Key!))).OfType<NodeLink>().ToList();
                return new PropertyRow(property, true, string.Join(", ", listed.Select(l => l.Label)), listed);
            case Shape.Refs:
                var valued = facts.Where(f => f.Key is not null && f.Json is not null)
                    .Select(f => LinkOf(copy, Uuid.Parse(f.Key!)) is { } link ? link with { Value = ValueText.Of(f.Json!, property.ValueType) } : null)
                    .OfType<NodeLink>().OrderBy(l => l.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
                return new PropertyRow(property, true, string.Join(", ", valued.Select(l => $"{l.Label}: {l.Value}")), valued);
            case Shape.Map:
                var elements = facts.Where(f => f.Key is not null && f.Json is not null).OrderBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => $"{f.Key}: {ValueText.Of(f.Json!, property.ValueType)}");
                return new PropertyRow(property, true, string.Join("\n", elements), []);
            default:
                var value = facts.FirstOrDefault(f => f.Key is null)?.Json;
                return new PropertyRow(property, true, value is null ? "" : ValueText.Of(value, property.ValueType), []);
        }
    }

    /// <summary>
    /// What the copy holds of the node, as change messages carry it. <c>Node.Facts()</c> leaves out <c>Strom.May</c> where the reader
    /// is a client's copy, which holds it nonetheless, so it is added here, after the parent as a follower sends it.
    /// </summary>
    private static List<Fact> FactsOf(Node node)
    {
        List<Fact> facts = [.. node.Facts()];
        if (facts.Any(f => f.Property == Offers.May))
            return facts;
        var at = facts.FindLastIndex(f => f.Property is "Strom.Type" or "Strom.Parent") + 1;
        facts.InsertRange(at, node.May.Select(p => new Fact(node.Id, Offers.May, p.Name, "true")));
        return facts;
    }

    private static Uuid IdOf(string json) => Uuid.Parse(JsonSerializer.Deserialize<string>(json)!);

    /// <returns>Null: the copy does not have the node, which a copy never refers to.</returns>
    private static NodeLink? LinkOf(Reader copy, Uuid id) => copy.Find(id) is { } node ? new NodeLink(id, NodeTree.LabelOf(node)) : null;
}
