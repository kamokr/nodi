using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Strom;

/// <summary>
/// The JSON in which values are stored and sent: snake_case keys, enums as snake_case strings, a <see cref="Uuid"/> as its 22
/// characters. Keys that a record does not declare are ignored; a required member that is missing or null, or <c>null</c> in an
/// array, makes the value impossible to deserialize.
/// </summary>
public static class StromJson
{
    /// <summary>The options for this JSON.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>For JSON from outside the server (W9): a member that a record does not declare, or one given twice, also makes the value impossible to deserialize.</summary>
    internal static JsonSerializerOptions Strict { get; } = CreateStrict();

    /// <summary>A value, if the JSON can be deserialized as one.</summary>
    internal static bool TryRead<T>(string json, JsonSerializerOptions options, [MaybeNullWhen(false)] out T value)
    {
        try
        {
            value = JsonSerializer.Deserialize<T>(json, options);
            return value is not null;
        }
        catch (Exception)   // the constructor of a record may throw anything
        {
            value = default;
            return false;
        }
    }

    private static JsonSerializerOptions CreateStrict()
    {
        var options = new JsonSerializerOptions(Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // it is never embedded in HTML
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.Converters.Add(new ArrayConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
