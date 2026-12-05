using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Strom;

/// <summary>What properties hold that belong to no node: the arguments and results of an action, what a signal tells, and what a new node gets.</summary>
public sealed class Values : Holder
{
    private readonly Func<Uuid, Node?> _find;

    internal Values(NodeFacts? facts = null, Func<Uuid, Node?>? find = null) => (Facts, _find) = (facts ?? NodeFacts.None, find ?? (_ => null));

    internal NodeFacts Facts { get; private set; }

    public Values Set<T>(Property<T> property, T? value) => With(property, default, value is null ? Held.Nothing : property.Hold(value));
    public Values Set(Ref reference, Uuid? target) => With(reference, default, target is { IsEmpty: false } id ? new Held(id) : Held.Nothing);
    public Values Put<T>(Map<T> map, string key, T value) => With(map, KeyIn(map, key), map.Hold(value));

    /// <summary>At the end.</summary>
    public Values Put(Refs list, Uuid target) => With(list, target, new Held(RankIn(this, list, target)));

    public Values Put<T>(Refs<T> list, Uuid target, T value) => With(list, target, list.Hold(value));

    /// <summary>A key that a map can have, or <see cref="Why.Invalid"/>.</summary>
    internal static Key KeyIn(Property map, string key) => key is { Length: >= 1 and <= Bounds.KeyLength } && IsText(key) ? key : throw new Refused(Refusals.NoKey(map));

    /// <summary>Whether no half of a surrogate pair stands alone in it: a store keeps text as UTF-8, and JSON sends it, and neither has such a half.</summary>
    private static bool IsText(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(text, out _, out var used) != OperationStatus.Done)
                return false;
            text = text[used..];
        }
        return true;
    }

    /// <summary>The rank, as JSON, that puts a node in a place among those that whoever writes sees: at the end, or directly before or after another one.</summary>
    /// <returns>Null if the other one is not there.</returns>
    internal static string? RankIn(Holder holder, Refs list, Uuid target, Uuid? before = null, Uuid? after = null)
    {
        var others = holder.ElementsOf(list).Where(e => e.Key.Node != target).Select(e => (Id: e.Key.Node, Rank: e.Value.TryRead<string>(out var rank) ? rank : "")).ToList();
        var ranks = others.Select(o => o.Rank);
        if ((before ?? after) is not { } other)
            return Json(Rank.For(target, ranks.Max(StringComparer.Ordinal), null));
        if (others.FirstOrDefault(o => o.Id == other) is not { Rank: { } at })
            return null;
        // two can have the same rank, if hardly ever: then the place is beside both
        return Json(before is not null
            ? Rank.For(target, ranks.Where(r => string.CompareOrdinal(r, at) < 0).Max(StringComparer.Ordinal), at)
            : Rank.For(target, at, ranks.Where(r => string.CompareOrdinal(r, at) > 0).Min(StringComparer.Ordinal)));

        static string Json(string rank) => JsonSerializer.Serialize(rank);
    }

    internal Values With(Property property, Key key, Held? held)
    {
        Facts = Facts.With(property.Name, key, held);
        return this;
    }

    internal override Held? HeldIn(Property property) => Facts[property.Name] is { IsNothing: false } held && property.CanHold(held) ? held : null;
    internal override IEnumerable<KeyValuePair<Key, Held>> ElementsOf(Property property) => Facts.Elements(property.Name).Where(e => property.CanHold(e.Value));
    private protected override Node? Named(Uuid id) => _find(id);
}
