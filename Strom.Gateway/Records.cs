using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Strom;

/// <summary>G12: what a record holds of a request.</summary>
internal static class Records
{
    /// <summary>Of a request that committed or whose handler ran, and of any other.</summary>
    public const int Most = 64 * 1024, MostOtherwise = 4 * 1024;

    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The request as JSON, with each value of a secret replaced by <c>true</c>, and likewise each value of a property that no
    /// loaded module declares. Where it is larger than a record may be, its largest values (strings and numbers) are replaced,
    /// one after another, by their sizes in bytes as they arrived, until it fits.
    /// </summary>
    /// <returns>What a record holds of a request that committed or whose handler ran, and of any other. Null: it does not fit even so.</returns>
    public static (string? Most, string? Otherwise) Of(JsonElement request, Schema schema)
    {
        var values = new List<(int Size, long Written)>();   // in the order of serialization
        var whole = Written(request, schema, values, replaced: null);
        return (Fit(Most), Fit(MostOtherwise));

        string? Fit(int most)
        {
            if (whole.Length <= most)
                return Encoding.UTF8.GetString(whole);
            var (all, replaced) = ((long)whole.Length, new HashSet<int>());
            foreach (var (value, at) in values.Select((value, at) => (value, at)).OrderByDescending(v => v.value.Size).ThenBy(v => v.at))
            {
                if (all <= most)
                    break;
                var saved = value.Written - Digits(value.Size);
                if (saved <= 0)
                    continue;
                replaced.Add(at);
                all -= saved;
            }
            if (all > most)
                return null;
            var json = Written(request, schema, null, replaced);
            return json.Length <= most ? Encoding.UTF8.GetString(json) : throw new InvalidOperationException("A record was measured incorrectly.");
        }
    }

    private static int Digits(int size) => size.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;

    /// <param name="values">Receives, for each string and number, its size as it arrived and its size as serialized.</param>
    /// <param name="replaced">The strings and numbers, by their position in the order of serialization, that are serialized as their sizes.</param>
    private static byte[] Written(JsonElement request, Schema schema, List<(int, long)>? values, HashSet<int>? replaced)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            var at = 0;
            var action = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("action", out var named) && named.ValueKind == JsonValueKind.String
                ? schema.FindAction(named.GetString()!) : null;
            Write(request, In.Request, separated: false);

            void Write(JsonElement value, In of, bool separated)
            {
                switch (value.ValueKind)
                {
                    case JsonValueKind.Object when of == In.Request:
                        WriteObject(value, name => name switch { "writes" => In.Writes, "arguments" => In.Arguments, _ => In.Nothing });
                        break;
                    case JsonValueKind.Object when of == In.Write:
                        var property = value.TryGetProperty("property", out var p) && p.ValueKind == JsonValueKind.String ? schema.FindProperty(p.GetString()!) : null;
                        WriteObject(value, name => name switch { "value" => IsSecret(property) ? In.Secret : In.Nothing, "values" => In.Values, _ => In.Nothing });
                        break;
                    case JsonValueKind.Object when of == In.Values:
                        WriteObject(value, name => IsSecret(schema.FindProperty(name)) ? In.Secret : In.Nothing);
                        break;
                    case JsonValueKind.Object when of == In.Arguments:
                        WriteObject(value, name => IsSecret(action?.Arguments.FirstOrDefault(p => p.Name == name)) ? In.Secret : In.Nothing);
                        break;
                    case JsonValueKind.Object:
                        WriteObject(value, _ => In.Nothing);
                        break;
                    case JsonValueKind.Array:
                        writer.WriteStartArray();
                        var first = true;
                        foreach (var element in value.EnumerateArray())
                        {
                            Write(element, of == In.Writes ? In.Write : In.Nothing, separated: !first);
                            first = false;
                        }
                        writer.WriteEndArray();
                        break;
                    case JsonValueKind.String or JsonValueKind.Number:
                        var size = JsonMarshal.GetRawUtf8Value(value).Length;
                        var start = writer.BytesCommitted + writer.BytesPending;
                        if (replaced?.Contains(at) ?? false)
                            writer.WriteNumberValue(size);
                        else
                            value.WriteTo(writer);
                        values?.Add((size, writer.BytesCommitted + writer.BytesPending - start - (separated ? 1 : 0)));
                        at++;
                        break;
                    default:
                        value.WriteTo(writer);
                        break;
                }
            }

            void WriteObject(JsonElement value, Func<string, In> member)
            {
                writer.WriteStartObject();
                foreach (var field in value.EnumerateObject())
                {
                    writer.WritePropertyName(field.Name);
                    var of = member(field.Name);
                    if (of == In.Secret && field.Value.ValueKind != JsonValueKind.Null)
                        writer.WriteBooleanValue(true);
                    else
                        Write(field.Value, of, separated: false);
                }
                writer.WriteEndObject();
            }
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>A secret is recorded as <c>true</c>, and so is any value that no declaration says is not a secret.</summary>
    private static bool IsSecret(Property? property) => property is null or Valued<Secret>;

    private enum In { Nothing, Request, Writes, Write, Values, Arguments, Secret }
}
