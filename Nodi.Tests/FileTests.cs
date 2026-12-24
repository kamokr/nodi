using System.Text;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.Papers;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>A module that holds files in every shape and at every kind of place, on top of the sample module.</summary>
internal static class Papers
{
    /// <summary>On ambits.</summary>
    public static readonly Property<FileRef> FloorPlan = new("Paper.FloorPlan") { Accept = ["image/png", "image/jpeg"] };
    public static readonly Map<FileRef> Pictures = new("Paper.Pictures") { Accept = ["image/*"], MaxSize = 1_000 };
    public static readonly Property<FileRef> Private = new("Paper.Private") { Read = Management };

    /// <summary>On groups: a picture for each channel.</summary>
    public static readonly Refs<FileRef> Shots = new("Paper.Shots") { To = () => [Channel] };

    /// <summary>On accounts, which each writes for itself, and administrators for others.</summary>
    public static readonly Property<FileRef> Portrait = new("Paper.Portrait") { Write = Core.ManageAccess };

    public static readonly Property<FileRef> Content = new("Paper.Content") { Required = true, MaxSize = 100 };
    public static readonly Property<FileRef> Copied = new("Paper.Copied") { InitialFrom = n => n.Get(Content) };
    public static readonly NodeType Document = new("Paper.Document") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Content] };

    /// <summary>Names the same file twice, once by itself.</summary>
    public static readonly NodeType Paired = new("Paper.Paired") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Content, Copied] };

    public static readonly Property<FileRef> Image = new("Paper.Image") { Required = true, Accept = ["application/octet-stream", "image/png"] };
    public static readonly Map<FileRef> Parts = new("Paper.Parts");

    /// <summary>Its handler is given by each test.</summary>
    public static readonly NodeAction Install = new("Paper.Install", Management) { When = [State.Is(RecorderState.Online)], Arguments = [Image, Parts, Count] };

    public static readonly Module Module = new("Paper")
    {
        Types = [Document, Paired],
        Extensions =
        [
            new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [FloorPlan, Pictures, Private] },
            new Extension(Group) { Read = LiveView, Manage = Management, Properties = [Shots] },
            new Extension(Core.Account) { Read = Permission.Self, Manage = Core.ManageAccess, Properties = [Portrait] },
            new Extension(Recorder) { Read = LiveView, Manage = Management, Actions = [Install] },
        ],
    };

    public static Task<TestServer> StartAsync(Func<ActionContext, Task>? install = null, FileSettings? files = null)
        => TestServer.StartAsync(s => s.Load(Module).Handle(Install, install ?? (_ => Task.CompletedTask)), files: files);

    public static Stream Bytes(int size) => new MemoryStream([.. Enumerable.Range(0, size).Select(i => (byte)i)]);

    public static Task<FileRef> UploadAsync(this TestServer t, string account, FilePlace place, int size = 10, string name = "north.png", string mediaType = "image/png", Stream? content = null)
        => t.Engine.UploadAsync(Id(account), place, name, mediaType, size, content ?? Bytes(size));

    /// <summary>One that no server returned.</summary>
    public static FileRef Unknown => new(Uuid.NewRandom(), "north.png", "image/png", 10);

    public static string Describe(Refused refused) => $"{refused.Why} {refused.Name}";
}

/// <summary>Files, whose bytes the store holds: who uploads them, who may name them, who opens them, and when they are deleted (Files' B1 to B8).</summary>
[TestClass]
public sealed class FileTests
{
    /// <summary>Fails if anything reads it.</summary>
    private sealed class Unread : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new AssertFailedException("read");
        public override int Read(System.Span<byte> buffer) => throw new AssertFailedException("read");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancelled) => throw new AssertFailedException("read");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default) => throw new AssertFailedException("read");
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancelled) => throw new AssertFailedException("read");
    }

    /// <summary>What another thread does, such as a timer, takes a moment.</summary>
    private static async Task EventuallyAsync(Func<bool> holds, string what)
    {
        for (var i = 0; !holds(); i++)
        {
            Assert.IsLessThan(1_000, i, what);
            await Task.Delay(10);
        }
    }

    private static Task<Refused> NotThere(TestServer t, string? account, FileRef file, Action<Scope> work) => NotThere(file, () => t.Do(account, work));

    /// <summary>With the same text for every file that is not there (V1).</summary>
    private static async Task<Refused> NotThere(FileRef file, Func<Task> work)
    {
        var refused = await Fails(Why.NotFound, work);
        Assert.AreEqual(("Nodi.NoFile", $"There is no file {file.Id}."), (refused.Name, refused.Problems[0].Text));
        return refused;
    }

    // ---- what a file is (B1) ----

    [TestMethod]
    public void A_name_has_up_to_255_characters_and_could_be_the_name_of_a_file_on_a_disk()
    {
        foreach (var name in new[] { "a", "north.png", " ", "...", ".png", "a.", "ž😀.png", "a:b*?\"<>|", "CON", new string('n', 255) })
            Assert.IsTrue(FileRef.IsName(name), name);
        foreach (var name in new[] { "", ".", "..", "a/b", "a\\b", "a\nb", "a\0", "\u007F", "\u0085", "\uD83D", "a\uDE00b", new string('n', 256), null! })
            Assert.IsFalse(FileRef.IsName(name), name);
    }

    [TestMethod]
    public void A_media_type_is_in_lower_case_and_has_no_parameters()
    {
        foreach (var type in new[] { "image/png", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "image/svg+xml", "x/y", $"{new string('a', 127)}/{new string('b', 127)}" })
            Assert.IsTrue(FileRef.IsMediaType(type), type);
        foreach (var type in new[] { "", "image", "image/", "/png", "Image/png", "image/PNG", "text/plain; charset=utf-8", "text/plain ", " text/plain", "image/png\n", "image/*", "*/*", "a/b/c", "+a/b", "a/+b", $"{new string('a', 128)}/b", $"a/{new string('b', 128)}" })
            Assert.IsFalse(FileRef.IsMediaType(type), type);
    }

    [TestMethod]
    public async Task Random_names_come_back_unchanged_or_are_not_accepted()
    {
        var (t, random, refused) = (await Papers.StartAsync(), new Random(5), 0);
        string[] parts = ["a", "é", "😀", "\uD83D", "\uDE00", "/", "\\", ".", "\0", "\u001F", " ", "\"", "%2F", "\u2028", "\uFFFD"];
        for (var i = 0; i < 300; i++)
        {
            var name = string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => Randomly.Pick(random, parts)));
            if (!FileRef.IsName(name))
            {
                refused++;
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => t.UploadAsync("tom", FilePlace.Of(Id("A"), Pictures), name: name));
                continue;
            }
            var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), Pictures), name: name);
            await t.Do("tom", s => s.Put(Id("A"), Pictures, $"{i}", file));
            Assert.AreEqual(name, t.Read("olga").Get(Id("A")).Get(Pictures)[$"{i}"].Name);
        }
        Assert.IsInRange(50, 250, refused);
    }

    [TestMethod]
    public async Task What_does_not_describe_a_file_is_not_uploaded()
    {
        var t = await Papers.StartAsync();
        var place = FilePlace.Of(Id("A"), Private);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => t.UploadAsync("tom", place, mediaType: "Image/PNG", content: new Unread()));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => t.UploadAsync("tom", place, size: -1, content: new Unread()));
        Assert.AreEqual(0, (await t.UploadAsync("tom", place, size: 0)).Size);
    }

    // ---- uploading and using (B3 to B5) ----

    [TestMethod]
    public async Task A_file_is_uploaded_for_a_place_named_there_and_opened_by_who_reads_it()
    {
        var t = await Papers.StartAsync();
        var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan), size: 300);
        Assert.AreEqual(("north.png", "image/png", 300L, true), (file.Name, file.MediaType, file.Size, file.Id.IsRandom));
        Assert.IsFalse(t.Read().Get(Id("A")).Has(FloorPlan), "an upload changes nothing in the world");

        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, file));
        Assert.AreEqual(file, t.Read("olga").Get(Id("A")).Get(FloorPlan));
        using (var opened = t.Engine.OpenFile(Id("olga"), Id("A"), FloorPlan, file.Id))
        using (var bytes = new MemoryStream())
        {
            await opened.CopyToAsync(bytes);
            CollectionAssert.AreEqual(((MemoryStream)Bytes(300)).ToArray(), bytes.ToArray());
        }
        Assert.AreEqual(300, t.Engine.OpenFile(file.Id).Length);
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, file));   // sent again: it is there already
    }

    [TestMethod]
    public async Task A_file_can_be_named_in_every_shape_and_when_its_node_is_created()
    {
        var t = await Papers.StartAsync();
        var content = await t.UploadAsync("tom", FilePlace.OfNew(Id("A"), Document, Content));
        await t.Do("tom", s => s.Create(Document, Id("A"), v => v.Set(Core.Name, "Manual").Set(Content, content), Id("manual")));
        var shot = await t.UploadAsync("tom", FilePlace.Of(Id("ga"), Shots));
        await t.Do("tom", s => s.Put(Id("ga"), Shots, Id("a1"), shot));
        var picture = await t.UploadAsync("tom", FilePlace.Of(Id("A"), Pictures));
        await t.Do("tom", s => s.Put(Id("A"), "Paper.Pictures", "front", $$"""{"id": "{{picture.Id}}", "name": "north.png", "media_type": "image/png", "size": 10}"""));
        CollectionAssert.AreEquivalent(new[] { content.Id, shot.Id, picture.Id }, t.Store.Files.ToList());
        foreach (var (node, property, file) in new (string, Valued<FileRef>, FileRef)[] { ("manual", Content, content), ("ga", Shots, shot), ("A", Pictures, picture) })
            Assert.AreEqual(file, t.Engine.FindFile(Id("olga"), Id(node), property.Name, file.Id));
    }

    [TestMethod]
    public async Task A_file_in_several_elements_of_a_list_is_opened_by_who_reads_any_of_them()
    {
        var t = await Papers.StartAsync();
        var shot = await t.UploadAsync("tom", FilePlace.Of(Id("ga"), Shots));
        await t.Do("tom", s =>
        {
            s.Put(Id("ga"), Shots, Id("a1"), shot);
            for (var i = 0; i < 30; i++)   // under rb, which olga does not see
                s.Put(Id("ga"), Shots, s.Create(Channel, Id("rb"), v => v.Set(Core.Name, $"{i}")), shot);
        });
        Assert.HasCount(1, t.Read("olga").Get(Id("ga")).Get(Shots));
        Assert.AreEqual(shot, t.Engine.FindFile(Id("olga"), Id("ga"), Shots.Name, shot.Id));
        await t.Do("tom", s => s.Remove(Id("ga"), Shots, Id("a1")));
        await NotThere(shot, () => Task.FromResult(t.Engine.FindFile(Id("olga"), Id("ga"), Shots.Name, shot.Id)));
        Assert.Contains(shot.Id, t.Store.Files);
    }

    [TestMethod]
    public async Task An_upload_is_refused_before_anything_is_read_unless_the_place_could_be_written_now()
    {
        var t = await Papers.StartAsync();
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Offline));
        var cases = new (string Account, FilePlace Place, string Refusal)[]
        {
            ("tom", FilePlace.Of(Id("nothing"), FloorPlan), "NotFound Nodi.NotFound"),
            ("olga", FilePlace.Of(Id("B"), FloorPlan), "NotFound Nodi.NotFound"),
            ("olga", FilePlace.Of(Id("A"), FloorPlan), "Forbidden Nodi.Forbidden"),
            ("tom", FilePlace.Of(Id("a1"), FloorPlan), "Invalid Nodi.NoProperty"),
            ("tom", FilePlace.Named(Id("A"), null, "X.Unknown"), "Invalid Nodi.NoProperty"),
            ("tom", FilePlace.Named(Id("ra"), null, Host.Name), "Invalid Nodi.WrongPlace"),
            ("olga", FilePlace.OfNew(Id("A"), Document, Content), "Forbidden Nodi.Forbidden"),
            ("olga", FilePlace.OfNew(Id("B"), Document, Content), "NotFound Nodi.NotFound"),
            ("olga", FilePlace.OfNew(Id("rb"), Document, Content), "NotFound Nodi.NotFound"),
            ("tom", FilePlace.OfNew(Id("ra"), Document, Content), "Invalid Nodi.WrongParent"),
            ("tom", FilePlace.OfNew(Id("A"), Document, FloorPlan), "Invalid Nodi.NoProperty"),
            ("tom", FilePlace.Named(Id("A"), "Paper.Document", Core.Name.Name), "Invalid Nodi.WrongPlace"),
            ("tom", FilePlace.Named(Id("A"), "X.Unknown", Content.Name), "Invalid Nodi.NoType"),
            ("tom", FilePlace.OfArgument(Id("ra"), Install, Image), "NotNow Nodi.NotNow"),
            ("olga", FilePlace.OfArgument(Id("ra"), Install, Image), "Forbidden Nodi.Forbidden"),
            ("olga", FilePlace.OfArgument(Id("rb"), Install, Image), "NotFound Nodi.NotFound"),
            ("tom", FilePlace.OfArgument(Id("a1"), Install, Image), "Invalid Nodi.NoAction"),
        };
        foreach (var (account, place, refusal) in cases)
            Assert.AreEqual(refusal, Describe(await Assert.ThrowsExactlyAsync<Refused>(() => t.UploadAsync(account, place, content: new Unread()))), $"{account}: {place}");

        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        Assert.AreEqual("Invalid Nodi.NoProperty", Describe(await Assert.ThrowsExactlyAsync<Refused>(() => t.UploadAsync("tom", FilePlace.OfArgument(Id("ra"), Install, FloorPlan), content: new Unread()))));
        Assert.AreEqual("Invalid Nodi.WrongPlace", Describe(await Assert.ThrowsExactlyAsync<Refused>(() => t.UploadAsync("tom", FilePlace.Named(Id("ra"), Install.Name, Count.Name), content: new Unread()))));
        await t.Do(null, s => s.Set(Id("tom"), Core.Enabled, false));
        Assert.AreEqual("Forbidden Nodi.Disabled", Describe(await Assert.ThrowsExactlyAsync<Refused>(() => t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan), content: new Unread()))));
        Assert.IsEmpty(t.Store.Files);
    }

    [TestMethod]
    public async Task The_size_and_the_media_type_are_judged_before_anything_is_read_too()
    {
        var t = await Papers.StartAsync();
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        foreach (var (place, size, type, refusal) in new (FilePlace, int, string, string?)[]
        {
            (FilePlace.Of(Id("A"), FloorPlan), 16 << 20, "image/jpeg", null), (FilePlace.Of(Id("A"), FloorPlan), (16 << 20) + 1, "image/jpeg", "Nodi.MaxSize"),
            (FilePlace.Of(Id("A"), FloorPlan), 10, "image/gif", "Nodi.Accept"), (FilePlace.Of(Id("A"), Private), 10, "x/y", null),
            (FilePlace.Of(Id("A"), Pictures), 1_000, "image/gif", null), (FilePlace.Of(Id("A"), Pictures), 1_001, "image/gif", "Nodi.MaxSize"), (FilePlace.Of(Id("A"), Pictures), 10, "imagery/gif", "Nodi.Accept"),
            (FilePlace.Of(Id("ga"), Shots), (16 << 20) + 1, "image/png", "Nodi.MaxSize"),
            (FilePlace.OfNew(Id("A"), Document, Content), 100, "x/y", null), (FilePlace.OfNew(Id("A"), Document, Content), 101, "x/y", "Nodi.MaxSize"),
            (FilePlace.OfArgument(Id("ra"), Install, Image), 10, "application/octet-stream", null), (FilePlace.OfArgument(Id("ra"), Install, Image), 10, "application/pdf", "Nodi.Accept"),
        })
        {
            if (refusal is null)
                Assert.AreEqual(size, (await t.UploadAsync("tom", place, size, mediaType: type, content: new MemoryStream(new byte[size]))).Size);
            else
                Assert.AreEqual($"Invalid {refusal}", Describe(await Assert.ThrowsExactlyAsync<Refused>(() => t.UploadAsync("tom", place, size, mediaType: type, content: new Unread()))), $"{place}: {size} {type}");
        }
        var both = await Fails(Why.Invalid, () => t.UploadAsync("tom", FilePlace.Of(Id("A"), Pictures), 1_001, mediaType: "x/y", content: new Unread()));
        Assert.AreEqual("Nodi.MaxSize Nodi.Accept", string.Join(" ", both.Problems.Select(p => p.Name)));
        Assert.IsTrue(both.Problems.All(p => p.Property == "Paper.Pictures"));
    }

    [TestMethod]
    public async Task A_commit_judges_the_size_and_the_media_type_by_the_property_that_it_writes()
    {
        var t = await Papers.StartAsync();
        var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), Private), 2_000, mediaType: "x/y");
        await t.Do("tom", s => s.Set(Id("A"), Private, file));
        var refused = await t.Fails(Why.Invalid, "tom", s => s.Put(Id("A"), Pictures, "k", file));   // whose file tom reads, but which does not fit there
        CollectionAssert.AreEquivalent(new[] { ("Nodi.MaxSize", (Uuid?)Id("A"), "Paper.Pictures"), ("Nodi.Accept", Id("A"), "Paper.Pictures") }, refused.Problems.Select(p => (p.Name, p.Node, p.Property)).ToList());
    }

    [TestMethod]
    public async Task An_upload_that_ends_early_goes_on_too_long_or_fails_leaves_nothing()
    {
        var t = await Papers.StartAsync(files: new() { Uploads = 1, UnusedFiles = 1, UnusedBytes = 20 });
        var place = FilePlace.Of(Id("A"), FloorPlan);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => t.UploadAsync("tom", place, size: 10, content: Bytes(9)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => t.UploadAsync("tom", place, size: 10, content: Bytes(11)));
        t.Store.Creating = _ => throw new IOException("The disk is full.");
        await Assert.ThrowsExactlyAsync<IOException>(() => t.UploadAsync("tom", place));
        t.Store.Creating = null;
        await Assert.ThrowsAsync<OperationCanceledException>(() => t.Engine.UploadAsync(Id("tom"), place, "a.png", "image/png", 10, Bytes(10), new CancellationToken(canceled: true)));
        Assert.IsEmpty(t.Store.Files);
        await t.UploadAsync("tom", place, size: 20);   // none of them counts towards a limit
    }

    [TestMethod]
    public async Task What_names_a_file_that_is_not_there_for_the_writer_is_refused_like_one_that_never_existed()
    {
        var t = await Papers.StartAsync();
        await t.Do(null, s =>
        {
            AddAccount(s, "north", "second", "tim", ["north"], Management.Name);
            AddAccount(s, "root", "reader", "rita", ["A"], LiveView.Name, Management.Name);
        });
        var place = FilePlace.Of(Id("A"), Private);
        var mine = await t.UploadAsync("tom", place);

        // of another account, or for another place
        await NotThere(t, "tim", mine, s => s.Set(Id("A"), Private, mine));
        await NotThere(t, "tom", mine, s => s.Set(Id("A"), FloorPlan, mine));
        await NotThere(t, "tom", mine, s => s.Set(Id("B"), Private, mine));
        await NotThere(t, "tom", mine, s => s.Create(Core.Ambit, Id("north"), v => v.Set(Core.Name, "C").Set(Private, mine)));
        await NotThere(t, null, mine, s => s.Set(Id("A"), Private, mine));   // not even for the server, which did not create it
        var forNew = await t.UploadAsync("tom", FilePlace.OfNew(Id("A"), Document, Content));
        await NotThere(t, "tom", forNew, s => s.Create(Document, Id("B"), v => v.Set(Core.Name, "x").Set(Content, forNew)));
        await NotThere(t, "tom", forNew, s => s.Create(Paired, Id("A"), v => v.Set(Content, forNew)));

        // with another name, media type or size, or one that never existed
        foreach (var other in new[] { mine with { Name = "south.png" }, mine with { MediaType = "image/jpeg" }, mine with { Size = 11 }, Unknown })
        {
            var refused = await NotThere(t, "tom", other, s => s.Set(Id("A"), Private, other));
            Assert.AreEqual((Id("A"), "Paper.Private"), (refused.Problems[0].Node, refused.Problems[0].Property));
        }

        // that is read by others only, and then by the writer too
        await t.Do("tom", s => s.Set(Id("A"), Private, mine));
        await t.Do("tom", s => s.Set(Id("B"), Private, mine));
        await t.Do("tom", s => s.Clear(Id("A"), Private));
        await NotThere(t, "rita", mine, s => s.Set(Id("A"), FloorPlan, mine));
        await NotThere(t, "rita", mine with { Name = "x" }, s => s.Set(Id("A"), FloorPlan, mine with { Name = "x" }));
        await t.Do("tom", s => s.Put(Id("A"), Pictures, "k", mine));
        await NotThere(t, "rita", mine with { Size = 9 }, s => s.Set(Id("A"), FloorPlan, mine with { Size = 9 }));
        await t.Do("rita", s => s.Set(Id("A"), FloorPlan, mine));

        // that was deleted
        await t.Do("tom", s => { s.Clear(Id("A"), FloorPlan); s.Remove(Id("A"), Pictures, "k"); s.Clear(Id("B"), Private); });
        Assert.DoesNotContain(mine.Id, t.Store.Files);
        await NotThere(t, "tom", mine, s => s.Set(Id("A"), Private, mine));
        await NotThere(t, null, mine, s => s.Set(Id("A"), Private, mine));
    }

    [TestMethod]
    public async Task Without_the_permission_to_write_the_file_makes_no_difference()
    {
        var t = await Papers.StartAsync();
        var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, file));
        foreach (var one in new[] { file with { Name = "x" }, Unknown })
        {
            var refused = await t.Fails(Why.Forbidden, "olga", s => s.Set(Id("A"), FloorPlan, one));
            Assert.HasCount(1, refused.Problems);
        }
    }

    [TestMethod]
    public async Task Writing_the_file_that_a_cell_already_holds_changes_nothing_also_for_who_does_not_read_it()
    {
        var t = await Papers.StartAsync();
        var portrait = await t.UploadAsync("max", FilePlace.Of(Id("olga"), Portrait));
        await t.Do("max", s => s.Set(Id("olga"), Portrait, portrait));
        Assert.IsNull(t.Read("max").Get(Id("olga")).Get(Portrait));   // which only olga reads
        var last = await t.Do("max", s => s.Set(Id("olga"), Portrait, portrait));
        Assert.AreEqual(last, await t.Do("max", s => s.Set(Id("olga"), Portrait, portrait)));
        await NotThere(t, "max", portrait, s => s.Set(Id("max"), Portrait, portrait));
        await NotThere(t, "max", portrait with { Name = "x" }, s => s.Set(Id("olga"), Portrait, portrait with { Name = "x" }));
    }

    [TestMethod]
    public async Task What_a_commit_writes_itself_does_not_make_a_file_there()
    {
        var t = await Papers.StartAsync();
        var none = Unknown;
        await NotThere(t, "tom", none, s => { s.Set(Id("A"), FloorPlan, none); s.Set(Id("B"), FloorPlan, none); s.Put(Id("A"), Pictures, "k", none); });

        // an initial value that is computed from a write that is then overwritten
        await NotThere(t, "tom", none, s =>
        {
            var node = s.Create(Paired, Id("A"), v => v.Set(Content, none));
            s.Clear(node, Content);
        });
        Assert.IsEmpty(t.Store.Named);
    }

    [TestMethod]
    public async Task A_file_moves_with_one_commit_and_an_initial_value_can_name_it_too()
    {
        var t = await Papers.StartAsync();
        var file = await t.UploadAsync("tom", FilePlace.OfNew(Id("A"), Paired, Content));
        await t.Do("tom", s => s.Create(Paired, Id("A"), v => v.Set(Content, file), Id("paired")));
        Assert.AreEqual(file, t.Read("olga").Get(Id("paired")).Get(Copied));
        await t.Do("tom", s =>
        {
            s.Delete(Id("paired"));
            s.Create(Document, Id("B"), v => v.Set(Core.Name, "moved").Set(Content, file), Id("moved"));
        });
        Assert.AreEqual(file, t.Read("tom").Get(Id("moved")).Get(Content));
        Assert.Contains(file.Id, t.Store.Files);
        await t.Do("tom", s => s.Delete(Id("moved")));
        Assert.IsEmpty(t.Store.Files);
    }

    [TestMethod]
    public async Task Whoever_writes_an_account_uploads_for_it_only_if_it_cannot_do_more()
    {
        var t = await Papers.StartAsync();
        await t.Do(null, s => s.Put(Id("manager"), Core.Permissions, Core.ManageAccounts.Name, true));
        var file = await t.UploadAsync("max", FilePlace.Of(Id("olga"), Portrait));
        await t.Do("max", s => s.Set(Id("olga"), Portrait, file));
        Assert.AreEqual("Nodi.DoesMore", (await Fails(Why.Forbidden, () => t.UploadAsync("max", FilePlace.Of(Id("ada"), Portrait), content: new Unread()))).Name);
        Assert.AreEqual("Nodi.DoesMore", (await t.Fails(Why.Forbidden, "max", s => s.Clear(Id("ada"), Portrait))).Name);
    }

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3), DataRow(4)]
    public async Task In_random_worlds_an_upload_is_refused_exactly_where_its_use_would_be(int seed)
    {
        var random = new Random(seed);
        var t = await Papers.StartAsync();
        for (var i = 0; i < 150; i++)
        {
            try
            {
                await t.Do(null, s => Randomly.Writes(random, t.Read(), s));
            }
            catch (Refused)
            {
            }
        }
        await t.Do(null, s =>
        {
            foreach (var recorder in t.Read().OfType(Recorder))
                s.Set(recorder.Id, State, Randomly.Pick(random, [RecorderState.Online, RecorderState.Offline]));
        });
        var (all, accounts) = (t.Read().World.Nodes.Select(n => n.Key).Order().ToList(), t.Read().OfType(Core.Account).Where(a => a.Get(Core.Enabled)).Select(a => a.Id).Order().ToList());
        var (accepted, refused) = (0, new SortedDictionary<string, int>());
        for (var i = 0; i < 3_000; i++)
        {
            var account = random.Next(2) == 0 ? Randomly.Pick(random, accounts) : Id(Randomly.Pick(random, ["boss", "ada", "tom", "max", "olga"]));   // most of the others see nothing
            if (!accounts.Contains(account))
                continue;
            var (node, none) = (Randomly.Pick(random, all), Unknown);
            var (place, use) = random.Next(6) switch
            {
                0 => (FilePlace.Of(node, FloorPlan), (Action<Scope>)(s => s.Set(node, FloorPlan, none))),
                1 => (FilePlace.Of(node, Pictures), s => s.Put(node, Pictures, "k", none)),
                2 => (FilePlace.Of(node, Private), s => s.Set(node, Private, none)),
                3 => (FilePlace.Of(node, Portrait), s => s.Set(node, Portrait, none)),
                4 => (FilePlace.OfNew(node, Document, Content), s => s.Create(Document, node, v => v.Set(Core.Name, "d").Set(Content, none))),
                _ => (FilePlace.OfArgument(node, Install, Image), null!),
            };
            // the use with a file that is not there is refused for the file only where nothing else is in its way
            var expected = Describe(await Assert.ThrowsExactlyAsync<Refused>(async () =>
            {
                if (use is null)
                    await t.Engine.InvokeAsync(account, node, Install, v => v.Set(Image, none));
                else
                {
                    var scope = t.Engine.Begin(account);
                    use(scope);
                    await scope.CommitAsync();
                }
            }));
            if (expected == "NotFound Nodi.NoFile" && place.TypeOrAction == Document.Name && t.Read().Get(node).Type != Core.Ambit)
                expected = "Invalid Nodi.WrongParent";   // which is found only once everything is allowed
            var found = "NotFound Nodi.NoFile";
            try
            {
                var file = await t.Engine.UploadAsync(account, place, "a.png", "image/png", 1, Bytes(1));
                t.Engine.OpenFile(file.Id).Dispose();
                t.Time.Now += TimeSpan.FromHours(1);   // which none of them outlives
                accepted++;
            }
            catch (Refused e)
            {
                found = Describe(e);
                refused[found] = refused.GetValueOrDefault(found) + 1;
            }
            Assert.AreEqual(expected, found, $"seed {seed}, {i}: {NameOf(account)} {place}");
        }
        Assert.IsTrue(accepted > 50 && refused.Count >= 6, $"{accepted} accepted, {string.Join(", ", refused)}");
    }

    // ---- unused files (B4) ----

    [TestMethod]
    public async Task An_unused_file_is_deleted_after_an_hour_and_one_that_is_used_is_not()
    {
        var t = await Papers.StartAsync();
        var (used, unused) = (await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan)), await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan)));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, used));
        t.Time.Now += TimeSpan.FromMinutes(59);
        var later = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        Assert.HasCount(3, t.Store.Files);
        t.Time.Now += TimeSpan.FromMinutes(1);
        await EventuallyAsync(() => t.Store.Files.Count == 2, "the unused file is deleted");
        CollectionAssert.AreEquivalent(new[] { used.Id, later.Id }, t.Store.Files.ToList());
        await NotThere(t, "tom", unused, s => s.Set(Id("A"), FloorPlan, unused));
        await NotThere(unused, () => Task.FromResult(t.Engine.OpenFile(unused.Id)));
        var due = t.Time.Now + TimeSpan.FromMinutes(59);
        Assert.IsTrue(t.Time.HasTimerAt(due));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, later));
        Assert.IsFalse(t.Time.HasTimerAt(due), "nothing waits for a file that is used");
        CollectionAssert.AreEqual(new[] { later.Id }, t.Store.Files.ToList(), "what it replaced is deleted at once");
        t.Time.Now += TimeSpan.FromHours(2);
        await Task.Delay(50);
        Assert.IsNotNull(t.Engine.OpenFile(later.Id));
    }

    [TestMethod]
    public async Task Permissions_that_are_revoked_during_an_upload_refuse_its_use()
    {
        var t = await Papers.StartAsync();
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        t.Store.Creating = _ => { started.SetResult(); return go.Task; };
        var upload = t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        await started.Task;
        await t.Do(null, s => s.Remove(Id("technician"), Core.Permissions, Management.Name));
        go.SetResult();
        var file = await upload;
        await t.Fails(Why.NotFound, "tom", s => s.Set(Id("ra"), Host, "x"));
        await t.Fails(Why.Forbidden, "tom", s => s.Set(Id("A"), FloorPlan, file));
        Assert.HasCount(1, t.Store.Files);
        t.Time.Now += TimeSpan.FromHours(1);
        await EventuallyAsync(() => t.Store.Files.Count == 0, "the file is deleted");
    }

    [TestMethod]
    public async Task Each_account_has_limits_which_what_it_uses_does_not_count_towards()
    {
        var t = await Papers.StartAsync(files: new() { Uploads = 2, UnusedFiles = 3, UnusedBytes = 100 });
        await t.Do(null, s => AddAccount(s, "north", "second", "tim", ["north"], Management.Name));
        var place = FilePlace.Of(Id("A"), FloorPlan);
        async Task TooMany(int size) => Assert.AreEqual("Nodi.TooManyUploads", (await Fails(Why.NotNow, () => t.UploadAsync("tom", place, size, content: new Unread()))).Name);

        // at the same time
        var go = new TaskCompletionSource();
        t.Store.Creating = _ => go.Task;
        var uploads = new[] { t.UploadAsync("tom", place, 30), t.UploadAsync("tom", place, 30) };
        await TooMany(0);
        var others = t.UploadAsync("tim", place, 100);
        go.SetResult();
        await others;
        var files = await Task.WhenAll(uploads);

        // together, exactly up to the limit
        await TooMany(41);
        await Fails(Why.Invalid, () => t.Engine.UploadAsync(Id("tom"), place, "a.png", "image/png", long.MaxValue, new Unread()));
        var third = await t.UploadAsync("tom", place, 40);
        await TooMany(0);

        // what is used, or deleted, no longer counts
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, files[0]));
        await TooMany(31);
        await t.UploadAsync("tom", place, 30);
        t.Time.Now += TimeSpan.FromHours(1);
        await EventuallyAsync(() => t.Store.Files.Count == 1, "the others are deleted");
        await t.UploadAsync("tom", place, 100);
        Assert.DoesNotContain(third.Id, t.Store.Files);
    }

    [TestMethod]
    public async Task A_size_that_is_beyond_every_limit_does_not_overflow_it()
    {
        var huge = new Property<FileRef>("X.Huge") { MaxSize = long.MaxValue };
        var t = await TestServer.StartAsync(s => s.Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [huge] }] }));
        await t.UploadAsync("tom", FilePlace.Of(Id("A"), huge));
        await Fails(Why.NotNow, () => t.Engine.UploadAsync(Id("tom"), FilePlace.Of(Id("A"), huge), "a", "x/y", long.MaxValue, new Unread()));
    }

    [TestMethod]
    public async Task A_commit_that_is_not_stored_leaves_the_file_unused_and_one_that_is_being_stored_keeps_it()
    {
        var t = await Papers.StartAsync();
        var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        t.Store.Saving = _ => throw new IOException("The disk is full.");
        await Assert.ThrowsExactlyAsync<IOException>(() => t.Do("tom", s => s.Set(Id("A"), FloorPlan, file)));
        Assert.HasCount(1, t.Store.Files);

        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        t.Store.Saving = _ => { started.TrySetResult(); return go.Task; };
        var other = await t.UploadAsync("tom", FilePlace.Of(Id("B"), FloorPlan));
        var commit = t.Do("tom", s => s.Set(Id("A"), FloorPlan, file));
        await started.Task;
        t.Time.Now += TimeSpan.FromHours(1);   // while the commit is on its way to the disk
        await EventuallyAsync(() => !t.Store.Files.Contains(other.Id), "the other is deleted");
        go.SetResult();
        await commit;
        Assert.AreEqual(file.Size, t.Engine.OpenFile(Id("olga"), Id("A"), FloorPlan, file.Id).Length);

        // the same, but the commit fails: then its time is over
        (started, go) = (new(), new());
        var late = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        commit = t.Do("tom", s => s.Set(Id("A"), FloorPlan, late));
        await started.Task;
        t.Time.Now += TimeSpan.FromHours(1);
        go.SetException(new IOException("The disk is full."));
        await Assert.ThrowsExactlyAsync<IOException>(() => commit);
        await EventuallyAsync(() => t.Store.Files.Count == 1, "it is deleted");
    }

    // ---- actions ----

    [TestMethod]
    public async Task A_handler_opens_the_files_that_its_caller_uploaded_or_reads()
    {
        var read = new List<string>();
        var t = await Papers.StartAsync(async c =>
        {
            foreach (var bytes in new[] { c.OpenFile(Image) }.Concat(c.Arguments.Get(Parts).Values.Select(c.OpenFile)))
            {
                using var reader = new StreamReader(bytes, Encoding.UTF8);
                read.Add(await reader.ReadToEndAsync());
            }
        });
        await t.Do(null, s => { s.Set(Id("ra"), State, RecorderState.Online); s.Set(Id("rb"), State, RecorderState.Online); });
        Task<FileRef> Upload(FilePlace place, string text) => t.UploadAsync("tom", place, text.Length, content: new MemoryStream(Encoding.UTF8.GetBytes(text)));
        var (image, part) = (await Upload(FilePlace.OfArgument(Id("ra"), Install, Image), "image"), await Upload(FilePlace.OfArgument(Id("ra"), Install, Parts), "part"));
        await t.Invoke("tom", "ra", Install, v => v.Set(Image, image).Put(Parts, "p", part));
        Assert.AreEqual("image part", string.Join(" ", read));
        await t.Invoke("tom", "ra", Install, v => v.Set(Image, image));   // an invocation does not use it up

        // of a node that the caller reads, but not for another place, another account, or an unknown one
        var plan = await Upload(FilePlace.Of(Id("A"), FloorPlan), "plan");
        async Task Refuses(string account, string recorder, FileRef file)
        {
            var refused = await NotThere(file, () => t.Invoke(account, recorder, Install, v => v.Set(Image, file)));
            Assert.AreEqual((null, "Paper.Image"), (refused.Problems[0].Node, refused.Problems[0].Property));
            Assert.AreEqual("Nodi.NoFile", t.Engine.FormOf(Id(account), Id(recorder), Install, v => v.Set(Image, file)).Problems.Single().Name);
        }
        await Refuses("tom", "ra", plan);
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, plan));
        await t.Invoke("tom", "ra", Install, v => v.Set(Image, plan));
        await Refuses("tom", "ra", plan with { Name = "x" });
        await Refuses("tom", "rb", image);
        await Refuses("ada", "ra", image);
        await Refuses("tom", "ra", Unknown);
        await Refuses("tom", "ra", part);   // for another argument
    }

    [TestMethod]
    public async Task A_handler_can_store_what_it_received_or_created_also_after_renewing_its_scope()
    {
        FileRef? made = null;
        var t = await Papers.StartAsync(async c =>
        {
            var before = await c.Scope.CreateFileAsync("before.png", "image/png", Bytes(1));
            c.Renew();
            made = await c.Scope.CreateFileAsync("after.png", "image/png", Bytes(7));
            var ambit = c.Node.Parent!.Id;
            c.Scope.Put(ambit, Pictures, "before", before);
            c.Scope.Put(ambit, Pictures, "after", made);
            c.Scope.Set(ambit, Private, c.Arguments.Get(Image));
        });
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        var image = await t.UploadAsync("tom", FilePlace.OfArgument(Id("ra"), Install, Image));
        await t.Invoke("tom", "ra", Install, v => v.Set(Image, image));
        var site = t.Read("tom").Get(Id("A"));
        Assert.AreEqual((image, 7L), (site.Get(Private), made!.Size));
        Assert.AreEqual(made, site.Get(Pictures)["after"]);
        Assert.HasCount(3, t.Store.Files);
        t.Time.Now += TimeSpan.FromHours(1);
        await Task.Delay(50);
        Assert.HasCount(3, t.Store.Files, "all of them are used");

        // what one scope has created is not there for another
        var (scope, other) = (t.Begin(), t.Begin());
        var file = await scope.CreateFileAsync("a.png", "image/png", Bytes(1));
        other.Set(Id("B"), FloorPlan, file);
        await NotThere(file, () => other.CommitAsync());
        scope.Set(Id("B"), FloorPlan, file);
        await scope.CommitAsync();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => t.Begin().CreateFileAsync("a/b", "image/png", Bytes(1)));
    }

    [TestMethod]
    public async Task The_limits_of_accounts_do_not_apply_to_what_server_code_creates()
    {
        var t = await Papers.StartAsync(files: new() { Uploads = 0, UnusedFiles = 0, UnusedBytes = 0 });
        await Fails(Why.NotNow, () => t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan), content: new Unread()));
        var scope = t.Begin();
        scope.Set(Id("A"), FloorPlan, await scope.CreateFileAsync("a.png", "image/png", Bytes(1)));
        await scope.CommitAsync();
    }

    [TestMethod]
    public async Task A_file_that_moves_out_of_the_callers_view_is_still_there_for_the_handler_that_received_it()
    {
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        var t = await Papers.StartAsync(async c =>
        {
            started.SetResult();
            await go.Task;
            c.Renew();
            c.Scope.Set(c.Node.Parent!.Id, Private, c.Arguments.Get(Image));
        });
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        var plan = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, plan));
        var invocation = t.Invoke("tom", "ra", Install, v => v.Set(Image, plan));
        await started.Task;
        await t.Do(null, s => { s.Clear(Id("A"), FloorPlan); s.Set(Id("olga"), Portrait, plan); });
        await NotThere(t, "tom", plan, s => s.Set(Id("A"), Private, plan));   // tom could no longer do it
        go.SetResult();
        await invocation;
        Assert.AreEqual(plan, t.Read("tom").Get(Id("A")).Get(Private));
    }

    [TestMethod]
    public async Task A_file_that_a_handler_received_is_there_until_the_handler_has_finished()
    {
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        var t = await Papers.StartAsync(async c =>
        {
            started.SetResult();
            await go.Task;
            c.OpenFile(Image).Dispose();
            if (c.Arguments.Has(Count))
                c.Scope.Set(c.Node.Parent!.Id, Private, c.Arguments.Get(Image));
        });
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        foreach (var isStored in new[] { false, true })
        {
            (started, go) = (new(), new());
            var (image, other) = (await t.UploadAsync("tom", FilePlace.OfArgument(Id("ra"), Install, Image)), await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan)));
            var invocation = t.Invoke("tom", "ra", Install, v => { v.Set(Image, image); if (isStored) v.Set(Count, 1); });
            await started.Task;
            t.Time.Now += TimeSpan.FromHours(1);
            await EventuallyAsync(() => !t.Store.Files.Contains(other.Id), "the other is deleted");
            await Task.Delay(50);
            Assert.Contains(image.Id, t.Store.Files);
            go.SetResult();
            await invocation;
            Assert.AreEqual(isStored, t.Store.Files.Contains(image.Id), "deleted when the handler has finished, unless it has stored it");
        }
    }

    [TestMethod]
    public async Task A_file_that_is_deleted_while_a_handler_has_it_is_gone_for_the_handler_too()
    {
        var (started, go, opened) = (new TaskCompletionSource(), new TaskCompletionSource(), (Refused?)null);
        var t = await Papers.StartAsync(async c =>
        {
            started.SetResult();
            await go.Task;
            opened = Assert.ThrowsExactly<Refused>(() => c.OpenFile(Image));
            c.Renew();
            c.Scope.Set(c.Node.Parent!.Id, Private, c.Arguments.Get(Image));
        });
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        var plan = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, plan));
        var invocation = t.Invoke("tom", "ra", Install, v => v.Set(Image, plan));
        await started.Task;
        await t.Do("tom", s => s.Clear(Id("A"), FloorPlan));
        go.SetResult();
        await NotThere(plan, () => invocation);
        Assert.AreEqual("Nodi.NoFile", opened!.Name);
        Assert.IsEmpty(t.Store.Files);
    }

    [TestMethod]
    public async Task A_handler_that_opens_an_argument_which_was_left_out_fails()
    {
        var optional = new Property<FileRef>("X.File");
        var act = new NodeAction("X.Act", LiveView) { Arguments = [optional] };
        var t = await TestServer.StartAsync(s => s.Load(new Module("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = LiveView, Actions = [act] }] })
            .Handle(act, c => { c.OpenFile(optional); return Task.CompletedTask; }));
        await Assert.ThrowsExactlyAsync<Failed>(() => t.Invoke("olga", "a1", act));
        Assert.HasCount(1, t.Faults);
    }

    // ---- downloading (B6) ----

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3)]
    public async Task In_random_worlds_an_account_opens_exactly_the_files_that_its_view_names_where_it_names_them(int seed)
    {
        var random = new Random(seed);
        var t = await Papers.StartAsync();
        var uploaded = new List<FileRef>();
        for (var i = 0; i < 120; i++)
            await RandomWriteAsync(t, random, uploaded);
        Valued<FileRef>[] properties = [FloorPlan, Pictures, Private, Content, Copied, Shots, Portrait];
        var (nodes, files) = (t.Read().World.Nodes.Select(n => n.Key).Append(Id("nothing")).ToList(), uploaded.Select(f => f.Id).Append(Uuid.NewRandom()).ToList());
        var (opened, refused) = (0, 0);
        foreach (var account in new[] { "boss", "ada", "tom", "olga", "gus", "max" })
        {
            var view = t.Read(account);
            foreach (var (node, property, file) in nodes.SelectMany(n => properties.SelectMany(p => files.Select(f => (n, p, f)))))
            {
                var named = view.Find(node) is not { } there ? null : property switch
                {
                    Property<FileRef> one => there.Get(one) is { } held && held.Id == file ? held : null,
                    Map<FileRef> map => there.Get(map).Values.FirstOrDefault(f => f.Id == file),
                    _ => there.Get((Refs<FileRef>)property).Values.FirstOrDefault(f => f.Id == file),
                };
                try
                {
                    Assert.AreEqual(named, t.Engine.FindFile(Id(account), node, property.Name, file));
                    Assert.AreEqual(named!.Size, t.Engine.OpenFile(Id(account), node, property, file).Length);
                    opened++;
                }
                catch (Refused e)
                {
                    Assert.IsNull(named, $"{account} {NameOf(node)} {property}");
                    Assert.AreEqual(new Problem(Why.NotFound, "Nodi.NoFile", $"There is no file {file}."), e.Problems.Single());
                    refused++;
                }
            }
        }
        Assert.IsTrue(opened > 60 && refused > 1_000, $"{opened} opened, {refused} refused");
        await NotThere(Unknown with { Id = files[0] }, () => Task.FromResult(t.Engine.FindFile(Id("boss"), Id("A"), "X.Unknown", files[0])));
    }

    // ---- when files are deleted (B7, B8) ----

    /// <summary>Uploads a file, or takes one that is already there, and writes, moves, shares, replaces or removes files.</summary>
    /// <returns>The file that it uploaded.</returns>
    private static async Task<FileRef?> RandomWriteAsync(TestServer t, Random random, List<FileRef> uploaded)
    {
        var ambits = t.Read().OfType(Core.Ambit).Select(a => a.Id).Order().ToList();
        var (ambit, key) = (Randomly.Pick(random, ambits), $"{random.Next(4)}");
        var named = t.Read().World.Nodes.SelectMany(n => n.Value.All.Select(f => f.Held.File)).OfType<FileRef>().DistinctBy(f => f.Id).OrderBy(f => f.Id).ToList();
        var known = named.Count > 0 && random.Next(3) == 0 ? Randomly.Pick(random, named) : null;
        FileRef? made = null;
        async Task<FileRef> FileFor(FilePlace place)
        {
            if (known is not null)
                return known;
            if (random.Next(4) == 0)
                await Assert.ThrowsAsync<InvalidDataException>(() => t.UploadAsync("boss", place, 10, content: Bytes(9)));
            made = await t.UploadAsync("boss", place, random.Next(1, 50));
            uploaded.Add(made);
            return made;
        }
        try
        {
            switch (random.Next(12))
            {
                case 0 or 1: { var file = await FileFor(FilePlace.Of(ambit, FloorPlan)); await t.Do("boss", s => s.Set(ambit, FloorPlan, file)); break; }
                case 2 or 3: { var file = await FileFor(FilePlace.Of(ambit, Pictures)); await t.Do("boss", s => s.Put(ambit, Pictures, key, file)); break; }
                case 4: { var file = await FileFor(FilePlace.Of(ambit, Private)); await t.Do("boss", s => s.Set(ambit, Private, file)); break; }
                case 5: { var file = await FileFor(FilePlace.OfNew(ambit, Document, Content)); await t.Do("boss", s => s.Create(Document, ambit, v => v.Set(Core.Name, "d").Set(Content, file))); break; }
                case 6: { var file = await FileFor(FilePlace.OfNew(ambit, Paired, Content)); await t.Do("boss", s => s.Create(Paired, ambit, v => v.Set(Content, file))); break; }
                case 7: { var file = await FileFor(FilePlace.Of(Id("ga"), Shots)); await t.Do("boss", s => s.Put(Id("ga"), Shots, Id(random.Next(2) == 0 ? "a1" : "a2"), file)); break; }
                case 8: await t.Do("boss", s => { s.Clear(ambit, FloorPlan); s.Remove(ambit, Pictures, key); }); break;
                case 9: await t.Do("boss", s => { s.Clear(ambit, Private); s.Put(ambit, Pictures, key, s.Get(ambit).Get(Private)!); }); break;
                case 10 when ambits.Count < 8: await t.Do("boss", s => s.Create(Core.Ambit, ambit, v => v.Set(Core.Name, "more"))); break;
                default:
                {
                    var nodes = t.Read().OfType(Document).Concat(t.Read().OfType(Paired)).Concat(t.Read().OfType(Core.Ambit).Where(a => a.Get(Core.Name) == "more")).Select(n => n.Id).Order().ToList();
                    if (nodes.Count > 0)
                        await t.Do("boss", s => s.Delete(Randomly.Pick(random, nodes)));
                    break;
                }
            }
        }
        catch (Refused e) when (e.Name is not "Nodi.NoFile")
        {
        }
        return made;
    }

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3), DataRow(4)]
    public async Task After_each_commit_the_store_holds_the_files_that_facts_name_and_those_that_are_unused(int seed)
    {
        var random = new Random(seed);
        var t = await Papers.StartAsync();
        var (uploaded, ever, unused, deleted) = (new List<FileRef>(), new HashSet<Uuid>(), 0, 0);
        for (var i = 0; i < 400; i++)
        {
            await RandomWriteAsync(t, random, uploaded);
            var named = t.Read().World.Nodes.SelectMany(n => n.Value.All.Select(f => f.Held.File?.Id)).OfType<Uuid>().ToHashSet();
            Assert.IsTrue(named.SetEquals(t.Store.Named), "the store knows which facts name files");
            ever.UnionWith(named);
            var expected = named.Concat(uploaded.Select(f => f.Id).Where(f => !ever.Contains(f))).ToHashSet();
            Assert.IsTrue(expected.SetEquals(t.Store.Files), $"seed {seed}, {i}: {Randomly.Difference(expected.Select(f => $"{f}").ToHashSet(), t.Store.Files.Select(f => $"{f}").ToHashSet())}");
            foreach (var file in named)
                Assert.IsTrue(t.Read().World.Naming(file).ToHashSet().SetEquals(CellsNaming(t.Read().World, file)));
            (unused, deleted) = (expected.Count - named.Count, ever.Count - named.Count);
        }
        Assert.IsTrue(ever.Count > 80 && deleted > 40, $"{ever.Count} files were named, {deleted} deleted, {unused} are unused");

        t.Time.Now += TimeSpan.FromHours(1);
        await EventuallyAsync(() => t.Store.Files.SetEquals(t.Store.Named), "the unused files are deleted");
        var again = await t.RestartAsync();
        Assert.IsTrue(again.Store.Files.SetEquals(t.Store.Files) && again.Read().World.Nodes.SelectMany(n => n.Value.All).Where(f => f.Held.File is not null).All(f => again.Read().World.Names(f.Held.File!)));
    }

    private static IEnumerable<Cell> CellsNaming(World world, Uuid file) => world.Nodes.SelectMany(n => n.Value.All.Where(f => f.Held.File?.Id == file).Select(f => Cell.Fact(n.Key, f.Property, f.Key)));

    [TestMethod]
    public async Task An_unused_file_does_not_survive_a_restart_and_the_files_of_a_module_that_is_not_loaded_do()
    {
        var t = await Papers.StartAsync();
        var files = new Dictionary<string, FileRef>();
        foreach (var ambit in new[] { "A", "B" })
        {
            files[ambit] = await t.UploadAsync("tom", FilePlace.Of(Id(ambit), FloorPlan));
            await t.Do("tom", s => s.Set(Id(ambit), FloorPlan, files[ambit]));
        }
        var unused = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));

        var without = await t.RestartAsync(s => LoadInto(s));
        CollectionAssert.AreEquivalent(files.Values.Select(f => f.Id).ToList(), without.Store.Files.ToList());
        await NotThere(unused, () => Task.FromResult(without.Engine.OpenFile(unused.Id)));
        await NotThere(files["A"], () => Task.FromResult(without.Engine.FindFile(Id("tom"), Id("A"), FloorPlan.Name, files["A"].Id)));
        await without.Do("tom", s => s.Delete(Id("B")));

        var with = await without.RestartAsync(s => { LoadInto(s); s.Load(Papers.Module).Handle(Install, _ => Task.CompletedTask); });
        CollectionAssert.AreEqual(new[] { files["A"].Id }, with.Store.Files.ToList());
        Assert.AreEqual(files["A"], with.Read("olga").Get(Id("A")).Get(FloorPlan));
        Assert.AreEqual(files["A"].Size, with.Engine.OpenFile(Id("olga"), Id("A"), FloorPlan, files["A"].Id).Length);
        var forgetting = await with.RestartAsync(s => LoadInto(s));
        await forgetting.Engine.ForgetAsync("Paper");
        Assert.IsEmpty(forgetting.Store.Files);
    }

    [TestMethod]
    public async Task A_file_that_a_commit_writes_to_a_node_which_it_deletes_is_not_kept()
    {
        var t = await Papers.StartAsync();
        foreach (var isFirst in new[] { true, false })
        {
            await t.Do("tom", s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "C"), Id($"C{isFirst}")));
            var (node, file) = (Id($"C{isFirst}"), await t.UploadAsync("tom", FilePlace.Of(Id($"C{isFirst}"), FloorPlan)));
            var scope = t.Begin("tom");
            if (isFirst)
                scope.Set(node, FloorPlan, file);
            scope.Delete(node);
            if (!isFirst)
                scope.Set(node, FloorPlan, file);
            await scope.CommitAsync();
            Assert.IsNull(t.Read().World.Find(node));
        }
        t.Time.Now += TimeSpan.FromHours(1);
        await EventuallyAsync(() => t.Store.Files.Count == 0, "the files are deleted");
    }

    // ---- faults of modules, and servers without files ----

    [TestMethod]
    public async Task A_formula_that_names_a_file_which_no_property_holds_gives_no_initial_value()
    {
        FileRef? named = null;
        var logo = new Property<FileRef>("X.Logo") { InitialFrom = _ => named };
        void Load(Server s) => s.Load(Papers.Module).Handle(Install, _ => Task.CompletedTask).Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [logo] }] });
        var t = await Papers.StartAsync();
        var plan = await t.UploadAsync("tom", FilePlace.Of(Id("A"), FloorPlan));
        await t.Do("tom", s => s.Set(Id("A"), FloorPlan, plan));

        foreach (var none in new[] { Unknown, plan with { Name = "other.png" } })
        {
            named = none;
            var broken = await t.RestartAsync(s => { LoadInto(s); Load(s); });
            Assert.IsFalse(broken.Read().Get(Id("A")).Has(logo));
            Assert.IsTrue(broken.Faults.Any(f => f == "the initial value of X.Logo"));
            await broken.Do("tom", s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "C"), Id("C")));
            Assert.IsFalse(broken.Read().Get(Id("C")).Has(logo));
        }

        named = plan;
        var works = await t.RestartAsync(s => { LoadInto(s); Load(s); });
        Assert.AreEqual(plan, works.Read().Get(Id("B")).Get(logo));
        Assert.IsEmpty(works.Faults);
        await works.Do("tom", s => { s.Clear(Id("A"), FloorPlan); s.Clear(Id("A"), logo); });
        Assert.HasCount(1, works.Store.Files, "other ambits name it");
    }

    [TestMethod]
    public async Task A_server_whose_store_holds_no_files_refuses_them()
    {
        var server = LoadInto(new Server()).Load(Papers.Module).Handle(Install, _ => Task.CompletedTask);
        var engine = await server.StartAsync();
        await engine.DoAsync(Fill);
        Assert.AreEqual("Nodi.NoFiles", (await Fails(Why.Invalid, () => engine.UploadAsync(Id("tom"), FilePlace.Of(Id("A"), FloorPlan), "a.png", "image/png", 1, new Unread()))).Name);
        Assert.AreEqual("Nodi.NoFiles", (await Fails(Why.Invalid, () => engine.Begin().CreateFileAsync("a.png", "image/png", new Unread()))).Name);
        await NotThere(Unknown with { Id = Id("x") }, () => Task.FromResult(engine.OpenFile(Id("x"))));
    }
}
