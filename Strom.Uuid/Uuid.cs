using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Strom;

/// <summary>
/// A 128-bit identifier, written as a 22-character base-58 string.
/// Stored as two ulongs (big-endian halves), so it is a plain 16-byte value type:
/// <c>default(Uuid)</c> is all zeros and equals <see cref="Empty"/>.
/// </summary>
[JsonConverter(typeof(UuidJsonConverter))]
public readonly struct Uuid : IEquatable<Uuid>, IComparable<Uuid>, ISpanParsable<Uuid>
{
    public const int StringLength = 22; // 58^22 > 2^128, so 22 digits always suffice

    private const string Base58Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    private static readonly sbyte[] Base58Digits = BuildDigitTable();

    private readonly ulong _hi;
    private readonly ulong _lo;

    private Uuid(ulong hi, ulong lo)
    {
        _hi = hi;
        _lo = lo;
    }

    private Uuid(UInt128 value) : this((ulong)(value >> 64), (ulong)value) { }

    /// <summary>Creates a Uuid from 16 bytes in big-endian (RFC 9562) order.</summary>
    public Uuid(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 16)
            throw new ArgumentException("Uuid must be exactly 16 bytes", nameof(bytes));

        _hi = BinaryPrimitives.ReadUInt64BigEndian(bytes);
        _lo = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
    }

    /// <summary>All zeros. The same as <c>default(Uuid)</c>; the only "null" id.</summary>
    public static Uuid Empty => default;

    public bool IsEmpty => _hi == 0 && _lo == 0;

    /// <summary>Whether it is formed like those of <see cref="NewRandom"/>: version 4 of RFC 9562.</summary>
    public bool IsRandom => ((_hi >> 12) & 0xF) == 4 && _lo >> 62 == 2;

    public static Uuid NewRandom() => FromGuid(Guid.NewGuid());

    public static Uuid FromGuid(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return new Uuid(bytes);
    }

    public Guid ToGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        WriteBytes(bytes);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Returns a new copy of the 16 bytes in big-endian (RFC 9562) order.</summary>
    public byte[] ToByteArray()
    {
        var bytes = new byte[16];
        WriteBytes(bytes);
        return bytes;
    }

    public void WriteBytes(Span<byte> destination)
    {
        if (destination.Length < 16)
            throw new ArgumentException("Destination must be at least 16 bytes", nameof(destination));

        BinaryPrimitives.WriteUInt64BigEndian(destination, _hi);
        BinaryPrimitives.WriteUInt64BigEndian(destination[8..], _lo);
    }

    private UInt128 Value => new(_hi, _lo);

    // ---- base58 ----

    public override string ToString() => string.Create(StringLength, Value, static (chars, value) =>
    {
        for (int i = chars.Length - 1; i >= 0; i--)
        {
            (value, var digit) = UInt128.DivRem(value, 58);
            chars[i] = Base58Alphabet[(int)digit];
        }
    });

    public static Uuid Parse(string s, IFormatProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    public static Uuid Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null)
    {
        if (!TryParse(s, provider, out var result))
            throw new FormatException($"'{s}' is not a valid Uuid: expected {StringLength} base-58 characters encoding a value below 2^128.");
        return result;
    }

    public static bool TryParse([NotNullWhen(true)] string? s, out Uuid result) =>
        TryParse(s.AsSpan(), null, out result);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Uuid result) =>
        TryParse(s.AsSpan(), provider, out result);

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Uuid result)
    {
        result = default;
        if (s.Length != StringLength)
            return false;

        UInt128 value = 0;
        foreach (char c in s)
        {
            int digit = c < Base58Digits.Length ? Base58Digits[c] : -1;
            if (digit < 0)
                return false;

            // Reject anything that would not fit in 128 bits instead of silently wrapping.
            if (value > (UInt128.MaxValue - (uint)digit) / 58)
                return false;

            value = value * 58 + (uint)digit;
        }

        result = new Uuid(value);
        return true;
    }

    private static sbyte[] BuildDigitTable()
    {
        var table = new sbyte[128];
        Array.Fill(table, (sbyte)-1);
        for (int i = 0; i < Base58Alphabet.Length; i++)
            table[Base58Alphabet[i]] = (sbyte)i;
        return table;
    }

    // ---- equality / ordering ----

    public bool Equals(Uuid other) => _hi == other._hi && _lo == other._lo;
    public override bool Equals(object? obj) => obj is Uuid other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_hi, _lo);

    /// <summary>Numeric order; matches ordinal order of the base-58 strings.</summary>
    public int CompareTo(Uuid other)
    {
        int c = _hi.CompareTo(other._hi);
        return c != 0 ? c : _lo.CompareTo(other._lo);
    }

    public static bool operator ==(Uuid left, Uuid right) => left.Equals(right);
    public static bool operator !=(Uuid left, Uuid right) => !left.Equals(right);
}

/// <summary>Serializes <see cref="Uuid"/> as its base-58 string, including as a dictionary key.</summary>
public sealed class UuidJsonConverter : JsonConverter<Uuid>
{
    public override Uuid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Parse(ref reader);

    public override void Write(Utf8JsonWriter writer, Uuid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    public override Uuid ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Parse(ref reader);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, Uuid value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.ToString());

    private static Uuid Parse(ref Utf8JsonReader reader)
    {
        var s = reader.GetString();
        if (!Uuid.TryParse(s, out var result))
            throw new JsonException($"Invalid Uuid '{s}'.");
        return result;
    }
}
