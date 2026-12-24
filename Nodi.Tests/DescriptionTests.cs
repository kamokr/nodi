using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Two members have the same value, and so the same name in JSON. The order is not that of the values.</summary>
internal enum Codec { H265 = 2, [Display(Name = "H.264")] H264 = 1, AVC = 1, [JsonStringEnumMemberName("MJPEG")] MotionJPEG = 0 }

internal sealed record Zone(string Name, ImmutableArray<Zone> Zones);
internal sealed record Chain(Link? Next);
internal sealed record Link(Chain Chain, int Number, Link? Other);

/// <summary>Its members have display names from a parameter, from a property, and derived ones.</summary>
internal sealed record Camera([Display(Name = "Address of the camera")] [property: Display(Description = "A name or an IP address")] string HostName, [property: Display(Name = "TCP port")] int? Port, Codec Codec)
{
    [Display(Name = "Stream URL")] public string? Stream { get; init; }
    public string RTSPAddress => $"rtsp://{HostName}";
    public string? Alias => null;
    [JsonIgnore] public Codec Unused => Codec;
}

internal sealed record Everything(
    string S, bool B, byte B8, sbyte S8, short S16, ushort U16, int I32, uint U32, long I64, ulong U64, float F, double D, decimal M,
    DateOnly Day, TimeOnly Time, DateTimeOffset At, TimeSpan For, Uuid Id, Codec Codec, string? Maybe, int? Count, ImmutableArray<int> Counts, ImmutableArray<Codec>? Codecs,
    Position Position, Position? Other, Zone Zone, Chain Chain, ImmutableArray<ImmutableArray<string>> Grid, Tag? Tag, [param: DisallowNull] string? NeverNull, [param: DisallowNull] int? NeverNullEither)
{
    [AllowNull] public string NeverNullWhenRead { get; init; } = "";
}

/// <summary>A module with every shape and every setting, and another one that extends it.</summary>
internal static class Plan
{
    public const string Pin = "a secret that no client learns";

    public static readonly Permission Look = new("Plan.Look"), Draw = new("Plan.Draw", Look) { DisplayName = "Draw plans" };

    public static readonly Property<string> Code = new("Plan.Code") { Required = true, MaxLength = 8, Pattern = @"[A-Z]+\d*", Initial = "NEW", DisplayName = "Short code" };
    public static readonly Property<decimal> Scale = new("Plan.Scale") { Read = Permission.Self, Write = Permission.Nobody, Memory = true, Min = 0.10m, Max = 100, InitialFrom = _ => 1 };
    public static readonly Property<Kind> Mode = new("Plan.Mode") { Choices = [Kind.OnMotion, Kind.H265Plus] };
    public static readonly Property<Secret> Key = new("Plan.Key") { MaxLength = 64, Initial = new Secret(Pin) };
    public static readonly Map<TimeSpan> Delays = new("Plan.Delays") { Required = true, MaxCount = 3, Min = TimeSpan.Zero };
    public static readonly Ref Of = new("Plan.Of") { Essential = true, Needs = Draw, To = () => [Core.Ambit, Sheet!] };
    public static readonly Refs Shown = new("Plan.Shown") { MaxCount = 5 };
    public static readonly Refs<int> Placed = new("Plan.Placed") { Write = Look, To = () => [Note!], Max = 9 };

    public static readonly Property<int> Copies = new("Plan.Copies") { Required = true, Initial = 1, Min = 1, Read = Look, Write = Look, Memory = true };
    public static readonly Ref On = new("Plan.On") { Needs = Draw };
    public static readonly NodeAction Print = new("Plan.Print", Look)
    {
        DisplayName = "Print out", When = [Mode.Is(Kind.Off, Kind.H265Plus), Code.Is("A \"1\"")], Arguments = [Copies, Shown, On, Key], Results = [Copies, On], AsServer = true,
    };
    public static readonly Signal Torn = new("Plan.Torn", Draw) { DisplayName = "Torn up", Payload = [Scale, On] };

    public static readonly NodeType Sheet = new("Plan.Sheet")
    {
        Under = () => [Core.Ambit, Sheet!], Read = Look, Manage = Draw, Properties = [Core.Name with { DisplayName = "Title", MaxLength = null, Read = null }, Code, Scale, Mode, Key, Delays, Of, Shown, Placed],
        Rules = [new Rule("Plan.Tidy", "has no overlaps", _ => 0)], Actions = [Print], Signals = [Torn],
    };
    public static readonly NodeType Note = new("Plan.Note") { DisplayName = "Sticky note", Under = () => [Sheet], Manage = Draw, Memory = true };

    /// <summary>The notes come first, so that the order is that of the module.</summary>
    public static readonly Module Module = new("Plan") { Permissions = [Look, Draw], Types = [Note, Sheet] };

    public static readonly Permission Sign = new("Extra.Sign");
    public static readonly Property<bool> Signed = new("Extra.Signed"), Final = new("Extra.Final") { Read = Permission.Anyone, Write = Draw };
    public static readonly Ref By = new("Extra.By");
    public static readonly NodeAction Countersign = new("Extra.Countersign", Sign) { Audit = false };   // which only the server uses
    public static readonly Signal Released = new("Extra.Released", Sign);
    public static readonly Module Extra = new("Extra")
    {
        Permissions = [Sign],
        Extensions = [new Extension(Sheet) { Read = Look, Manage = Sign, Properties = [Signed, Final, By], Rules = [new Rule("Extra.SignedOnce", "is signed once", _ => 0)], Actions = [Countersign], Signals = [Released] }],
    };
}

/// <summary>The description from which clients learn what the loaded modules declare (T1 to T4 of the document on type descriptions).</summary>
[TestClass]
public sealed class DescriptionTests
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Described(params Module[] modules)
    {
        var schema = Schema.Of(modules);
        Assert.IsEmpty(schema.NotLoaded, string.Join("\n", schema.NotLoaded.SelectMany(n => n.Problems)));
        return JsonNode.Parse(schema.ToJson())!.AsObject();
    }

    [TestMethod]
    public void It_holds_what_modules_declare_and_nothing_else()
    {
        var described = Described(Plan.Module, Plan.Extra);
        CollectionAssert.AreEqual(new[] { "permissions", "types" }, described.Select(m => m.Key).ToList());
        string[] OfNodi(string list) => [.. described[list]!.AsArray().Select(d => (string)d!["name"]!).TakeWhile(n => n.StartsWith("Nodi.", StringComparison.Ordinal))];
        CollectionAssert.AreEqual(new[] { "Nodi.ManageAmbits", "Nodi.SeeAccess", "Nodi.ManageRoles", "Nodi.ManageAccounts", "Nodi.ManageAccess", "Nodi.Audit" }, OfNodi("permissions"));
        CollectionAssert.AreEqual(new[] { "Nodi.Root", "Nodi.Ambit", "Nodi.Role", "Nodi.Account" }, OfNodi("types"));

        Same("""
            [{"name": "Plan.Look", "display_name": "Look", "implies": []},
             {"name": "Plan.Draw", "display_name": "Draw plans", "implies": ["Plan.Look"]},
             {"name": "Extra.Sign", "display_name": "Sign", "implies": []}]
            """, OfModules("permissions"));
        Same("""
            [{"name": "Plan.Note", "display_name": "Sticky note", "under": ["Plan.Sheet"], "manage": "Plan.Draw", "memory": true, "properties": [], "rules": [], "actions": [], "signals": []},
             {"name": "Plan.Sheet", "display_name": "Sheet", "under": ["Nodi.Ambit", "Plan.Sheet"], "manage": "Plan.Draw",
              "properties": [
                {"name": "Nodi.Name", "display_name": "Title", "shape": "property", "value_type": "string", "read": "Plan.Look", "write": "Plan.Draw", "required": true},
                {"name": "Plan.Code", "display_name": "Short code", "shape": "property", "value_type": "string", "read": "Plan.Look", "write": "Plan.Draw", "required": true, "max_length": 8, "pattern": "[A-Z]+\\d*"},
                {"name": "Plan.Scale", "display_name": "Scale", "shape": "property", "value_type": "decimal", "read": "Nodi.Self", "write": "Nodi.Nobody", "memory": true, "min": 0.10, "max": 100},
                {"name": "Plan.Mode", "display_name": "Mode", "shape": "property", "value_type": {"enum": [{"name": "off", "display_name": "Off"}, {"name": "on_motion", "display_name": "On motion"},
                  {"name": "ip_camera", "display_name": "IP camera"}, {"name": "level2", "display_name": "Level 2"}, {"name": "H.265+", "display_name": "H 265 plus"}]},
                 "read": "Plan.Look", "write": "Plan.Draw", "choices": ["on_motion", "H.265+"]},
                {"name": "Plan.Key", "display_name": "Key", "shape": "property", "value_type": "secret", "read": "Plan.Look", "write": "Plan.Draw", "max_length": 64},
                {"name": "Plan.Delays", "display_name": "Delays", "shape": "map", "value_type": "time_span", "read": "Plan.Look", "write": "Plan.Draw", "required": true, "min": "00:00:00", "max_count": 3},
                {"name": "Plan.Of", "display_name": "Of", "shape": "ref", "read": "Plan.Look", "write": "Plan.Draw", "needs": "Plan.Draw", "to": ["Nodi.Ambit", "Plan.Sheet"], "essential": true},
                {"name": "Plan.Shown", "display_name": "Shown", "shape": "refs", "read": "Plan.Look", "write": "Plan.Draw", "needs": "Nodi.Anyone", "max_count": 5},
                {"name": "Plan.Placed", "display_name": "Placed", "shape": "refs", "value_type": "int", "read": "Plan.Look", "write": "Plan.Look", "needs": "Nodi.Anyone", "to": ["Plan.Note"], "max": 9, "max_count": 10000},
                {"name": "Extra.Signed", "display_name": "Signed", "shape": "property", "value_type": "bool", "read": "Plan.Look", "write": "Extra.Sign"},
                {"name": "Extra.Final", "display_name": "Final", "shape": "property", "value_type": "bool", "read": "Nodi.Anyone", "write": "Plan.Draw"},
                {"name": "Extra.By", "display_name": "By", "shape": "ref", "read": "Plan.Look", "write": "Extra.Sign", "needs": "Nodi.Anyone"}],
              "rules": [{"name": "Plan.Tidy", "text": "has no overlaps"}, {"name": "Extra.SignedOnce", "text": "is signed once"}],
              "actions": [
                {"name": "Plan.Print", "display_name": "Print out", "permission": "Plan.Look",
                 "when": [{"property": "Plan.Mode", "values": ["off", "H.265+"]}, {"property": "Plan.Code", "values": ["A \"1\""]}],
                 "arguments": [
                   {"name": "Plan.Copies", "display_name": "Copies", "shape": "property", "value_type": "int", "required": true, "min": 1},
                   {"name": "Plan.Shown", "display_name": "Shown", "shape": "refs", "needs": "Plan.Look", "max_count": 5},
                   {"name": "Plan.On", "display_name": "On", "shape": "ref", "needs": "Plan.Draw"},
                   {"name": "Plan.Key", "display_name": "Key", "shape": "property", "value_type": "secret", "max_length": 64}],
                 "results": [
                   {"name": "Plan.Copies", "display_name": "Copies", "shape": "property", "value_type": "int", "required": true, "min": 1},
                   {"name": "Plan.On", "display_name": "On", "shape": "ref"}]},
                {"name": "Extra.Countersign", "display_name": "Countersign", "permission": "Extra.Sign", "when": [], "arguments": [], "results": []}],
              "signals": [
                {"name": "Plan.Torn", "display_name": "Torn up", "permission": "Plan.Draw",
                 "payload": [
                   {"name": "Plan.Scale", "display_name": "Scale", "shape": "property", "value_type": "decimal", "min": 0.10, "max": 100},
                   {"name": "Plan.On", "display_name": "On", "shape": "ref"}]},
                {"name": "Extra.Released", "display_name": "Released", "permission": "Extra.Sign", "payload": []}]}]
            """, OfModules("types"));
        Assert.DoesNotContain(Plan.Pin, described.ToJsonString(Relaxed), "an initial value that is a secret");

        JsonArray OfModules(string list) => [.. described[list]!.AsArray().Skip(OfNodi(list).Length).Select(d => d!.DeepClone())];
    }

    /// <summary>With the members in the same order, too.</summary>
    private static void Same(string expected, JsonNode described)
    {
        static string Lines(JsonNode node) => node.ToJsonString(Relaxed).Replace("{\"name\"", "\n{\"name\"");
        Assert.AreEqual(Lines(JsonNode.Parse(expected)!), Lines(described));
    }

    private static JsonNode ValueTypeOf(Property property)
        => Described(new Module("X") { Types = [new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = [property] }] })["types"]!.AsArray()[^1]!["properties"]![0]!["value_type"]!;

    [TestMethod]
    public void A_property_that_holds_files_is_described_with_their_largest_size_and_types_and_not_with_what_is_recorded()
    {
        var files = new Module("X") { Types = [new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = [new Property<FileRef>("X.A"), new Map<FileRef>("X.B") { MaxSize = 5L << 30, Accept = ["image/*", "application/pdf"], AuditDownloads = true }] }] };
        Same("""
            [{"name": "X.A", "display_name": "A", "shape": "property", "value_type": "file", "read": "Nodi.Anyone", "write": "Nodi.ManageAmbits", "max_size": 16777216},
             {"name": "X.B", "display_name": "B", "shape": "map", "value_type": "file", "read": "Nodi.Anyone", "write": "Nodi.ManageAmbits", "max_size": 5368709120, "accept": ["image/*", "application/pdf"], "max_count": 10000}]
            """, Described(files)["types"]!.AsArray()[^1]!["properties"]!);
    }

    [TestMethod]
    public void A_type_of_value_is_described_in_one_of_five_forms()
    {
        foreach (var (property, valueType) in new (Property, string)[]
        {
            (new Property<string>("X.A"), "\"string\""), (new Property<bool>("X.A"), "\"bool\""), (new Property<byte>("X.A"), "\"byte\""), (new Property<sbyte>("X.A"), "\"sbyte\""),
            (new Property<short>("X.A"), "\"short\""), (new Property<ushort>("X.A"), "\"ushort\""), (new Property<int>("X.A"), "\"int\""), (new Property<uint>("X.A"), "\"uint\""),
            (new Property<long>("X.A"), "\"long\""), (new Property<ulong>("X.A"), "\"ulong\""), (new Property<float>("X.A"), "\"float\""), (new Property<double>("X.A"), "\"double\""),
            (new Property<decimal>("X.A"), "\"decimal\""), (new Property<DateOnly>("X.A"), "\"date_only\""), (new Property<TimeOnly>("X.A"), "\"time_only\""),
            (new Property<DateTimeOffset>("X.A"), "\"date_time_offset\""), (new Property<TimeSpan>("X.A"), "\"time_span\""), (new Property<Uuid>("X.A"), "\"uuid\""), (new Property<Secret>("X.A"), "\"secret\""), (new Property<FileRef>("X.A"), "\"file\""),
            (new Property<Codec>("X.A"), """{"enum": [{"name": "h265", "display_name": "H 265"}, {"name": "h264", "display_name": "H.264"}, {"name": "MJPEG", "display_name": "Motion JPEG"}]}"""),
            (new Property<ImmutableArray<ImmutableArray<int>>>("X.A"), """{"array": {"array": "int"}}"""),
            (new Property<Tag>("X.A"), """
                {"record": [{"name": "value", "display_name": "Value", "value_type": "string", "nullable": true},
                            {"name": "description", "display_name": "Description", "value_type": "string", "nullable": true}]}
                """),
            (new Property<Zone>("X.A"), """
                {"record": [{"name": "name", "display_name": "Name", "value_type": "string"},
                            {"name": "zones", "display_name": "Zones", "value_type": {"array": {"enclosing": 1}}}]}
                """),
            (new Property<Chain>("X.A"), """
                {"record": [{"name": "next", "display_name": "Next", "value_type": {"record": [
                              {"name": "chain", "display_name": "Chain", "value_type": {"enclosing": 2}},
                              {"name": "number", "display_name": "Number", "value_type": "int"},
                              {"name": "other", "display_name": "Other", "value_type": {"enclosing": 1}, "nullable": true}]}, "nullable": true}]}
                """),
            (new Property<Camera>("X.A"), """
                {"record": [{"name": "host_name", "display_name": "Address of the camera", "value_type": "string"},
                            {"name": "port", "display_name": "TCP port", "value_type": "int", "nullable": true},
                            {"name": "codec", "display_name": "Codec", "value_type": {"enum": [{"name": "h265", "display_name": "H 265"}, {"name": "h264", "display_name": "H.264"}, {"name": "MJPEG", "display_name": "Motion JPEG"}]}},
                            {"name": "stream", "display_name": "Stream URL", "value_type": "string", "nullable": true},
                            {"name": "rtsp_address", "display_name": "RTSP address", "value_type": "string"},
                            {"name": "alias", "display_name": "Alias", "value_type": "string", "nullable": true}]}
                """),
            (new Property<Area>("X.A"), """
                {"record": [{"name": "width", "display_name": "Width", "value_type": "int"},
                            {"name": "H", "display_name": "Height", "value_type": "int"},
                            {"name": "size", "display_name": "Size", "value_type": "int"}]}
                """),
            (new Property<Derived>("X.A"), """
                {"record": [{"name": "c", "display_name": "C", "value_type": "int"},
                            {"name": "d", "display_name": "D", "value_type": "int"},
                            {"name": "a", "display_name": "A", "value_type": "int"},
                            {"name": "b", "display_name": "B", "value_type": "int"}]}
                """),
        })
            Same(valueType, ValueTypeOf(property));
    }

    [TestMethod]
    public void The_server_accepts_every_value_that_fits_a_value_type_and_null_only_where_it_is_nullable()
    {
        var property = new Property<Everything>("X.A");
        var (type, random, refused) = (ValueTypeOf(property), new Random(7), 0);
        for (var i = 0; i < 3_000; i++)
        {
            var held = JsonNode.Parse(property.ReadStrictly(AnyOf(type, [], random).ToJsonString()).Json!)!;
            var (at, key, nullable) = Randomly.Pick(random, Places(type, held, []));
            if (key is int index)
                at[index] = null;
            else
                at[(string)key] = null;
            var json = held.ToJsonString();
            if (nullable)
                property.ReadStrictly(json);
            else
                Assert.AreEqual("Nodi.NoValue", Assert.ThrowsExactly<Refused>(() => property.ReadStrictly(json), json).Name);
            refused += nullable ? 0 : 1;
        }
        Assert.IsInRange(500, 2_900, refused);
    }

    /// <summary>JSON of each single type, with its extremes.</summary>
    private static readonly Dictionary<string, string[]> Samples = new()
    {
        ["string"] = ["\"\"", "\"Gate 1\"", "\"ž😀 \\\"\\\\\\n\""], ["secret"] = ["\"hush\""], ["bool"] = ["true", "false"], ["uuid"] = [$"\"{Core.RootId}\""],
        ["byte"] = ["0", "255"], ["sbyte"] = ["-128", "127"], ["short"] = ["-32768", "32767"], ["ushort"] = ["0", "65535"], ["int"] = ["-2147483648", "2147483647"], ["uint"] = ["0", "4294967295"],
        ["long"] = ["-9223372036854775808", "9223372036854775807"], ["ulong"] = ["0", "18446744073709551615"], ["float"] = ["3.4028235E+38", "-0.1", "1E-45"], ["double"] = ["1.7976931348623157E+308", "0.1", "5E-324"],
        ["decimal"] = ["79228162514264337593543950335", "1.00", "-0.0000000000000000000000000001"], ["date_only"] = ["\"0001-01-01\"", "\"9999-12-31\""], ["time_only"] = ["\"14:30:00\"", "\"23:59:59.9999999\""],
        ["date_time_offset"] = ["\"2026-12-04T14:30:00+01:00\"", "\"2026-12-04T14:30:00.1234567-11:30\""], ["time_span"] = ["\"1.02:03:04.5000000\"", "\"-00:00:01\"", "\"10675199.02:48:05.4775807\""],
    };

    /// <summary>A random value that fits a value type, made from the description alone.</summary>
    /// <param name="around">The records around the value, the innermost first.</param>
    /// <param name="depth">In how many records and arrays the value is. Far down, arrays are empty and what can be null is null.</param>
    internal static JsonNode AnyOf(JsonNode type, ImmutableStack<JsonArray> around, Random random, int depth = 0)
    {
        if (type is JsonValue single)
            return JsonNode.Parse(Randomly.Pick(random, Samples[(string)single!]))!;
        if (type["enum"] is { } members)
            return Randomly.Pick(random, members.AsArray())!["name"]!.DeepClone();
        if (type["array"] is { } element)
            return new JsonArray([.. Enumerable.Range(0, depth > 4 ? 0 : random.Next(3)).Select(_ => AnyOf(element, around, random, depth + 1))]);
        var (record, outside) = RecordOf(type, around);
        return new JsonObject(record.OrderBy(_ => random.Next()).Select(m => KeyValuePair.Create((string)m!["name"]!,
            m["nullable"] is not null && (depth > 4 || random.Next(3) == 0) ? null : AnyOf(m["value_type"]!, outside.Push(record), random, depth + 1))));
    }

    /// <summary>The places inside a value that the server serialized, and whether each can be null. The value has the members that its value type lists, in their order.</summary>
    private static IEnumerable<(JsonNode In, object At, bool Nullable)> Places(JsonNode type, JsonNode value, ImmutableStack<JsonArray> around)
    {
        if (type is JsonValue || type["enum"] is not null)
            return [];
        if (type["array"] is { } element)
            return value.AsArray().SelectMany((e, i) => Places(element, e!, around).Prepend((value, i, false)));
        var (record, outside) = RecordOf(type, around);
        CollectionAssert.AreEqual(record.Select(m => (string)m!["name"]!).ToList(), value.AsObject().Select(m => m.Key).ToList());
        return record.SelectMany(m => (value[(string)m!["name"]!] is { } held ? Places(m["value_type"]!, held, outside.Push(record)) : []).Prepend((value, (string)m["name"]!, m["nullable"] is not null)));
    }

    /// <summary>The members of a <c>record</c>, or of the one that <c>enclosing</c> refers to, and the records around it.</summary>
    private static (JsonArray Members, ImmutableStack<JsonArray> Around) RecordOf(JsonNode type, ImmutableStack<JsonArray> around)
    {
        if (type["record"] is { } members)
            return (members.AsArray(), around);
        for (var up = (int)type["enclosing"]!; up > 1; up--)
            around = around.Pop();
        return (around.Peek(), around.Pop());
    }
}
