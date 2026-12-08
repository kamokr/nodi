using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Strom;

/// <summary>The JSON of the protocol, as the client reads and writes it.</summary>
internal static class Wire
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, Options))
            write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] Request(long id, string op, Action<Utf8JsonWriter>? fields) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("id", id);
        w.WriteString("op", op);
        fields?.Invoke(w);
        w.WriteEndObject();
    });

    /// <summary>JSON of a value, as the server writes it (W7).</summary>
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, StromJson.Options);

    public static void WriteParts(Utf8JsonWriter w, IReadOnlyList<Part> parts)
    {
        w.WriteStartArray("parts");
        foreach (var part in parts)
        {
            w.WriteStartObject();
            w.WriteString("node", part.Node.ToString());
            w.WriteNumber("depth", part.Depth);
            if (part.Properties is { } properties)
            {
                w.WriteStartArray("properties");
                foreach (var property in properties)
                    w.WriteStringValue(property.Name);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>What a refusal means here: the kernel's <see cref="Refused"/>, or one of the Gateway's own problems.</summary>
    public static Exception Refusal(JsonElement answer, CancellationToken cancelled)
    {
        var refused = answer.GetProperty("refused");
        var first = refused[0];
        var (why, text) = (first.GetProperty("why").GetString(), first.GetProperty("text").GetString());
        return why switch
        {
            "cancelled" => new OperationCanceledException(text, cancelled),
            "failed" => new Failed("the server"),
            "malformed" => new InvalidOperationException($"The Gateway refused a request as malformed: {text}"),
            _ => new Refused([.. refused.EnumerateArray().Select(ProblemOf)], answer.TryGetProperty("retry_after", out var after) && after.ValueKind == JsonValueKind.Number ? TimeSpan.FromSeconds(after.GetInt64()) : null),
        };
    }

    public static Problem ProblemOf(JsonElement problem) => new(
        problem.GetProperty("why").GetString() switch
        {
            "not_found" => Why.NotFound,
            "forbidden" => Why.Forbidden,
            "invalid" => Why.Invalid,
            "conflict" => Why.Conflict,
            _ => Why.NotNow,
        },
        problem.GetProperty("name").GetString()!,
        problem.GetProperty("text").GetString()!,
        problem.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.String ? Uuid.Parse(node.GetString()!) : null,
        problem.TryGetProperty("property", out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null);

    public static IReadOnlyList<Problem> ProblemsOf(JsonElement problems) => [.. problems.EnumerateArray().Select(ProblemOf)];

    /// <summary>G6.</summary>
    /// <param name="find">The nodes that what a signal tells names.</param>
    public static Change ChangeOf(JsonElement message, Schema schema, Func<Uuid, Node?> find)
    {
        var signals = new List<SentSignal>();
        foreach (var sent in message.GetProperty("signals").EnumerateArray())
        {
            if (schema.FindSignal(sent.GetProperty("signal").GetString()!) is { } signal)   // one that a newer module declares is not shown
                signals.Add(new(Uuid.Parse(sent.GetProperty("node").GetString()!), signal, Values.FromJson(sent.GetProperty("values").GetRawText(), signal.Payload, find)));
        }
        return new Change(
            message.GetProperty("sequence").GetInt64(),
            [.. message.GetProperty("gone").EnumerateArray().Select(id => Uuid.Parse(id.GetString()!))],
            FactsOf(message.GetProperty("facts")),
            signals,
            message.GetProperty("signals_lost").GetBoolean());
    }

    public static IReadOnlyList<Fact> FactsOf(JsonElement facts) => [.. facts.EnumerateArray().Select(f => new Fact(
        Uuid.Parse(f[0].GetString()!),
        f[1].GetString()!,
        f[2].ValueKind == JsonValueKind.Null ? null : f[2].GetString(),
        f[3].ValueKind == JsonValueKind.Null ? null : f[3].GetRawText()))];
}
