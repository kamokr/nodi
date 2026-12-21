using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Strom;

/// <summary>A value that only the server reads. Accounts may write it, and can read only that there is one.</summary>
[JsonConverter(typeof(SecretJsonConverter))]
public sealed class Secret : IEquatable<Secret>
{
    private readonly string? _value;

    /// <summary>A secret with this value.</summary>
    public Secret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    private Secret() { }

    /// <summary>What an account reads if there is one.</summary>
    public static Secret Withheld { get; } = new();

    /// <summary>Whether it is <see cref="Withheld"/>.</summary>
    public bool IsWithheld => _value is null;

    /// <summary>The value.</summary>
    /// <exception cref="InvalidOperationException">It is withheld.</exception>
    public string Value => _value ?? throw new InvalidOperationException("The secret is withheld.");

    /// <summary>Whether two secrets are equal. A withheld secret equals only another withheld one, and values are compared in constant time.</summary>
    public bool Equals(Secret? other) => other is not null && (IsWithheld || other.IsWithheld
        ? IsWithheld == other.IsWithheld
        : CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_value!), Encoding.UTF8.GetBytes(other._value!)));

    /// <summary>Whether two secrets are equal. A withheld secret equals only another withheld one, and values are compared in constant time.</summary>
    public override bool Equals(object? obj) => Equals(obj as Secret);
    /// <summary>The same for every secret with a value, so that it reveals nothing about the value.</summary>
    public override int GetHashCode() => _value is null ? 0 : 1;   // nothing about the value
    /// <summary>Whether two secrets are equal.</summary>
    public static bool operator ==(Secret? left, Secret? right) => left?.Equals(right) ?? right is null;
    /// <summary>Whether two secrets differ.</summary>
    public static bool operator !=(Secret? left, Secret? right) => !(left == right);

    /// <summary>Never the value.</summary>
    public override string ToString() => "(secret)";
}

/// <summary>A string, or <c>true</c> where the secret is withheld.</summary>
public sealed class SecretJsonConverter : JsonConverter<Secret>
{
    /// <inheritdoc/>
    public override Secret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.True ? Secret.Withheld : new Secret(reader.GetString() ?? throw new JsonException());

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options)
    {
        if (value.IsWithheld)
            writer.WriteBooleanValue(true);
        else
            writer.WriteStringValue(value.Value);
    }
}
