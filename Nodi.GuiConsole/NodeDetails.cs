using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nodi.GuiConsole;

/// <summary>A node that a value refers to, as the console links to it.</summary>
/// <param name="Value">For an element of a <c>Refs&lt;T&gt;</c>: the text of its value.</param>
internal sealed record NodeLink(Uuid Id, string Label, string? Value = null);

/// <summary>A file that a property of a node names, which the user can save.</summary>
/// <param name="Key">For an element of a map: its key.</param>
/// <param name="Of">For an element of a <c>Refs&lt;T&gt;</c>: its node.</param>
internal sealed record FileLink(FileRef File, string? Key = null, NodeLink? Of = null);

/// <summary>A property of a node as the console shows it.</summary>
/// <param name="Readable">Whether the account reads it (V3). If not, the copy holds nothing of it, whatever the node holds.</param>
/// <param name="Text">What it holds, as text: one line for each element of a map. Empty: it holds nothing.</param>
/// <param name="Links">The nodes that a reference or a list refers to, in their order.</param>
internal sealed record PropertyRow(PropertyInfo Property, bool Readable, string Text, IReadOnlyList<NodeLink> Links)
{
    /// <summary>For a map: the keys of its elements, in the order of <see cref="Text"/>.</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];

    /// <summary>The files that it names, in the order of <see cref="Text"/>.</summary>
    public IReadOnlyList<FileLink> Files { get; init; } = [];
}

/// <summary>A node as the details of the console show it: its properties, in the order of the description, and all its facts.</summary>
internal sealed record NodeDetails(Uuid Id, string Label, string TypeName, string TypeDisplayName, IReadOnlyList<PropertyRow> Properties, IReadOnlyList<Fact> Facts)
{
    /// <returns>Null: the copy does not have the node.</returns>
    public static NodeDetails? Of(Reader copy, Uuid id)
    {
        if (copy.Find(id) is not { } node)
            return null;
        var type = Description.Of(copy.Schema).FindType(node.Type.Name);
        var facts = node.Facts();   // as change messages carry them, Nodi.May included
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
                    .Select(f => (Link: LinkOf(copy, Uuid.Parse(f.Key!)), Json: f.Json!)).Where(e => e.Link is not null)
                    .Select(e => (Link: e.Link! with { Value = ValueText.Of(e.Json, property.ValueType) }, e.Json))
                    .OrderBy(e => e.Link.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
                return new PropertyRow(property, true, string.Join(", ", valued.Select(e => $"{e.Link.Label}: {e.Link.Value}")), [.. valued.Select(e => e.Link)])
                {
                    Files = FilesOf(valued.Select(e => (e.Json, (string?)null, (NodeLink?)e.Link))),
                };
            case Shape.Map:
                var elements = facts.Where(f => f.Key is not null && f.Json is not null).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
                return new PropertyRow(property, true, string.Join("\n", elements.Select(f => $"{f.Key}: {ValueText.Of(f.Json!, property.ValueType)}")), [])
                {
                    Keys = [.. elements.Select(f => f.Key!)],
                    Files = FilesOf(elements.Select(f => (f.Json!, f.Key, (NodeLink?)null))),
                };
            default:
                var value = facts.FirstOrDefault(f => f.Key is null)?.Json;
                return new PropertyRow(property, true, value is null ? "" : ValueText.Of(value, property.ValueType), [])
                {
                    Files = value is null ? [] : FilesOf([(value, null, null)]),
                };
        }

        IReadOnlyList<FileLink> FilesOf(IEnumerable<(string Json, string? Key, NodeLink? Of)> values)
            => property.HoldsFiles ? [.. values.Select(v => Files.Of(JsonNode.Parse(v.Json)) is { } file ? new FileLink(file, v.Key, v.Of) : null).OfType<FileLink>()] : [];
    }

    private static Uuid IdOf(string json) => Uuid.Parse(JsonSerializer.Deserialize<string>(json)!);

    /// <returns>Null: the copy does not have the node, which a copy never refers to.</returns>
    private static NodeLink? LinkOf(Reader copy, Uuid id) => copy.Find(id) is { } node ? new NodeLink(id, NodeTree.LabelOf(node)) : null;
}
