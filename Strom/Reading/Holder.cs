using System.Diagnostics.CodeAnalysis;

namespace Strom;

/// <summary>What holds properties: a <see cref="Node"/>, or the <see cref="Values"/> of arguments, results and signals.</summary>
public abstract class Holder
{
    internal Holder() { }

    /// <summary>Whether it holds a value, an element or a reference, as far as the reader is concerned.</summary>
    public bool Has(Property property) => property.HasElements ? ElementsOf(property).Any() : HeldIn(property) is not null;

    /// <returns>Null if there is none, or none for the reader. For a number, <c>bool</c> and the like: its default, so call <see cref="Has"/> where that matters.</returns>
    public T? Get<T>(Property<T> property) => TryGet(property, out var value) ? value : default;

    /// <summary>The elements of a map, by key.</summary>
    public IReadOnlyDictionary<string, T> Get<T>(Map<T> map) => ElementsOf(map).ToDictionary(e => e.Key.Text!, e => e.Value.TryRead<T>(out var value) ? value : default!, StringComparer.Ordinal);

    /// <summary>The node that a reference refers to.</summary>
    /// <returns>Null if it refers to none.</returns>
    public Uuid? Get(Ref reference) => HeldIn(reference)?.Target;

    /// <returns>The nodes it refers to, in their order.</returns>
    public IReadOnlyList<Uuid> Get(Refs list) => [.. InOrder(list).Select(e => e.Key.Node)];

    /// <summary>The nodes that a list refers to, each with its value.</summary>
    public IReadOnlyDictionary<Uuid, T> Get<T>(Refs<T> list) => ElementsOf(list).ToDictionary(e => e.Key.Node, e => e.Value.TryRead<T>(out var value) ? value : default!);

    /// <summary>The same as nodes. A node that is not there for the reader is left out.</summary>
    public Node? Target(Ref reference) => Get(reference) is { } target ? Named(target) : null;

    /// <summary>The nodes that a list refers to, in their order. A node that is not there for the reader is left out.</summary>
    public IEnumerable<Node> Targets(Refs list) => Get(list).Select(Named).OfType<Node>();

    /// <summary>The nodes that a list refers to. A node that is not there for the reader is left out.</summary>
    public IEnumerable<Node> Targets<T>(Refs<T> list) => Get(list).Keys.Select(Named).OfType<Node>();

    internal bool TryGet<T>(Property<T> property, [MaybeNullWhen(false)] out T value)
    {
        value = default;
        return HeldIn(property)?.TryRead(out value) ?? false;
    }

    internal int CountOf(Property property) => ElementsOf(property).Count();

    internal IOrderedEnumerable<KeyValuePair<Key, Held>> InOrder(Refs list) => ElementsOf(list).OrderBy(e => e.Value.Json, StringComparer.Ordinal).ThenBy(e => e.Key);

    /// <summary>What a property with one cell holds, as far as the reader is allowed to know it.</summary>
    internal abstract Held? HeldIn(Property property);

    /// <summary>The same for a property with several.</summary>
    internal abstract IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Property property);

    private protected abstract Node? Named(Uuid id);
}
