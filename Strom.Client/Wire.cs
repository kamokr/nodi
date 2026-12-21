using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Strom;

/// <summary>The JSON of the protocol, as the client parses and serializes it.</summary>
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

    /// <summary>The fields of a <c>log</c> request (Audit's E9).</summary>
    /// <param name="id">The search that it continues. Null: it starts one.</param>
    public static void WriteSearch(Utf8JsonWriter w, string? id, LogSearch search)
    {
        if (id is not null)
        {
            w.WriteString("search", id);
            return;
        }
        WriteTime("from", search.From);
        WriteTime("to", search.To);
        if (search.Account is { } account)
            w.WriteString("account", account.ToString());
        if (search.Node is { } node)
            w.WriteString("node", node.ToString());
        if (search.Refused)
            w.WriteBoolean("refused", true);
        w.WriteNumber("limit", search.Limit);

        void WriteTime(string name, DateTimeOffset? time)
        {
            if (time is not { } given)
                return;
            w.WritePropertyName(name);
            w.WriteRawValue(Json(given));
        }
    }

    /// <summary>The JSON of a value, as the server serializes it (W7).</summary>
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, StromJson.Options);

    /// <summary>JSON that an application gives, if it is one JSON value: otherwise it could change the request around it.</summary>
    /// <exception cref="ArgumentException">It is not.</exception>
    public static string Checked(string json)
    {
        try
        {
            using var document = Parse(Encoding.UTF8.GetBytes(json));
            return json;
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"This is not JSON: {e.Message}", nameof(json), e);
        }
    }

    /// <summary>A message, which can be nested deeper than .NET allows by default: a description takes three levels for each level of a value.</summary>
    public static JsonDocument Parse(byte[] message) => JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 256 });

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
    /// <param name="copy">The copy that the change is for: its schema declares the signals, and a signal's payload refers to its nodes.</param>
    public static Change ChangeOf(JsonElement message, Copy copy)
    {
        var schema = copy.Read().Schema;
        var signals = new List<SentSignal>();
        foreach (var sent in message.GetProperty("signals").EnumerateArray())
        {
            if (schema.FindSignal(sent.GetProperty("signal").GetString()!) is { } signal)
                signals.Add(new(Uuid.Parse(sent.GetProperty("node").GetString()!), signal, Values.FromJson(sent.GetProperty("values").GetRawText(), signal.Payload, id => copy.Read().Find(id))));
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
