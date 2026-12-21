using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Strom;

/// <summary>What a search of the audit log looks for (Audit's E9). An entry matches all of it.</summary>
public sealed record LogSearch
{
    /// <summary>The largest <see cref="Limit"/>.</summary>
    public const int MostEntries = 1000;

    /// <summary>Entries whose time is not before this.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Entries whose time is before this.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Entries that were made for this account.</summary>
    public Uuid? Account { get; init; }

    /// <summary>Entries that concern this node or a node under it. It can be one that is no longer there.</summary>
    public Uuid? Node { get; init; }

    /// <summary>Only refused requests and refused sign-ins.</summary>
    public bool Refused { get; init; }

    /// <summary>The largest number of entries on a page, from 1 to 1000.</summary>
    public int Limit
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MostEntries);
            field = value;
        }
    } = 100;
}

/// <summary>Entries of the audit log, newest first.</summary>
/// <param name="Removed">For each node in the entries that is no longer there, and the nodes above it that are not either: its type, its parent and its name, as they were when it was deleted.</param>
public sealed record LogPage(IReadOnlyList<LogEntry> Entries, IReadOnlyList<Fact> Removed);

/// <summary>What a reader of the audit log receives (Audit's E5).</summary>
/// <param name="More">It holds more than the reader may read (E6).</param>
public abstract record LogEntry(DateTimeOffset Time, bool More)
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The entry as the Gateway sends it.</summary>
    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            w.WriteStartObject();
            w.WriteString("kind", Kind);
            w.WriteString("time", Text(Time));
            WriteTo(w);
            w.WriteBoolean("more", More);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A request can be nested as deeply as .NET allows by default, and an entry contains one.</summary>
    private static readonly JsonDocumentOptions Deep = new() { MaxDepth = 256 };

    /// <summary>The entry that <see cref="ToJson"/> has serialized.</summary>
    /// <exception cref="ArgumentException">It is not an entry.</exception>
    public static LogEntry FromJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, Deep);
            var e = document.RootElement;
            var (time, more) = (Moment(e, "time"), e.GetProperty("more").GetBoolean());
            return e.GetProperty("kind").GetString() switch
            {
                "commit" => new CommitEntry(time, more, e.GetProperty("sequence").GetInt64(), Id(e, "account"), e.GetProperty("as_server").GetBoolean(),
                    e.TryGetProperty("action", out var action) ? new(action.GetString()!, Id(e, "node")!.Value) : null,
                    [.. e.GetProperty("changes").EnumerateArray().Select(LoggedChange.Of)], e.TryGetProperty("arrived", out _) ? LoggedRequest.Of(e) : null),
                "request" => new RequestEntry(time, more, Id(e, "account")!.Value, LoggedRequest.Of(e),
                    e.TryGetProperty("refused", out var refused) ? new(refused.GetProperty("why").GetString()!, refused.GetProperty("name").GetString()!) : null),
                "sign_in" => new SignInEntry(time, more, Id(e, "account"), IPAddress.Parse(e.GetProperty("address").GetString()!), e.TryGetProperty("login", out var login) ? login.GetString() : null,
                    Named<SignInOutcome>(e.GetProperty("outcome")), e.TryGetProperty("count", out var count) ? Named<SignInCount>(count) : null),
                "gap" => new GapEntry(time, more, Moment(e, "until"), e.GetProperty("lost").GetInt64()),
                var kind => throw new FormatException($"There is no kind {kind}."),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new ArgumentException("This is not an entry of an audit log.", nameof(json), e);
        }
    }

    private protected abstract string Kind { get; }
    private protected abstract void WriteTo(Utf8JsonWriter w);

    /// <summary>Null: the server itself, or a login that no account has.</summary>
    private protected static void WriteAccount(Utf8JsonWriter w, Uuid? account)
    {
        if (account is { } id)
            w.WriteString("account", id.ToString());
        else
            w.WriteNull("account");
    }

    // ---- values as W7 serializes them ----

    internal static string Text(DateTimeOffset time) => JsonSerializer.Serialize(time, StromJson.Options)[1..^1];
    private protected static string Text<T>(T value) where T : struct, Enum => JsonSerializer.Serialize(value, StromJson.Options)[1..^1];
    internal static DateTimeOffset Moment(JsonElement e, string name) => e.GetProperty(name).Deserialize<DateTimeOffset>(StromJson.Options);
    private static T Named<T>(JsonElement e) => e.Deserialize<T>(StromJson.Options)!;
    private static Uuid? Id(JsonElement e, string name) => e.GetProperty(name).GetString() is { } id ? Uuid.Parse(id) : null;
}

/// <summary>A stored commit, with the request that made it.</summary>
/// <param name="Sequence">Its number. Entries with the same number are parts of one commit that did not fit on a page.</param>
/// <param name="Account">Null: it was made for the server itself.</param>
/// <param name="Action">The action whose handler made it. Null: there was none, or the reader may not read about its node.</param>
/// <param name="Request">Null: no request made it, or its record is not in the log.</param>
public sealed record CommitEntry(DateTimeOffset Time, bool More, long Sequence, Uuid? Account, bool AsServer, ActionCall? Action, IReadOnlyList<LoggedChange> Changes, LoggedRequest? Request) : LogEntry(Time, More)
{
    private protected override string Kind => "commit";

    private protected override void WriteTo(Utf8JsonWriter w)
    {
        WriteAccount(w, Account);
        w.WriteNumber("sequence", Sequence);
        w.WriteBoolean("as_server", AsServer);
        if (Action is { } action)
        {
            w.WriteString("action", action.Name);
            w.WriteString("node", action.Node.ToString());
        }
        w.WriteStartArray("changes");
        foreach (var change in Changes)
            change.WriteTo(w);
        w.WriteEndArray();
        Request?.WriteTo(w);
    }
}

/// <summary>A request that stored no commit.</summary>
/// <param name="Refused">Null: it succeeded.</param>
public sealed record RequestEntry(DateTimeOffset Time, bool More, Uuid Account, LoggedRequest Request, LoggedRefusal? Refused) : LogEntry(Time, More)
{
    private protected override string Kind => "request";

    private protected override void WriteTo(Utf8JsonWriter w)
    {
        WriteAccount(w, Account);
        Request.WriteTo(w);
        if (Refused is not { } refused)
            return;
        w.WriteStartObject("refused");
        w.WriteString("why", refused.Why);
        w.WriteString("name", refused.Name);
        w.WriteEndObject();
    }
}

/// <param name="Account">Null: no account has the login.</param>
/// <param name="Count">Of a throttled one: the count that throttled it (L5).</param>
public sealed record SignInEntry(DateTimeOffset Time, bool More, Uuid? Account, IPAddress Address, string? Login, SignInOutcome Outcome, SignInCount? Count) : LogEntry(Time, More)
{
    private protected override string Kind => "sign_in";

    private protected override void WriteTo(Utf8JsonWriter w)
    {
        WriteAccount(w, Account);
        w.WriteString("address", Address.ToString());
        if (Login is not null)
            w.WriteString("login", Login);
        w.WriteString("outcome", Text(Outcome));
        if (Count is { } count)
            w.WriteString("count", Text(count));
    }
}

/// <summary>Records that could not be stored.</summary>
public sealed record GapEntry(DateTimeOffset Time, bool More, DateTimeOffset Until, long Lost) : LogEntry(Time, More)
{
    private protected override string Kind => "gap";

    private protected override void WriteTo(Utf8JsonWriter w)
    {
        w.WriteString("until", Text(Until));
        w.WriteNumber("lost", Lost);
    }
}

/// <param name="Json">The request as its record holds it (G12), without what the reader may not read. Null: the record holds only its size.</param>
public sealed record LoggedRequest(DateTimeOffset Arrived, IPAddress Address, string? Json, int Size)
{
    internal static LoggedRequest Of(JsonElement e) => new(LogEntry.Moment(e, "arrived"), IPAddress.Parse(e.GetProperty("address").GetString()!), e.TryGetProperty("request", out var request) ? request.GetRawText() : null, e.GetProperty("size").GetInt32());

    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteString("arrived", LogEntry.Text(Arrived));
        w.WriteString("address", Address.ToString());
        if (Json is not null)
        {
            w.WritePropertyName("request");
            w.WriteRawValue(Json, skipInputValidation: true);
        }
        w.WriteNumber("size", Size);
    }
}

/// <param name="Why">As the Gateway sent it: <c>forbidden</c>, <c>cancelled</c>, ...</param>
public sealed record LoggedRefusal(string Why, string Name);

/// <summary>A cell that a commit changed: what it held before and after, as JSON, or null for nothing. A secret is <c>true</c>.</summary>
/// <param name="IsWithheld">The entry does not say what it held (Audit's E8).</param>
public sealed record LoggedChange(Uuid Node, string Property, string? Key, string? Before, string? After, bool IsWithheld = false)
{
    internal static LoggedChange Of(JsonElement e) => new(Uuid.Parse(e[0].GetString()!), e[1].GetString()!, e[2].GetString(), JsonAt(e, 3), JsonAt(e, 4), e.GetArrayLength() == 3);

    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartArray();
        w.WriteStringValue(Node.ToString());
        w.WriteStringValue(Property);
        w.WriteStringValue(Key);
        if (!IsWithheld)
        {
            WriteJson(Before);
            WriteJson(After);
        }
        w.WriteEndArray();

        void WriteJson(string? json)
        {
            if (json is null)
                w.WriteNullValue();
            else
                w.WriteRawValue(json, skipInputValidation: true);
        }
    }

    private static string? JsonAt(JsonElement e, int i) => i < e.GetArrayLength() && e[i].ValueKind != JsonValueKind.Null ? e[i].GetRawText() : null;
}
