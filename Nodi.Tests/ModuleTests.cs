using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

// types that .NET does not serialize as W7 specifies, or whose values can change

[Flags] internal enum Days { None = 0, Monday = 1, Tuesday = 2 }
internal sealed record OfDays(Days On);
internal sealed record OfMaybes(ImmutableArray<int?> Numbers);
internal sealed record OfSecret(Secret Pin);
internal sealed record OfFile(FileRef? File);
internal sealed record OfObject(object Any);
[JsonConverter(typeof(AsText))] internal sealed record Converted(int X);
internal sealed record OfConverted([property: JsonConverter(typeof(AsNumber))] string X);
internal sealed record OfNumberAsText([property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] int X);
[JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] internal sealed record NumbersAsText(int X);
[JsonDerivedType(typeof(OfTwoTypes), "this")] internal record OfTwoTypes(int X);
internal sealed record LeftOutIfNull([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? X);
internal sealed record InAnotherOrder([property: JsonPropertyOrder(1)] int X, int Y);
internal sealed record TwiceOneName([property: JsonPropertyName("x")] int A, [property: JsonPropertyName("x")] int B);
internal sealed record WithSetter(int X) { public int Y { get; set; } }
internal sealed record WithPrivateSetter(int X) { public int Y { get; private set; } }
internal sealed record WithField(int X) { public int Y = 1; }
internal sealed record WithIgnoredSetter(int X) { [JsonIgnore] public int Y { get; set; } }
internal sealed record WithInternalSetter(int X) { [JsonInclude] internal int Y { get; set; } }
internal sealed record WithInternalObject(int X) { [JsonInclude] internal object? Y { get; init; } }
internal record struct Writable(int X);
internal sealed class NoRecord { public int X { get; init; } }
internal readonly struct NoRecordEither { public int X { get; init; } }
internal sealed record OfThrowing([property: Throwing] int X);

/// <summary>.NET runs what a module's attributes contain, which may throw anything.</summary>
internal sealed class ThrowingAttribute : JsonConverterAttribute { public override JsonConverter CreateConverter(Type type) => throw new FormatException(); }

internal sealed class AsText : JsonConverter<Converted>
{
    public override Converted Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(int.Parse(reader.GetString()!));
    public override void Write(Utf8JsonWriter writer, Converted value, JsonSerializerOptions options) => writer.WriteStringValue($"{value.X}");
}

internal sealed class AsNumber : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => $"{reader.GetInt32()}";
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteNumberValue(int.Parse(value));
}

// types that it does

internal readonly record struct Position(double X, double Y);
internal sealed record Span<T>(T From, T To);
internal sealed record WithInternal(int X) { [JsonInclude] internal int Y { get; init; } public const int Most = 9; }
internal sealed record OfMany(Position? At, Span<DateOnly> Days, ImmutableArray<ImmutableArray<Kind>> Kinds, ImmutableArray<Uuid>? Ids, OfMany? Other, Area Area);

/// <summary>What modules declare, and which of them fit (M1 to M3).</summary>
[TestClass]
public sealed class ModuleTests
{
    private static readonly Permission P = new("M.P"), Elsewhere = new("N.P");

    private static Module With(string name, Property[]? properties = null, NodeType? under = null, Permission? manage = null, Extension? extension = null) => new("M")
    {
        Permissions = [P],
        Types = [new NodeType(name) { Under = () => [under ?? Core.Ambit], Manage = manage ?? P, Properties = properties ?? [] }],
        Extensions = extension is null ? [] : [extension],
    };

    /// <summary>Why the last module does not fit among the others.</summary>
    private static string Problems(params Module[] modules)
        => Schema.Of(modules).NotLoaded.SingleOrDefault(n => n.Module == modules[^1]) is { } notLoaded ? string.Join(" | ", notLoaded.Problems) : "";

    [TestMethod]
    public void The_sample_module_fits()
    {
        Assert.IsEmpty(Schema.Of(Cctv.Module).NotLoaded);
        Assert.AreEqual("", Problems(With("M.T")));
    }

    [TestMethod]
    public void What_does_not_fit_is_found()
    {
        foreach (var (module, problem) in new (Module, string)[]
        {
            (With("X.T"), "a name that M declares starts with M and a dot"),
            (With("M.P"), "the name is used twice"),
            (With("M.T", [new Property<int>("M.A"), new Property<int>("M.A")]), "has M.A twice"),
            (With("M.T", [new Property<int>("Nodi.Name")]), "for different things"),
            (With("M.T", [new Property<int>("N.A")]), "its module is not loaded"),
            (With("M.T", [new Property<int>("M.A b")]), "a name consists of parts of letters and digits"),
            (With("M.T", [new Property<int>("M.lower")]), "each starting with a capital letter"),
            (With("M.T", under: Recorder), "Cctv.Recorder is not loaded"),
            (With("M.T", [new Ref("M.R") { To = () => [Recorder] }]), "Cctv.Recorder is not loaded"),
            (With("M.T", manage: Elsewhere), "N.P is not loaded"),
            (new Module("M") { Permissions = [new Permission("M.Q", Core.SeeAccess)] }, "implies Nodi.SeeAccess"),
            (new Module("M.N"), "a module's name consists of letters and digits"),
            (new Module("m"), "and starts with a capital"),
            (With("M.T", [new Ref("M.R") { Essential = true, Memory = true, To = () => [Core.Ambit] }]), "Memory is not"),
            (With("M.T", [new Ref("M.R") { Essential = true }]), "what is essential says which types it can refer to"),
            (With("M.T", [new Property<object>("M.A")]), "Object is not a type of value"),
            (With("M.T", [new Property<string>("M.A") { Min = "a" }]), "Min and Max are for numbers"),
            (With("M.T", [new Property<bool>("M.A") { Max = true }]), "Min and Max are for numbers"),
            (With("M.T", [new Property<Uuid>("M.A") { Min = Core.RootId }]), "Min and Max are for numbers"),
            (With("M.T", [new Property<Secret>("M.Pin") { Min = new("1234") }]), "Min and Max are for numbers"),   // clients would receive it
            (With("M.T", [new Property<int>("M.A") { MaxLength = 3 }]), "MaxLength is for strings"),
            (With("M.T", [new Property<int>("M.A") { Pattern = "[0-9]" }]), "Pattern is for strings"),
            (With("M.T", [new Property<string>("M.A") { Pattern = "(" }]), "( is not a valid pattern"),
            (With("M.T", [new Property<double>("M.A") { Min = double.NegativeInfinity }]), "Min cannot be serialized as a value"),
            (With("M.T", [new Property<float>("M.A") { Max = float.PositiveInfinity }]), "Max cannot be serialized as a value"),
            (With("M.T", [new Map<double>("M.A") { Choices = [1, double.NaN] }]), "Choices cannot be serialized as a value"),
            (With("M.T", [new Property<string>("M.A") { Choices = ["a", null!] }]), "Choices cannot be serialized as a value"),
            (With("M.T", [new Property<Secret>("M.Pin") { Choices = [new("1234")] }]), "Choices are not for secrets, because clients receive them"),
            (With("M.T", extension: new Extension(Core.Ambit) { Read = P, Manage = P, Properties = [new Property<int>("M.A") { Required = true }] }), "is required, but has no initial value"),
            // files (Files' B2)
            (With("M.T", [new Property<FileRef>("M.F") { Memory = true }]), "M.F: files are named by what is stored, and Memory is not"),
            (With("M.T", [new Property<FileRef>("M.F") { Initial = Papers.Unknown }]), "Initial is not for files"),
            (With("M.T", [new Map<FileRef>("M.F") { Choices = [Papers.Unknown] }]), "Choices are not for files"),
            (With("M.T", [new Property<FileRef>("M.F") { Min = Papers.Unknown }]), "Min and Max are for numbers"),
            (With("M.T", [new Property<FileRef>("M.F") { MaxLength = 3 }]), "MaxLength is for strings"),
            (With("M.T", [new Property<FileRef>("M.F") { Accept = ["image/png", "Image/PNG"] }]), "Accept lists Image/PNG, which is neither"),
            (With("M.T", [new Refs<FileRef>("M.F") { Accept = ["*/*"] }]), "Accept lists */*, which is neither"),
            (With("M.T", [new Property<string>("M.A") { MaxSize = 9 }]), "MaxSize, Accept and AuditDownloads are for files, not for String"),
            (With("M.T", [new Property<string>("M.A") { Accept = ["image/png"] }]), "MaxSize, Accept and AuditDownloads are for files"),
            (With("M.T", [new Property<string>("M.A") { AuditDownloads = true }]), "MaxSize, Accept and AuditDownloads are for files"),
        })
            StringAssert.Contains(Problems(module), problem, Problems(module));

        var passing = new NodeType("M.Passing") { Under = () => [Core.Ambit], Manage = P, Memory = true };
        StringAssert.Contains(Problems(new Module("M") { Permissions = [P], Types = [passing, new NodeType("M.T") { Under = () => [passing], Manage = P }] }), "M.Passing, which it cannot exist without, is not stored");
        StringAssert.Contains(Problems(new Module("M") { Permissions = [P], Types = [passing, new NodeType("M.T") { Under = () => [Core.Ambit], Manage = P, Properties = [new Ref("M.R") { Essential = true, To = () => [passing] }] }] }), "is not stored");
        var level = new Property<int>("M.Level");
        var act = new NodeAction("M.Act", P) { When = [level.Is(1)] };
        StringAssert.Contains(Problems(new Module("M") { Permissions = [P], Types = [new NodeType("M.T") { Under = () => [Core.Ambit], Manage = P, Actions = [act] }] }), "depends on M.Level, which M.T does not have");
        var pin = new Property<Secret>("M.Pin");
        var open = new NodeAction("M.Open", P) { When = [pin.Is(new Secret("1234"))] };
        StringAssert.Contains(Problems(new Module("M") { Permissions = [P], Types = [new NodeType("M.T") { Under = () => [Core.Ambit], Manage = P, Properties = [pin], Actions = [open] }] }), "M.Open: depends on M.Pin, which holds secrets");

        var file = new Property<FileRef>("M.F");
        foreach (var (action, signal, isMemory, problem) in new (NodeAction?, Signal?, bool, string)[]
        {
            (new NodeAction("M.Act", P) { When = [file.Is(Papers.Unknown)] }, null, false, "M.Act: depends on M.F, which holds files"),
            (new NodeAction("M.Act", P) { Results = [file] }, null, false, "M.F: holds files, and what an action returns names none"),
            (null, new Signal("M.Sent", P) { Payload = [file] }, false, "M.F: holds files, and a signal names none"),
            (null, null, true, "M.F: holds files, and a M.T, which is Memory, names none"),
        })
        {
            var holding = new NodeType("M.T") { Under = () => [Core.Ambit], Manage = P, Memory = isMemory, Properties = [file], Actions = action is null ? [] : [action], Signals = signal is null ? [] : [signal] };
            StringAssert.StartsWith(Problems(new Module("M") { Permissions = [P], Types = [holding] }), problem);
        }
        var ofPassing = new Module("N") { Extensions = [new Extension(passing) { Read = P, Manage = P, Properties = [new Property<FileRef>("N.F")] }] };
        StringAssert.Contains(Problems(new Module("M") { Permissions = [P], Types = [passing] }, ofPassing), "N.F: holds files, and a M.Passing, which is Memory, names none");
    }

    [TestMethod]
    public void Properties_hold_only_values_that_are_serialized_as_W7_specifies_and_never_change()
    {
        foreach (var property in new Property[]
        {
            new Property<int[]>("M.A"), new Property<int?>("M.A"), new Property<DateTime>("M.A"), new Property<Guid>("M.A"), new Property<char>("M.A"), new Property<NoRecord>("M.A"), new Property<NoRecordEither>("M.A"),
            new Property<ImmutableArray<int?>>("M.A"), new Property<ImmutableArray<Secret>>("M.A"), new Property<ImmutableArray<FileRef>>("M.A"), new Property<OfFile>("M.A"), new Property<ImmutableArray<object>>("M.A"), new Property<OfMaybes>("M.A"), new Property<OfSecret>("M.A"), new Property<OfObject>("M.A"),
            new Property<Days>("M.A"), new Property<OfDays>("M.A"), new Property<Converted>("M.A"), new Property<OfConverted>("M.A"), new Property<OfNumberAsText>("M.A"), new Property<NumbersAsText>("M.A"),
            new Property<OfTwoTypes>("M.A"), new Property<LeftOutIfNull>("M.A"), new Property<InAnotherOrder>("M.A"), new Property<TwiceOneName>("M.A"), new Property<OfThrowing>("M.A"),
            new Property<WithSetter>("M.A"), new Property<WithPrivateSetter>("M.A"), new Property<WithField>("M.A"), new Property<WithIgnoredSetter>("M.A"), new Property<WithInternalSetter>("M.A"), new Property<WithInternalObject>("M.A"), new Property<Writable>("M.A"),
            new Map<Days>("M.A"), new Refs<Days>("M.A"),
        })
            StringAssert.EndsWith(Problems(With("M.T", [property])), "is not a type of value", $"{property.ValueType}");

        foreach (var property in new Property[]
        {
            new Property<Kind>("M.A"), new Property<Address>("M.A"), new Property<Tree>("M.A"), new Property<Area>("M.A"), new Property<Position>("M.A"), new Property<Span<int>>("M.A"), new Property<WithInternal>("M.A"),
            new Property<OfMany>("M.A"), new Property<ImmutableArray<ImmutableArray<string>>>("M.A"), new Property<Secret>("M.A"), new Map<Secret>("M.A"), new Refs<TimeSpan>("M.A"), new Property<FileRef>("M.A"), new Map<FileRef>("M.A"), new Refs<FileRef>("M.A"),
        })
            Assert.AreEqual("", Problems(With("M.T", [property])), $"{property.ValueType}");
    }

    [TestMethod]
    public void The_later_of_two_modules_that_use_one_name_does_not_fit_and_neither_does_what_uses_it()
    {
        var first = new Module("M") { Permissions = [P] };
        var second = new Module("M") { Permissions = [new Permission("M.P")] };
        var user = new Module("U") { Types = [new NodeType("U.T") { Under = () => [Core.Ambit], Manage = second.Permissions[0] }] };
        var schema = Schema.Of(first, second, user);
        CollectionAssert.AreEqual(new[] { Core.Module, first }, schema.Modules.ToList());
        CollectionAssert.AreEqual(new[] { second, user }, schema.NotLoaded.Select(n => n.Module).ToList());
    }

    [TestMethod]
    public async Task A_server_starts_without_the_modules_that_do_not_fit_and_without_what_has_no_handler()
    {
        var act = new NodeAction("M.Act", P);
        var server = new Server()
            .Load(new Module("M") { Permissions = [P], Types = [new NodeType("M.T") { Under = () => [Core.Ambit], Manage = P, Actions = [act] }] })
            .Load(new Module("N") { Types = [new NodeType("N.T") { Under = () => [Core.Ambit], Manage = P }] })
            .Load(Cctv.Module);
        Assert.AreEqual("M N Cctv", string.Join(" ", server.NotLoaded.Select(n => n.Module.Name)));
        StringAssert.Contains(server.NotLoaded[0].Problems.Single(), "M.Act: has no handler");
        StringAssert.Contains(server.NotLoaded[1].Problems.Single(), "M.P is not loaded");
        var engine = await server.StartAsync();
        Assert.AreEqual("Nodi", string.Join(" ", engine.Schema.Modules.Select(m => m.Name)));
        Assert.HasCount(3, engine.Schema.NotLoaded);

        var handled = new Server().Load(Cctv.Module).Handle(act, _ => Task.CompletedTask);
        Assert.AreEqual("Cctv", handled.NotLoaded.Single().Module.Name);
        Assert.IsEmpty(LoadInto(new Server()).NotLoaded);
    }

    [TestMethod]
    public void Each_descriptor_has_an_English_name_made_from_its_name_unless_it_says_another()
    {
        Assert.AreEqual("Live view", LiveView.DisplayName);
        Assert.AreEqual("IP address", new Property<string>("Cctv.IPAddress").DisplayName);
        Assert.AreEqual("Get device info", GetDeviceInfo.DisplayName);
        Assert.AreEqual("Recorder", Recorder.DisplayName);
        Assert.AreEqual("Restarted", Restarted.DisplayName);
        Assert.AreEqual("Channel 2 name", new Property<string>("X.Channel2Name").DisplayName);
        Assert.AreEqual("Camera", new NodeType("Cctv.Channel") { Under = () => [], Manage = LiveView, DisplayName = "Camera" }.DisplayName);
        Assert.AreEqual("Cctv.Host", Host.ToString());
    }

    [TestMethod]
    public async Task Modules_add_properties_with_permissions_of_their_own_to_the_types_of_others()
    {
        var t = await StartAsync();
        Assert.AreEqual(30, t.Read("tom").Get(Id("A")).Get(Retention));
        Assert.IsFalse(t.Read("olga").Get(Id("A")).Has(Retention));
        await t.Do("tom", s => s.Set(Id("A"), Retention, 90));
        Assert.AreEqual("Nodi.Min", (await t.Fails(Why.Invalid, "tom", s => s.Set(Id("A"), Retention, -1))).Name);
        await t.Fails(Why.Forbidden, "olga", s => s.Set(Id("A"), Retention, 1));

        var without = await t.RestartAsync(_ => { });
        Assert.IsFalse(without.Read().Get(Id("A")).Has(Retention));
        Assert.AreEqual("Nodi.NoProperty", (await without.Fails(Why.Invalid, "boss", s => s.Set(Id("A"), Retention, 1))).Name);
        Assert.AreEqual(90, (await without.RestartAsync(s => LoadInto(s))).Read().Get(Id("A")).Get(Retention));
    }
}
