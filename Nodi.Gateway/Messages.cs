using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Nodi;

/// <summary>A problem as the Gateway sends it: the kernel's, or one of the Gateway's own.</summary>
internal sealed record Trouble(string Why, string Name, string Text, Uuid? Node = null, string? Property = null)
{
    public static readonly Trouble Cancelled = new("cancelled", "Nodi.Cancelled", "The request was cancelled before its commit started.");
    public static readonly Trouble TooManyRequests = new("not_now", "Nodi.TooManyRequests", "Too many requests are waiting on the connection.");
    public static readonly Trouble NoSearch = new("invalid", "Nodi.NoSearch", "The connection has no such search of the audit log: it has ended, or was forgotten for newer ones.");
    public static readonly Trouble NotSignedIn = new("forbidden", "Nodi.NotSignedIn", "The request carries no valid token.");
    public static readonly Trouble Failed = new("failed", "Nodi.Failed", "An error occurred on the server.");

    public static Trouble Of(Problem problem) => new(WhyOf(problem.Why), problem.Name, problem.Text, problem.Node, problem.Property);
    public static Trouble Malformed(string text) => new("malformed", "Nodi.Malformed", text);
    public static Trouble TooMany(string text) => new("invalid", "Nodi.TooMany", text);

    public static string WhyOf(Why why) => why switch
    {
        Nodi.Why.NotFound => "not_found",
        Nodi.Why.Forbidden => "forbidden",
        Nodi.Why.Invalid => "invalid",
        Nodi.Why.Conflict => "conflict",
        _ => "not_now",
    };
}

/// <summary>Refuses a request before the kernel sees it.</summary>
internal sealed class Refusing(Trouble trouble) : Exception(trouble.Text)
{
    public Trouble Trouble => trouble;
}

/// <summary>The JSON that the Gateway sends.</summary>
internal static class Messages
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, Options))
            write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <param name="fields">Alongside the id.</param>
    public static byte[] Answer(long id, Action<Utf8JsonWriter>? fields = null) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("id", id);
        fields?.Invoke(w);
        w.WriteEndObject();
    });

    /// <param name="id">Null: the body of a refused sign-in, or of a refused request for a file.</param>
    public static byte[] Refusal(long? id, IEnumerable<Trouble> troubles, TimeSpan? retryAfter = null) => Write(w =>
    {
        w.WriteStartObject();
        if (id is { } known)
            w.WriteNumber("id", known);
        w.WriteStartArray("refused");
        foreach (var trouble in troubles)
            WriteTrouble(w, trouble);
        w.WriteEndArray();
        if (retryAfter is { } after)
            w.WriteNumber("retry_after", Seconds(after));
        else
            w.WriteNull("retry_after");
        w.WriteEndObject();
    });

    public static byte[] Refusal(long? id, Trouble trouble) => Refusal(id, [trouble]);

    public static byte[] Refusal(long? id, Refused refused) => Refusal(id, refused.Problems.Select(Trouble.Of), refused.RetryAfter);

    /// <summary>Whole seconds, rounded up.</summary>
    public static long Seconds(TimeSpan time) => (long)Math.Ceiling(Math.Max(0, time.TotalSeconds));

    /// <summary>The whole seconds that a token is still valid for: rounded down, so that a client never counts on a second the token does not have.</summary>
    public static long ExpiresIn(DateTimeOffset expires, DateTimeOffset now) => Math.Max(0, (long)Math.Floor((expires - now).TotalSeconds));

    public static void WriteTrouble(Utf8JsonWriter w, Trouble trouble)
    {
        w.WriteStartObject();
        w.WriteString("why", trouble.Why);
        w.WriteString("name", trouble.Name);
        w.WriteString("text", trouble.Text);
        if (trouble.Node is { } node)
            w.WriteString("node", node.ToString());
        else
            w.WriteNull("node");
        if (trouble.Property is { } property)
            w.WriteString("property", property);
        else
            w.WriteNull("property");
        w.WriteEndObject();
    }

    public static void WriteProblems(Utf8JsonWriter w, string name, IEnumerable<Problem> problems)
    {
        w.WriteStartArray(name);
        foreach (var problem in problems)
            WriteTrouble(w, Trouble.Of(problem));
        w.WriteEndArray();
    }

    /// <summary>G6.</summary>
    public static byte[] Change(Change change) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("op", "change");
        w.WriteNumber("sequence", change.Sequence);
        w.WriteStartArray("gone");
        foreach (var id in change.Gone)
            w.WriteStringValue(id.ToString());
        w.WriteEndArray();
        WriteFacts(w, "facts", change.Facts);
        w.WriteStartArray("signals");
        foreach (var signal in change.Signals)
        {
            w.WriteStartObject();
            w.WriteString("node", signal.Node.ToString());
            w.WriteString("signal", signal.Signal.Name);
            w.WritePropertyName("values");
            w.WriteRawValue(signal.Values.ToJson(), skipInputValidation: true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("signals_lost", change.SignalsLost);
        w.WriteEndObject();
    });

    public static void WriteFacts(Utf8JsonWriter w, string name, IEnumerable<Fact> facts)
    {
        w.WriteStartArray(name);
        foreach (var (node, property, key, json) in facts)
        {
            w.WriteStartArray();
            w.WriteStringValue(node.ToString());
            w.WriteStringValue(property);
            if (key is null)
                w.WriteNullValue();
            else
                w.WriteStringValue(key);
            if (json is null)
                w.WriteNullValue();
            else
                w.WriteRawValue(json, skipInputValidation: true);
            w.WriteEndArray();
        }
        w.WriteEndArray();
    }
}
