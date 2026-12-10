using System.Collections.Immutable;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

internal sealed record Point(int X, int Y);

internal sealed record Shape(string Name, ImmutableArray<Point> Points, DateTimeOffset? At = null);

internal enum Mode { Day, Night }

internal enum OldMode { Day, Night, Dusk }

/// <summary>What properties hold, and the limits on it.</summary>
[TestClass]
public sealed class ValueTests
{
    private static readonly Property<string> Text = new("X.Text") { MaxLength = 5, Pattern = "[a-z]*" };
    private static readonly Property<int> Number = new("X.Number") { Min = 1, Max = 10 };
    private static readonly Property<string> Choice = new("X.Choice") { Choices = ["a", "b"] };
    private static readonly Property<Shape> Figure = new("X.Figure");
    private static readonly Property<ImmutableArray<Point>> Points = new("X.Points") { MaxLength = 3 };
    private static readonly Map<string> Labels = new("X.Labels") { MaxCount = 2, MaxLength = 3 };
    private static readonly Refs List = new("X.List") { MaxCount = 2, To = () => [Channel] };
    private static readonly Property<DateOnly> Day = new("X.Day") { Min = new DateOnly(2026, 1, 1) };
    private static readonly Property<Mode> Light = new("X.Light") { Choices = [Mode.Night] };
    private static readonly Property<TimeSpan> Timeout = new("X.Timeout") { Max = TimeSpan.FromMinutes(1) };
    private static readonly Property<string> Long = new("X.Long");

    private static readonly NodeType Thing = new("X.Thing")
    {
        Under = () => [Core.Ambit], Read = LiveView, Manage = LiveView, Properties = [Text, Number, Choice, Figure, Points, Labels, List, Day, Light, Timeout, Long],
    };

    private static Task<TestServer> StartAsync() => TestServer.StartAsync(s => s.Load(new Module("X") { Types = [Thing] }));

    [TestMethod]
    public async Task Each_limit_refuses_what_breaks_it_and_says_which()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(Thing, Id("A"), id: Id("x")));
        foreach (var (write, limit) in new (Action<Scope>, string)[]
        {
            (s => s.Set(Id("x"), Text, "abcdef"), "Strom.MaxLength"),
            (s => s.Set(Id("x"), Text, "ABC"), "Strom.Pattern"),
            (s => s.Set(Id("x"), Number, 0), "Strom.Min"),
            (s => s.Set(Id("x"), Number, 11), "Strom.Max"),
            (s => s.Set(Id("x"), Choice, "c"), "Strom.Choices"),
            (s => s.Set(Id("x"), Points, [new(1, 1), new(2, 2), new(3, 3), new(4, 4)]), "Strom.MaxLength"),
            (s => { s.Put(Id("x"), Labels, "a", "1"); s.Put(Id("x"), Labels, "b", "2"); s.Put(Id("x"), Labels, "c", "3"); }, "Strom.MaxCount"),
            (s => s.Put(Id("x"), Labels, "a", "1234"), "Strom.MaxLength"),
            (s => { s.Put(Id("x"), List, Id("a1")); s.Put(Id("x"), List, Id("a2")); s.Put(Id("x"), List, Id("b1")); }, "Strom.MaxCount"),
            (s => s.Set(Id("x"), Day, new DateOnly(2025, 12, 31)), "Strom.Min"),
            (s => s.Set(Id("x"), Light, Mode.Day), "Strom.Choices"),
            (s => s.Set(Id("x"), Timeout, TimeSpan.FromHours(1)), "Strom.Max"),
        })
        {
            var refused = await t.Fails(Why.Invalid, "boss", write);
            Assert.AreEqual(limit, refused.Name, refused.Message);
        }
        await t.Do("olga", s =>
        {
            s.Set(Id("x"), Text, "abc");
            s.Set(Id("x"), Number, 10);
            s.Set(Id("x"), Choice, "b");
            s.Set(Id("x"), Points, [new(1, 1)]);
            s.Put(Id("x"), Labels, "a", "1");
            s.Put(Id("x"), List, Id("a1"));
            s.Set(Id("x"), Day, new DateOnly(2026, 1, 1));
            s.Set(Id("x"), Light, Mode.Night);
            s.Set(Id("x"), Timeout, TimeSpan.FromMinutes(1));
        });
    }

    [TestMethod]
    public async Task Records_and_arrays_are_values_that_are_kept_and_read_back()
    {
        var t = await StartAsync();
        var shape = new Shape("Gate", [new(0, 0), new(4, 2)], new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.FromHours(1)));
        await t.Do("olga", s => s.Create(Thing, Id("A"), v => v.Set(Figure, shape).Set(Points, [new(1, 2)]).Set(Light, Mode.Night), Id("x")));
        var again = await t.RestartAsync();
        var read = again.Read("olga").Get(Id("x"));
        Assert.AreEqual(shape.Name, read.Get(Figure)!.Name);
        CollectionAssert.AreEqual(shape.Points.ToList(), read.Get(Figure)!.Points.ToList());
        Assert.AreEqual(shape.At, read.Get(Figure)!.At);
        Assert.AreEqual(new Point(1, 2), read.Get(Points).Single());
        Assert.AreEqual("x", Names(again.Read("olga").Where(Light, Mode.Night)));
        Assert.AreEqual("\"night\"", again.Store.Facts.Single(f => f.Property == Light.Name).Json);
    }

    [TestMethod]
    public async Task A_value_takes_at_most_64_KiB_and_a_key_at_most_255_characters()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(Thing, Id("A"), v => v.Set(Long, new string('x', 64 * 1024 - 2)), Id("x")));
        Assert.AreEqual("Strom.TooLong", (await t.Fails(Why.Invalid, "olga", s => s.Set(Id("x"), Long, new string('x', 64 * 1024 - 1)))).Name);
        Assert.AreEqual("Strom.TooLong", (await t.Fails(Why.Invalid, "olga", s => s.Set(Id("x"), Long, new string('é', 40_000)))).Name);   // two bytes each
        Assert.AreEqual("Strom.NoKey", (await t.Fails(Why.Invalid, "olga", s => s.Put(Id("a1"), Core.Tags, new string('x', 256), new Tag("y")))).Name);
        Assert.AreEqual("Strom.NoKey", (await t.Fails(Why.Invalid, "olga", s => s.Put(Id("a1"), Core.Tags, "", new Tag("y")))).Name);
        await t.Do("olga", s => s.Put(Id("a1"), Core.Tags, new string('x', 255), new Tag("y")));
    }

    [TestMethod]
    public async Task What_holds_several_has_at_most_10_000_elements_unless_it_says_otherwise()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            for (var i = 0; i < 10_000; i++)
                s.Put(Id("a1"), Core.Tags, $"t{i}", new Tag(null));
        });
        Assert.HasCount(10_000, t.Read().Get(Id("a1")).Get(Core.Tags));
        Assert.AreEqual("Strom.MaxCount", (await t.Fails(Why.Invalid, null, s => s.Put(Id("a1"), Core.Tags, "one more", new Tag(null)))).Name);
        await t.Do(null, s => s.Put(Id("a1"), Core.Tags, "t0", new Tag("another value")));
    }

    [TestMethod]
    public async Task A_value_the_declared_type_cannot_hold_any_more_reads_as_if_there_were_none()
    {
        var old = new Property<OldMode>(Light.Name);
        var t = await TestServer.StartAsync(s => s.Load(new Module("X") { Types = [new NodeType(Thing.Name) { Under = () => [Core.Ambit], Read = LiveView, Manage = LiveView, Properties = [old] }] }));
        await t.Do("olga", s => s.Create(Thing, Id("A"), v => v.Set(old, OldMode.Dusk), Id("x")));
        await t.Do("olga", s => s.Create(Thing, Id("A"), v => v.Set(old, OldMode.Night), Id("y")));
        var again = await t.RestartAsync(s => { LoadInto(s); s.Load(new Module("X") { Types = [Thing] }); });
        Assert.IsFalse(again.Read().Get(Id("x")).Has(Light));
        Assert.AreEqual(Mode.Day, again.Read().Get(Id("x")).Get(Light));
        Assert.AreEqual(Mode.Night, again.Read().Get(Id("y")).Get(Light));
        Assert.AreEqual("y", Names(again.Read().Where(Light, Mode.Night)));
        var copy = new Copy(again.Engine.Schema);
        copy.Apply(again.Follow("olga").Next()!);
        Assert.IsFalse(copy.Read().Get(Id("x")).Has(Light));
    }

    [TestMethod]
    public async Task A_value_that_is_no_value_is_refused()
    {
        var t = await StartAsync();
        Assert.AreEqual("Strom.NoValue", (await t.Fails(Why.Invalid, "olga", s => s.Create(Thing, Id("A"), v => v.Set(Figure, new Shape(null!, []))))).Name);
        Assert.AreEqual("Strom.NoValue", (await t.Fails(Why.Invalid, "olga", s => s.Create(Thing, Id("A"), v => v.Set(Points, default)))).Name);
        Assert.AreEqual("Strom.NoValue", (await t.Fails(Why.Invalid, "olga", s => s.Set(Id("ra"), Password, Secret.Withheld))).Name);
    }

    [TestMethod]
    public void Secrets_are_equal_by_value_and_say_nothing_of_it()
    {
        Assert.AreEqual(new Secret("a"), new Secret("a"));
        Assert.AreNotEqual(new Secret("a"), new Secret("b"));
        Assert.AreNotEqual(Secret.Withheld, new Secret("a"));
        Assert.AreEqual("(secret)", new Secret("a").ToString());
        Assert.AreEqual(new Secret("a").GetHashCode(), new Secret("b").GetHashCode());
        Assert.ThrowsExactly<InvalidOperationException>(() => Secret.Withheld.Value);
    }
}
