using System.Numerics;

namespace Strom.Tests;

/// <summary>How ids are serialized (W4 to W6 of the document on values and names).</summary>
[TestClass]
public sealed class IdTests
{
    private const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    private static readonly BigInteger Limit = BigInteger.One << 128;

    [TestMethod]
    public void An_id_has_one_spelling_of_22_characters_which_sorts_as_its_number()
    {
        var random = new Random(4);
        List<(BigInteger Number, string Text)> ids = [];
        for (var i = 0; i < 10_000; i++)
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            if (i % 10 == 0)
                Array.Clear(bytes, 0, random.Next(17));   // small numbers too, which begin with many 1s
            var (id, number) = (new Uuid(bytes), new BigInteger(bytes, isUnsigned: true, isBigEndian: true));
            Assert.AreEqual(Spelling(number), id.ToString());
            Assert.AreEqual(id, Uuid.Parse(id.ToString()));
            ids.Add((number, id.ToString()));
        }
        foreach (var (one, other) in ids.Zip(ids.Skip(1)))
            Assert.AreEqual(Math.Sign(one.Number.CompareTo(other.Number)), Math.Sign(string.CompareOrdinal(one.Text, other.Text)), $"{one.Text} {other.Text}");

        for (var i = 0; i < 10_000; i++)
        {
            var text = new string([.. Enumerable.Range(0, 22).Select(_ => Alphabet[random.Next(Alphabet.Length)])]);
            var number = text.Aggregate(BigInteger.Zero, (n, c) => n * 58 + Alphabet.IndexOf(c));
            Assert.AreEqual(number < Limit, Uuid.TryParse(text, out var id), text);
            if (number < Limit)
                Assert.AreEqual(text, id.ToString());

            var length = random.Next(31);
            Assert.IsFalse(length != 22 && Uuid.TryParse(new string([.. Enumerable.Range(0, length).Select(_ => Alphabet[random.Next(Alphabet.Length)])]), out _), $"{length} characters");
            var outside = "0OIl+/ é\0"[random.Next(9)];
            Assert.IsFalse(Uuid.TryParse(text.Remove(random.Next(22), 1).Insert(random.Next(22), outside.ToString()), out _), $"{text} with {outside}");
        }
        Assert.AreEqual(Spelling(Limit - 1), new Uuid(Enumerable.Repeat((byte)0xFF, 16).ToArray()).ToString());
        Assert.IsTrue(Uuid.TryParse(Spelling(Limit - 1), out _));
        Assert.IsFalse(Uuid.TryParse(Spelling(Limit), out _));
        Assert.AreEqual(new string('1', 22), Uuid.Empty.ToString());
    }

    [TestMethod]
    public void An_id_is_16_bytes_in_the_order_of_RFC_9562_and_a_Guid_shows_them_as_the_RFC_does()
    {
        foreach (var (text, isRandom) in new[] { ("919108f7-52d1-4320-9bac-f847db4148a8", true), ("017f22e2-79b0-7cc3-98c4-dc0c0c07398f", false) })   // the RFC's examples of versions 4 and 7
        {
            var bytes = Convert.FromHexString(text.Replace("-", ""));
            var id = new Uuid(bytes);
            CollectionAssert.AreEqual(bytes, id.ToByteArray());
            Assert.AreEqual(text, id.ToGuid().ToString());
            Assert.AreEqual(id, Uuid.FromGuid(Guid.Parse(text)));
            Assert.AreEqual(isRandom, id.IsRandom, text);
        }
        var any = Uuid.NewRandom();
        Assert.IsTrue(any.IsRandom);
        Assert.AreEqual(any, Uuid.FromGuid(any.ToGuid()));
        Assert.AreEqual("Kc4bQK5MSCtgUjvi7aqpak", Core.RootId.ToString());
    }

    /// <summary>W4 in words: base 58, most significant digit first, padded with 1 to 22 characters.</summary>
    private static string Spelling(BigInteger number)
    {
        var digits = new char[22];
        for (var i = 21; i >= 0; i--)
            (number, digits[i]) = (number / 58, Alphabet[(int)(number % 58)]);
        return number.IsZero ? new string(digits) : "too large";
    }
}
