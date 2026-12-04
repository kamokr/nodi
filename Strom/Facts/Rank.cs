namespace Strom;

/// <summary>
/// What puts the elements of a <see cref="Refs"/> in order: strings, compared character by character. There is always another
/// one between two, as none ends in the lowest digit.
/// </summary>
internal static class Rank
{
    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const int HeadLength = 6;
    private const long Heads = 56_800_235_584, Step = 238_328;   // 62^6, 62^3: a list grows by 100 000 elements at either end before its ranks get longer

    /// <summary>A rank for a node in a place. It ends with something of the node's id, so that two who put different nodes in one place give them different ranks.</summary>
    /// <param name="after">The rank before the place. Null: there is none.</param>
    /// <param name="before">The rank behind it, which is greater. Null: there is none.</param>
    public static string For(Uuid target, string? after, string? before) => (after, before) switch
    {
        (null, null) => Head(Heads / 2),
        (_, null) => HeadOf(after) + Step < Heads ? Head(HeadOf(after) + Step) : Between(after, null),
        (null, _) => HeadOf(before) >= Step ? Head(HeadOf(before) - Step) : Between(null, before),
        _ => Between(after, before),
    } + EndOf(target);

    /// <summary>The start of all that is between the two, whatever follows it.</summary>
    internal static string Between(string? after, string? before)
    {
        var rank = "";
        for (var i = 0; ; i++)
        {
            var low = i < after?.Length ? Digits.IndexOf(after[i]) : 0;
            var high = i < before?.Length ? Digits.IndexOf(before[i]) : Digits.Length;
            if (high - low > 1)
                return rank + Digits[(low + high) / 2];
            rank += Digits[low];
            if (high > low)
                before = null;   // less already, whatever follows
        }
    }

    private static long HeadOf(string rank) => Enumerable.Range(0, HeadLength).Aggregate(0L, (head, i) => head * 62 + (i < rank.Length ? Digits.IndexOf(rank[i]) : 0));

    private static string Head(long head) => string.Create(HeadLength, head, static (chars, left) =>
    {
        for (var i = chars.Length - 1; i >= 0; i--)
            (left, chars[i]) = (left / 62, Digits[(int)(left % 62)]);
    });

    private static string EndOf(Uuid target)
    {
        Span<byte> bytes = stackalloc byte[16];
        target.WriteBytes(bytes);
        return string.Concat([Digits[bytes[12] % 62], Digits[bytes[13] % 62], Digits[bytes[14] % 62], Digits[bytes[15] % 61 + 1]]);
    }
}
