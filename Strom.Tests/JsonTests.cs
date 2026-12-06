using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

internal sealed record Place(string City, ImmutableArray<int> Floors);

internal sealed record Address(string HostName, int? Port, Place? Location, ImmutableArray<Place> Others);

internal sealed record Tree(string Label, ImmutableArray<Tree> Children);

/// <summary>A record as it is after it got <see cref="Floor"/>, which has a default.</summary>
internal sealed record Spot(string City, int? Floor = null);

internal enum Kind { Off, OnMotion, IPCamera, Level2 }

/// <summary>How values are written as JSON (W7 to W10 of the document on values and names).</summary>
[TestClass]
public sealed class JsonTests
{
    private const string Integer = @"\A-?\d+\z", Real = @"\A-?\d+(\.\d+)?(E[+-]\d+)?\z";
    private static readonly string[] Pieces = ["a", "Z", "0", " ", "\"", "\\", "/", "\n", "\t", "\0", "\u001f", "\u007f", "é", "ß", "中", "😀", "<", ">", "&", "+", "'", "\u2028", "\uFEFF"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The two halves of 😀, and U+FFFD, which .NET writes in place of a half that stands alone.</summary>
    private const char High = (char)0xD83D, Low = (char)0xDE00, Replacement = (char)0xFFFD;

    /// <summary>Strings in which a half of a surrogate pair stands alone.</summary>
    private static readonly string[] Halves = [$"a{High}", $"{Low}b", $"{Low}{High}", $"{High}{High}{Low}", High.ToString()];

    [TestMethod]
    public void Each_type_of_value_is_written_as_the_table_says()
    {
        Assert.AreEqual("\"Gate\"", Json("Gate"));
        Assert.AreEqual("true", Json(true));
        Assert.AreEqual("8000", Json(8000));
        Assert.AreEqual("0.5", Json(0.5));
        Assert.AreEqual("\"2026-12-04\"", Json(new DateOnly(2026, 12, 4)));
        Assert.AreEqual("\"14:30:00\"", Json(new TimeOnly(14, 30)));
        Assert.AreEqual("\"2026-12-04T14:30:00+01:00\"", Json(new DateTimeOffset(2026, 12, 4, 14, 30, 0, TimeSpan.FromHours(1))));
        Assert.AreEqual("\"1.02:03:04.5000000\"", Json(new TimeSpan(1, 2, 3, 4, 500)));
        Assert.AreEqual("\"on_motion\"", Json(Kind.OnMotion));
        Assert.AreEqual("\"ip_camera\"", Json(Kind.IPCamera));
        Assert.AreEqual("\"Kc4bQK5MSCtgUjvi7aqpak\"", Json(Core.RootId));
        Assert.AreEqual("\"x\"", Json(new Secret("x")));
        Assert.AreEqual("""{"host_name":"10.0.0.8","port":null,"location":null,"others":[]}""", Json(new Address("10.0.0.8", null, null, [])));
        Assert.AreEqual("""["a","b"]""", Json(ImmutableArray.Create("a", "b")));

        Assert.AreEqual("\"é<>&'+\"", Json("é<>&'+"));                // never put into HTML
        Assert.AreEqual("\"\\\"\\\\\\n\"", Json("\"\\\n"));           // what JSON needs
        Assert.AreEqual("\"\\uD83D\\uDE00\"", Json("😀"));            // outside the Basic Multilingual Plane
        Assert.AreEqual("1.0", Json(1.0m));
        Assert.AreEqual("1.00", Json(1.00m));                          // a decimal keeps its scale
        Assert.AreEqual("Strom.NoValue", Assert.ThrowsExactly<Refused>(() => Json(double.NaN)).Name);   // W10
        Assert.AreEqual("Strom.NoValue", Assert.ThrowsExactly<Refused>(() => Json(double.PositiveInfinity)).Name);
    }

    [TestMethod]
    public void A_value_written_read_and_written_again_has_the_same_JSON()
    {
        Each(Text);
        Each(r => r.Next(2) == 0, @"\A(true|false)\z");
        Each(r => (byte)r.Next(256), Integer);
        Each(r => (sbyte)r.Next(-128, 128), Integer);
        Each(r => (short)r.Next(short.MinValue, short.MaxValue + 1), Integer);
        Each(r => (ushort)r.Next(ushort.MaxValue + 1), Integer);
        Each(r => r.Next(int.MinValue, int.MaxValue), Integer);
        Each(r => (uint)r.NextInt64(uint.MaxValue + 1L), Integer);
        Each(r => r.NextInt64(long.MinValue, long.MaxValue), Integer);
        Each(r => (ulong)r.NextInt64(long.MinValue, long.MaxValue), Integer);
        Each(r => new decimal(r.Next(), r.Next(), r.Next(), r.Next(2) == 0, (byte)r.Next(29)), @"\A-?\d+(\.\d+)?\z");
        Each(AnyDouble, Real);
        Each(r => Until(() => BitConverter.Int32BitsToSingle(r.Next(int.MinValue, int.MaxValue)), float.IsFinite), Real);
        Each(r => DateOnly.FromDayNumber(r.Next(DateOnly.MaxValue.DayNumber + 1)), @"\A""\d{4}-\d{2}-\d{2}""\z");
        Each(r => new TimeOnly(r.Next(2) == 0 ? r.NextInt64(TimeOnly.MaxValue.Ticks + 1) : TimeSpan.TicksPerSecond * r.Next(86_400)), @"\A""\d{2}:\d{2}:\d{2}(\.\d+)?""\z");
        Each(r => new DateTimeOffset(r.NextInt64(DateTime.MinValue.Ticks + TimeSpan.TicksPerDay, DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay), TimeSpan.FromMinutes(r.Next(-14 * 60, 14 * 60 + 1))),
            @"\A""\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})""\z");
        Each(r => new TimeSpan(r.NextInt64(long.MinValue, long.MaxValue)), @"\A""-?(\d+\.)?\d{2}:\d{2}:\d{2}(\.\d{7})?""\z");
        Each(r => (Kind)r.Next(4), @"\A""[a-z][a-z0-9_]*""\z");
        Each(AnyId, @"\A""[1-9A-HJ-NP-Za-km-z]{22}""\z");
        Each(r => new Secret(Text(r)));
        Each(AnyAddress);
        Each(r => AnyTree(r, 3));
        Each(r => ImmutableArray.CreateRange(Enumerable.Range(0, r.Next(5)).Select(_ => Text(r))));
        Each(r => ImmutableArray.CreateRange(Enumerable.Range(0, r.Next(4)).Select(_ => AnyAddress(r))));
    }

    [TestMethod]
    public void JSON_from_outside_is_kept_as_the_JSON_Strom_writes_for_its_value_or_refused()
    {
        Outside(AnyAddress);
        Outside(r => AnyTree(r, 3));
        Outside(Text);
        Outside(r => (Kind)r.Next(4));

        var (real, random) = (new Property<double>("X.Real"), new Random(3));
        for (var i = 0; i < 1_000; i++)
        {
            var value = AnyDouble(random);
            foreach (var form in new[] { value.ToString("E16", CultureInfo.InvariantCulture), value.ToString("e16", CultureInfo.InvariantCulture), $" {value.ToString("G17", CultureInfo.InvariantCulture)}\n" })
                Assert.AreEqual(real.Hold(value).Json, real.HoldJson(form).Json, form);
        }

        var integer = new Property<int>("X.Int");
        Assert.AreEqual("8000", integer.HoldJson(" 8000\n").Json);
        Refuses(integer, "8000.0", "8e3", "\"8000\"", "null", "{", "true", "", "8000 8000");
        Refuses(new Property<Kind>("X.Kind"), "1", "\"no_such\"", "null");
        Refuses(new Property<Address>("X.Address"), """{"port":1,"location":null,"others":[]}""", """{"host_name":null,"port":1,"location":null,"others":[]}""", "[]", "null");
        Refuses(new Property<Secret>("X.Secret"), "true", "null", "1");
        Refuses(new Property<string>("X.Text"), [.. Halves.Select(Escaped)]);
        Assert.AreEqual("Strom.TooLong", Assert.ThrowsExactly<Refused>(() => new Property<string>("X.Long").HoldJson($"\"{new string('x', 64 * 1024)}\"")).Name);
    }

    [TestMethod]
    public void A_value_whose_JSON_reads_back_as_another_is_refused_and_so_is_a_key_with_half_of_a_surrogate_pair()
    {
        var map = new Map<int>("X.Map");
        foreach (var text in Halves)   // .NET writes such a half as U+FFFD, which reads back as another string
        {
            NoValue(new Property<string>("X.Text"), text);
            NoValue(new Property<Secret>("X.Secret"), new Secret(text));
            NoValue(new Property<Address>("X.Address"), new Address("h", null, new Place(text, []), []));
            NoValue(new Property<ImmutableArray<string>>("X.Texts"), ["a", text]);
            Assert.AreEqual("Strom.NoKey", Assert.ThrowsExactly<Refused>(() => new Values().Put(map, text, 1)).Name, Escaped(text));
        }

        Assert.AreEqual($"\"{Replacement}\"", Json(Replacement.ToString()));   // a character of its own, written as it is
        Assert.AreEqual(Json("😀"), Json($"{High}{Low}"));
        Assert.HasCount(1, new Values().Put(map, $"{High}{Low}", 1).Get(map));

        static void NoValue<T>(Property<T> property, T value)
        {
            var refused = Assert.ThrowsExactly<Refused>(() => property.Hold(value));
            Assert.AreEqual("Strom.NoValue", refused.Name, property.Name);
            StringAssert.Contains(refused.Message, "would change when read back", property.Name);   // says why, unlike a value that cannot be written at all
        }
    }

    [TestMethod]
    public async Task A_kept_value_is_what_it_reads_as_whatever_form_of_its_record_wrote_it()
    {
        var spot = new Property<Spot>("X.Spot");
        var type = new NodeType("X.Thing") { Under = () => [Core.Ambit], Read = LiveView, Manage = LiveView, Properties = [spot] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [type] }));
        await t.Do("olga", s => s.Create(type, Id("A"), v => v.Set(spot, new Spot("Prague")), Id("x")));
        foreach (var kept in new[] { """{"city":"Prague"}""", """{"city":"Prague","floor":null,"zoom":2}""" })   // before the record had Floor, and after it got Zoom
        {
            t.Store.Keep(new Fact(Id("x"), spot.Name, null, kept));
            var again = await t.RestartAsync();
            var sequence = again.Engine.Sequence;
            await again.Do("olga", s => { s.Expect(Id("x"), spot, new Spot("Prague")); s.Set(Id("x"), spot, new Spot("Prague")); });
            Assert.AreEqual(sequence, again.Engine.Sequence, kept);   // nothing has changed
            Assert.AreEqual(kept, Kept(again));
            await again.Do("olga", s => s.Set(Id("x"), spot, new Spot("Brno")));
            Assert.AreEqual("""{"city":"Brno","floor":null}""", Kept(again));
        }

        string? Kept(TestServer server) => server.Store.Facts.Single(f => f.Node == Id("x") && f.Property == spot.Name).Json;
    }

    // ---- what is written, and how ----

    private static string Json<T>(T value) => new Property<T>("X.Value").Hold(value).Json!;

    /// <summary>Random values, each written, read, and written again.</summary>
    /// <param name="form">What each JSON looks like, as the table under W7 says.</param>
    private static void Each<T>(Func<Random, T> make, string? form = null)
    {
        var (property, random) = (new Property<T>("X.Value"), new Random(7));
        for (var i = 0; i < 1_000; i++)
        {
            var json = property.Hold(make(random)).Json!;
            Assert.IsTrue(form is null || Regex.IsMatch(json, form), $"{typeof(T).Name}: {json}");
            Assert.IsTrue(new Held(json).TryRead<T>(out var read), $"{typeof(T).Name}: {json}");
            Assert.AreEqual(json, property.Hold(read!).Json, typeof(T).Name);
        }
    }

    /// <summary>Random values, each sent with other spacing and escaping, its members in another order, and members it does not declare.</summary>
    private static void Outside<T>(Func<Random, T> make)
    {
        var (property, random) = (new Property<T>("X.Value"), new Random(2));
        for (var i = 0; i < 1_000; i++)
        {
            var json = property.Hold(make(random)).Json!;
            foreach (var other in new[] { JsonNode.Parse(json)!.ToJsonString(Indented), Rewritten(JsonNode.Parse(json), random) })
                Assert.AreEqual(json, property.HoldJson(other).Json, other);
        }
    }

    private static string Rewritten(JsonNode? node, Random random) => node switch
    {
        JsonObject o => "{ " + string.Join(" ,\n ", o.Select(p => (p.Key, Text: Rewritten(p.Value, random)))
            .Append((Key: $"not_declared_{random.Next(3)}", Text: """[1, {"x": null}]""")).OrderBy(_ => random.Next()).Select(p => $"{Escaped(p.Key)} :{p.Text}")) + " }",
        JsonArray a => "[ " + string.Join(" , ", a.Select(e => Rewritten(e, random))) + " ]",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => Escaped(v.GetValue<string>()),
        _ => node?.ToJsonString() ?? "null",
    };

    private static string Escaped(string text) => "\"" + string.Concat(text.Select(c => $"\\u{(int)c:x4}")) + "\"";

    private static void Refuses<T>(Valued<T> property, params string[] texts)
    {
        foreach (var json in texts)
            Assert.AreEqual(Why.Invalid, Assert.ThrowsExactly<Refused>(() => property.HoldJson(json), json).Why, json);
    }

    // ---- random values ----

    private static string Text(Random r) => string.Concat(Enumerable.Range(0, r.Next(12)).Select(_ => Pieces[r.Next(Pieces.Length)]));

    private static double AnyDouble(Random r) => Until(() => BitConverter.Int64BitsToDouble(r.NextInt64(long.MinValue, long.MaxValue)), double.IsFinite);

    private static Uuid AnyId(Random r)
    {
        var bytes = new byte[16];
        r.NextBytes(bytes);
        return new Uuid(bytes);
    }

    private static Place AnyPlace(Random r) => new(Text(r), [.. Enumerable.Range(0, r.Next(4)).Select(_ => r.Next(-5, 100))]);

    private static Address AnyAddress(Random r)
        => new(Text(r), r.Next(3) == 0 ? null : r.Next(65_536), r.Next(3) == 0 ? null : AnyPlace(r), [.. Enumerable.Range(0, r.Next(3)).Select(_ => AnyPlace(r))]);

    private static Tree AnyTree(Random r, int depth) => new(Text(r), depth == 0 ? [] : [.. Enumerable.Range(0, r.Next(3)).Select(_ => AnyTree(r, depth - 1))]);

    private static T Until<T>(Func<T> make, Func<T, bool> holds)
    {
        T value;
        do
            value = make();
        while (!holds(value));
        return value;
    }
}
