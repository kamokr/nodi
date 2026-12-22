using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Strom.Tests.Cctv;

namespace Strom.Tests;

internal enum Mood { Calm, [Display(Name = "Very busy")] VeryBusy, [JsonStringEnumMemberName("odd")] Odd }

internal sealed record Zone(string Name, ImmutableArray<Zone> Zones);
internal sealed record Chain(Link? Next);
internal sealed record Link(Chain Chain, int Number, Link? Other);

/// <summary>A record with a member of every single type, and records and arrays of them, also of its own type.</summary>
internal sealed record Everything(
    string S, bool B, byte B8, sbyte S8, short S16, ushort U16, int I32, uint U32, long I64, ulong U64, float F, double D, decimal M,
    DateOnly Day, TimeOnly Time, DateTimeOffset At, TimeSpan For, Uuid Id, Mood Mood, string? Maybe, int? Count, ImmutableArray<int> Counts, ImmutableArray<Mood>? Moods,
    Zone Zone, Chain Chain, ImmutableArray<ImmutableArray<string>> Grid, Tag? Tag);

/// <summary>A module with a property of every value type, a map, and a list with values.</summary>
internal static class Kinds
{
    public static readonly Property<string> S = new("Kinds.S");
    public static readonly Property<bool> B = new("Kinds.B");
    public static readonly Property<byte> B8 = new("Kinds.B8");
    public static readonly Property<sbyte> S8 = new("Kinds.S8");
    public static readonly Property<short> S16 = new("Kinds.S16");
    public static readonly Property<ushort> U16 = new("Kinds.U16");
    public static readonly Property<int> I32 = new("Kinds.I32");
    public static readonly Property<uint> U32 = new("Kinds.U32");
    public static readonly Property<long> I64 = new("Kinds.I64");
    public static readonly Property<ulong> U64 = new("Kinds.U64");
    public static readonly Property<float> F = new("Kinds.F");
    public static readonly Property<double> D = new("Kinds.D");
    public static readonly Property<decimal> M = new("Kinds.M");
    public static readonly Property<DateOnly> Day = new("Kinds.Day");
    public static readonly Property<TimeOnly> Time = new("Kinds.Time");
    public static readonly Property<DateTimeOffset> At = new("Kinds.At");
    public static readonly Property<TimeSpan> For = new("Kinds.For");
    public static readonly Property<Uuid> Id = new("Kinds.Id");
    public static readonly Property<Secret> Pin = new("Kinds.Pin");
    public static readonly Property<Mood> Mood = new("Kinds.Mood");
    public static readonly Property<Mood> Chosen = new("Kinds.Chosen") { Choices = [Tests.Mood.Calm, Tests.Mood.Odd] };
    public static readonly Property<Everything> All = new("Kinds.All");
    public static readonly Property<ImmutableArray<Zone>> Zones = new("Kinds.Zones");
    public static readonly Map<Everything> Many = new("Kinds.Many");
    public static readonly Refs<Zone> Zoned = new("Kinds.Zoned") { To = () => [Channel] };

    public static readonly NodeType Box = new("Kinds.Box")
    {
        Under = () => [Core.Ambit], Read = LiveView, Manage = Management,
        Properties = [Core.Name, S, B, B8, S8, S16, U16, I32, U32, I64, U64, F, D, M, Day, Time, At, For, Id, Pin, Mood, Chosen, All, Zones, Many, Zoned],
    };

    public static void LoadInto(Server server) => server.Load(new Module("Kinds") { Types = [Box] });
}

/// <summary>Random values that fit a value type, made from the description alone.</summary>
internal static class RandomValues
{
    /// <summary>JSON of each single type, with its extremes.</summary>
    public static readonly Dictionary<string, string[]> Samples = new()
    {
        ["string"] = ["\"\"", "\"Gate 1\"", "\"ž😀 \\\"\\\\\\n\""], ["secret"] = ["\"hush\""], ["bool"] = ["true", "false"], ["uuid"] = [$"\"{Core.RootId}\""],
        ["byte"] = ["0", "255"], ["sbyte"] = ["-128", "127"], ["short"] = ["-32768", "32767"], ["ushort"] = ["0", "65535"], ["int"] = ["-2147483648", "2147483647", "7"], ["uint"] = ["0", "4294967295"],
        ["long"] = ["-9223372036854775808", "9223372036854775807"], ["ulong"] = ["0", "18446744073709551615"], ["float"] = ["3.4028235E+38", "-0.1", "1E-45"], ["double"] = ["1.7976931348623157E+308", "0.1", "5E-324"],
        ["decimal"] = ["79228162514264337593543950335", "1.00", "-0.0000000000000000000000000001"], ["date_only"] = ["\"0001-01-01\"", "\"9999-12-31\""], ["time_only"] = ["\"14:30:00\"", "\"23:59:59.9999999\""],
        ["date_time_offset"] = ["\"2026-12-04T14:30:00+01:00\"", "\"2026-12-04T14:30:00.1234567-11:30\""], ["time_span"] = ["\"1.02:03:04.5000000\"", "\"-00:00:01\"", "\"10675199.02:48:05.4775807\""],
    };

    /// <param name="around">The members of the records around the value, the innermost first.</param>
    /// <param name="depth">In how many records and arrays the value is. Far down, arrays are empty and what can be null is null.</param>
    public static JsonNode AnyOf(JsonNode type, ImmutableStack<JsonArray> around, Random random, int depth = 0)
    {
        if (type is JsonValue single)
            return JsonNode.Parse(Randomly.Pick(random, Samples[(string)single!]))!;
        if (type["enum"] is { } members)
            return Randomly.Pick(random, members.AsArray())!["name"]!.DeepClone();
        if (type["array"] is { } element)
            return new JsonArray([.. Enumerable.Range(0, depth > 4 ? 0 : random.Next(3)).Select(_ => AnyOf(element, around, random, depth + 1))]);
        var (record, outside) = RecordOf(type, around);
        return new JsonObject(record.Select(m => KeyValuePair.Create((string)m!["name"]!,
            m["nullable"] is not null && (depth > 4 || random.Next(3) == 0) ? null : AnyOf(m["value_type"]!, outside.Push(record), random, depth + 1))));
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
