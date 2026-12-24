using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Nodi;

/// <summary>
/// A request as its record holds it (G12), and which nodes it concerns (Audit's E6): each write belongs to its node, an
/// invocation to the node of the action, a download to the node that holds the file, and a search of the log to the node and to the
/// account that it looks for. Shortening a record can replace an id by its size: what then belongs to an unknown node belongs to the root (E7).
/// </summary>
internal sealed class RecordedRequest : IDisposable
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly JsonDocument _document;
    private readonly Dictionary<Uuid, Uuid> _created = [];   // the parents of the nodes that it creates
    private readonly JsonElement[] _writes = [];

    private RecordedRequest(JsonDocument document)
    {
        _document = document;
        if (!Request.TryGetProperty("writes", out var writes))
            return;
        _writes = [.. writes.EnumerateArray()];
        foreach (var write in _writes)
        {
            if (Id(write, "parent") is { } parent && Id(write, "node") is { } node)
                _created.TryAdd(node, parent);
        }
    }

    /// <returns>Null: the record holds only the size of the request.</returns>
    public static RecordedRequest? Of(string? json) => json is null ? null : new(JsonDocument.Parse(json));

    private JsonElement Request => _document.RootElement;

    /// <summary>The nodes to which its parts belong.</summary>
    public IReadOnlyCollection<Uuid> Owners()
        => [.. _writes.Select(OwnerOf).Concat(Request.EnumerateObject().Where(IsPart).Select(m => IdOf(m.Value))).Distinct()];

    /// <summary>What a reader reads of it: the parts that belong to nodes about which they may read, with the values that E8 allows.</summary>
    public string Shown(Schema schema, Func<Uuid, bool> reads)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            var action = Request.TryGetProperty("action", out var name) && name.ValueKind == JsonValueKind.String ? schema.FindAction(name.GetString()!) : null;
            var invoked = Request.TryGetProperty("action", out _);
            var downloaded = Request.TryGetProperty("op", out var op) && op is { ValueKind: JsonValueKind.String } && op.ValueEquals("download");
            var hidden = (invoked || downloaded) && !(Request.TryGetProperty("node", out var node) && reads(IdOf(node)));
            w.WriteStartObject();
            foreach (var member in Request.EnumerateObject())
            {
                if (hidden ? member.Name is "node" or "action" or "arguments" or "property" or "file" or "value" : IsPart(member) && !reads(IdOf(member.Value)))
                    continue;
                w.WritePropertyName(member.Name);
                if (member.Name == "writes")
                {
                    w.WriteStartArray();
                    foreach (var write in _writes.Where(w => reads(OwnerOf(w))))
                        WriteWrite(write);
                    w.WriteEndArray();
                }
                else if (invoked && member is { Name: "arguments", Value.ValueKind: JsonValueKind.Object })
                    WriteValues(member.Value, name => action?.Arguments.FirstOrDefault(p => p.Name == name) is { } argument && argument is not Valued<Secret> && !schema.IsUnread(name));
                else
                    WriteValue(member.Value, !downloaded || member.Name != "value" || IsOfLogged(Request));
            }
            w.WriteEndObject();

            void WriteWrite(JsonElement write)
            {
                var ofProperty = IsOfLogged(write);
                w.WriteStartObject();
                foreach (var field in write.EnumerateObject())
                {
                    w.WritePropertyName(field.Name);
                    if (field is { Name: "values", Value.ValueKind: JsonValueKind.Object })
                        WriteValues(field.Value, IsLogged);
                    else
                        WriteValue(field.Value, field.Name != "value" || ofProperty);
                }
                w.WriteEndObject();
            }

            void WriteValues(JsonElement values, Func<string, bool> isLogged)
            {
                w.WriteStartObject();
                foreach (var value in values.EnumerateObject())
                {
                    w.WritePropertyName(value.Name);
                    WriteValue(value.Value, isLogged(value.Name));
                }
                w.WriteEndObject();
            }

            void WriteValue(JsonElement value, bool isLogged)
            {
                if (isLogged || value.ValueKind == JsonValueKind.Null)
                    value.WriteTo(w);
                else
                    w.WriteBooleanValue(true);
            }
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);

        bool IsLogged(string property) => schema.InLog(property) == LoggedAs.Value;
        bool IsOfLogged(JsonElement of) => of.TryGetProperty("property", out var p) && p.ValueKind == JsonValueKind.String && IsLogged(p.GetString()!);
    }

    public void Dispose() => _document.Dispose();

    /// <summary>The members of an invocation, of a download and of a search that name a node to which it belongs.</summary>
    private static bool IsPart(JsonProperty member) => member.Name is "node" or "account";

    /// <summary>A write to a node that the request creates belongs to the parent of that node.</summary>
    private Uuid OwnerOf(JsonElement write)
    {
        var owner = Id(write, "node") ?? Core.RootId;
        for (var step = 0; step <= _created.Count && _created.TryGetValue(owner, out var parent); step++)   // no further, in case they are each other's parents
            owner = parent;
        return owner;
    }

    private static Uuid IdOf(JsonElement value) => value.ValueKind == JsonValueKind.String && Uuid.TryParse(value.GetString()!, out var id) ? id : Core.RootId;
    private static Uuid? Id(JsonElement e, string name) => e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Uuid.TryParse(value.GetString()!, out var id) ? id : null;
}
