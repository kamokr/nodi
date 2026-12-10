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

    public Secret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    private Secret() { }

    /// <summary>What an account reads if there is one.</summary>
    public static Secret Withheld { get; } = new();

    public bool IsWithheld => _value is null;

    public string Value => _value ?? throw new InvalidOperationException("The secret is withheld.");

    public bool Equals(Secret? other) => other is not null && (IsWithheld || other.IsWithheld
        ? IsWithheld == other.IsWithheld
        : CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_value!), Encoding.UTF8.GetBytes(other._value!)));

    public override bool Equals(object? obj) => Equals(obj as Secret);
    public override int GetHashCode() => _value is null ? 0 : 1;   // nothing about the value
    public static bool operator ==(Secret? left, Secret? right) => left?.Equals(right) ?? right is null;
    public static bool operator !=(Secret? left, Secret? right) => !(left == right);

    public override string ToString() => "(secret)";
}

/// <summary>A string, or <c>true</c> where the secret is withheld.</summary>
public sealed class SecretJsonConverter : JsonConverter<Secret>
{
    public override Secret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.True ? Secret.Withheld : new Secret(reader.GetString() ?? throw new JsonException());

    public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options)
    {
        if (value.IsWithheld)
            writer.WriteBooleanValue(true);
        else
            writer.WriteStringValue(value.Value);
    }
}
