using System.Text.Json.Nodes;
using Nodi.GuiConsole;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Files in the console: how they are shown, choosing one for each kind of place, what is refused and why, and saving one.</summary>
[TestClass]
public sealed class FileTests
{
    private string _folder = null!;

    /// <summary>What the tests save files in and choose them from.</summary>
    [TestInitialize]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("nodi-console-").FullName;

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    /// <summary>A file on this computer, with bytes that depend on its size.</summary>
    private string Local(string name, int size = 10)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, BytesOf(size));
        return path;
    }

    private static byte[] BytesOf(int size) => ((MemoryStream)Papers.Bytes(size)).ToArray();

    private static T EditorOf<T>(Field? field) where T : Editor => (T)((ValueField)field!).Editor;

    private static Task UploadAsync(Connected c, FileEditor editor, string path, CancellationToken cancelled = default)
        => editor.UploadAsync(c.Connection, path, new ProblemTexts(c.Copy), cancelled);

    /// <summary>Writes files into every shape of property at site A and group ga, as the server's own code can.</summary>
    private static async Task<Dictionary<string, FileRef>> FillAsync(TestServer test)
    {
        var plan = await test.UploadAsync("ada", FilePlace.Of(Id("A"), Papers.FloorPlan), 2_000, "plan.png");
        var (north, south) = (await test.UploadAsync("ada", FilePlace.Of(Id("A"), Papers.Pictures), 20, "north.png"), await test.UploadAsync("ada", FilePlace.Of(Id("A"), Papers.Pictures), 30, "south.png"));
        var shot = await test.UploadAsync("ada", FilePlace.Of(Id("ga"), Papers.Shots), 40, "shot.png");
        await test.Do("ada", s =>
        {
            s.Set(Id("A"), Papers.FloorPlan, plan);
            s.Put(Id("A"), Papers.Pictures, "s", south);
            s.Put(Id("A"), Papers.Pictures, "n", north);
            s.Put(Id("ga"), Papers.Shots, Id("a1"), shot);
        });
        return new[] { plan, north, south, shot }.ToDictionary(f => f.Name);
    }

    // ---- showing ----

    [TestMethod]
    public async Task A_file_is_shown_by_its_name_and_size_and_can_be_saved_from_every_shape_of_property()
    {
        var test = await Papers.StartAsync();
        var files = await FillAsync(test);
        await using var c = await Connected.StartAsync(test, "ada");

        var site = NodeDetails.Of(c.Copy, Id("A"))!.Properties.ToDictionary(r => r.Property.Name);
        var group = NodeDetails.Of(c.Copy, Id("ga"))!.Properties.ToDictionary(r => r.Property.Name);

        Assert.AreEqual("plan.png (2 KiB)", site["Paper.FloorPlan"].Text);
        Assert.IsTrue(site["Paper.FloorPlan"].Files is [{ Key: null, Of: null } only] && only.File == files["plan.png"]);
        Assert.AreEqual("n: north.png (20 B)\ns: south.png (30 B)", site["Paper.Pictures"].Text);
        CollectionAssert.AreEqual(new[] { new FileLink(files["north.png"], "n"), new FileLink(files["south.png"], "s") }, site["Paper.Pictures"].Files.ToArray());
        Assert.IsEmpty(site["Paper.Private"].Files, "it holds nothing");
        Assert.IsEmpty(site["Nodi.Name"].Files, "it does not hold files");
        var shot = group["Paper.Shots"];
        Assert.AreEqual($"{shot.Links.Single().Label}: shot.png (40 B)", shot.Text);
        CollectionAssert.AreEqual(new[] { new FileLink(files["shot.png"], Of: shot.Links.Single()) }, shot.Files.ToArray());
        Assert.AreEqual(Id("a1"), shot.Links.Single().Id);
        var record = site["Paper.FloorPlan"].Property with { ValueType = JsonNode.Parse("""{"record": []}""") };
        Assert.IsEmpty(NodeDetails.RowOf(c.Copy, c.Copy.Get(Id("A")), record, [new Fact(Id("A"), "Paper.FloorPlan", null, c.Held(Id("A"), "Paper.FloorPlan"))]).Files, "a record that looks like one is not a file");
    }

    [TestMethod]
    [DataRow(0L, "0 B")]
    [DataRow(1023L, "1023 B")]
    [DataRow(1024L, "1 KiB")]
    [DataRow(1536L, "1.5 KiB")]
    [DataRow(16L * 1024 * 1024, "16 MiB")]
    [DataRow(3L << 40, "3 TiB")]
    [DataRow(2048L << 40, "2048 TiB")]
    public void A_size_is_shown_in_the_unit_that_fits(long bytes, string text) => Assert.AreEqual(text, Files.SizeOf(bytes));

    [TestMethod]
    public async Task The_description_says_which_files_a_property_can_hold()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        GuiConsole.PropertyInfo Property(string type, string name) => c.TypeOf(type).FindProperty(name)!;

        Assert.AreEqual("image/png, image/jpeg; at most 16 MiB", Files.LimitsOf(Property("Nodi.Ambit", "Paper.FloorPlan")));
        Assert.AreEqual("at most 100 B", Files.LimitsOf(Property("Paper.Document", "Paper.Content")));
        Assert.IsTrue(Property("Nodi.Ambit", "Paper.Pictures").HoldsFiles);
        Assert.IsFalse(Property("Nodi.Ambit", "Nodi.Name").HoldsFiles);
        Assert.IsFalse(Property("Nodi.Ambit", "Nodi.Tags").HoldsFiles);
    }

    // ---- choosing ----

    [TestMethod]
    [DataRow("a.png", "", "image/png")]
    [DataRow("A.ZIP", "", "application/zip", DisplayName = "in any case, and before what Windows says, which has another type for it")]
    [DataRow("noextension", "", "application/octet-stream")]
    [DataRow("a.nodi-unknown", "", "application/octet-stream")]
    [DataRow("a.png", "image/jpeg image/*", "image/png")]
    [DataRow("a.png", "image/jpeg", null)]
    [DataRow("a.png", "imag/* image/p", null, DisplayName = "the start of a type is not enough")]
    [DataRow("fw.zip", "image/png application/octet-stream", "application/octet-stream", DisplayName = "every file is bytes")]
    [DataRow("a.nodi-unknown", "application/*", "application/octet-stream")]
    [DataRow("a.png", "application/*", null)]
    [DataRow("a.nodi-unknown", "image/png", null)]
    [DataRow("a.nodi-unknown", "image/png application/x-firmware", "application/x-firmware", DisplayName = "the only type for which the console knows no extension")]
    [DataRow("a.nodi-unknown", "application/x-one application/x-two", null)]
    [DataRow("a.nodi-unknown", "model/*", null)]
    [DataRow("a.png", "application/x-firmware", null)]
    public void The_media_type_follows_from_the_name_and_from_what_the_property_accepts(string name, string accept, string? type)
        => Assert.AreEqual(type, Files.MediaTypeOf(name, accept.Length == 0 ? null : accept.Split(' ')));

    [TestMethod]
    public void Windows_says_the_media_type_of_a_file_that_the_console_does_not_know()
    {
        // The registry of every Windows has this type, which the console's own list does not.
        Assert.AreEqual("application/x-msdownload", Files.MediaTypeOf("setup.exe", null));
    }

    [TestMethod]
    [DataRow("", null)]
    [DataRow("image/png image/jpeg", ".png .jpg .jpeg .jfif")]
    [DataRow("video/quicktime text/csv", ".csv .mov")]
    [DataRow("image/png application/x-firmware", null, DisplayName = "a type without a known extension: any file")]
    [DataRow("application/octet-stream", null)]
    public void The_user_is_offered_the_files_that_the_property_accepts(string accept, string? extensions)
        => Assert.AreEqual(extensions, Files.ExtensionsOf(accept.Length == 0 ? null : accept.Split(' ')) is { } offered ? string.Join(" ", offered) : null);

    [TestMethod]
    public void A_family_of_media_types_offers_all_its_files()
    {
        var offered = Files.ExtensionsOf(["image/*"])!;

        CollectionAssert.IsSubsetOf(new[] { ".png", ".jpg", ".svg", ".webp" }, offered.ToArray());
        CollectionAssert.DoesNotContain(offered.ToArray(), ".pdf");
        Assert.IsTrue(offered.All(e => Files.MediaTypeOf($"a{e}", ["image/*"])!.StartsWith("image/", StringComparison.Ordinal)));
    }

    // ---- the three kinds of place ----

    [TestMethod]
    public async Task A_file_for_a_property_of_a_node_is_uploaded_when_it_is_chosen_and_the_write_uses_it()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var session = new EditSession(c.Copy, Id("A"));
        var editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        Assert.IsNull(editor.Error);

        await UploadAsync(c, editor, Local("plan.jpg", 300_000));

        Assert.IsNull(session.Error);
        Assert.IsTrue(session.IsDirty);
        Assert.AreEqual(("plan.jpg", "image/jpeg", 300_000L), (editor.File!.Name, editor.File.MediaType, editor.File.Size));
        Assert.IsNull(c.Held(Id("A"), "Paper.FloorPlan"), "the upload changes nothing yet");
        Assert.IsEmpty((await c.Connection.FormAsync(session.WriteTo)).Problems, "so the server can check it before it is written");
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual(editor.Json, c.Held(Id("A"), "Paper.FloorPlan"));
        using var kept = new MemoryStream();
        c.Test.Engine.OpenFile(editor.File.Id).CopyTo(kept);
        CollectionAssert.AreEqual(BytesOf(300_000), kept.ToArray());

        session = new EditSession(c.Copy, Id("A"));
        editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        Assert.IsFalse(session.IsDirty, "an untouched file is not written");
        editor.Clear();
        Assert.IsTrue(session.IsDirty);
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.IsNull(c.Held(Id("A"), "Paper.FloorPlan"));
    }

    [TestMethod]
    public async Task Files_are_put_into_a_map_and_a_list_and_a_new_key_needs_no_new_upload()
    {
        var test = await Papers.StartAsync();
        var files = await FillAsync(test);
        await using var c = await Connected.StartAsync(test, "ada");
        var site = new EditSession(c.Copy, Id("A"));
        var pictures = (MapField)site.FieldOf("Paper.Pictures")!;
        var added = pictures.Add("gate");
        StringAssert.EndsWith(site.Error, $"gate: {Strings.NoFileChosen}");
        await UploadAsync(c, (FileEditor)added.Value, Local("gate.png"));
        pictures.Items.Single(i => i.Key == "n").Key = "north";
        await c.Connection.WriteAsync(site.WriteTo);

        var rows = NodeDetails.Of(c.Copy, Id("A"))!.Properties.Single(r => r.Property.Name == "Paper.Pictures").Files;
        Assert.AreEqual("gate gate.png, north north.png, s south.png", string.Join(", ", rows.Select(r => $"{r.Key} {r.File.Name}")));
        Assert.AreEqual(files["north.png"], rows[1].File);

        var group = new EditSession(c.Copy, Id("ga"));
        var shots = (ValuedRefsField)group.FieldOf("Paper.Shots")!;
        shots.Add(new NodeLink(Id("a2"), "Channel 2"));
        await UploadAsync(c, (FileEditor)shots.Items.Single(i => i.Link.Id == Id("a2")).Value, Local("second.png"));
        await c.Connection.WriteAsync(group.WriteTo);
        CollectionAssert.AreEquivalent(new[] { "shot.png", "second.png" }, NodeDetails.Of(c.Copy, Id("ga"))!.Properties.Single(r => r.Property.Name == "Paper.Shots").Files.Select(f => f.File.Name).ToArray());
    }

    [TestMethod]
    public async Task A_node_is_created_together_with_its_file()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var id = Uuid.NewRandom();
        var initial = await c.Connection.FormAsync(w => w.Create(Papers.Document.Name, Id("A"), null, id));
        var form = new CreationForm(c.Copy, Id("A"), c.TypeOf(Papers.Document.Name), id, initial.Facts);
        ((TextEditor)((ValueField)form.FieldOf("Nodi.Name")!).Editor).Text = "Contract";
        var editor = EditorOf<FileEditor>(form.FieldOf("Paper.Content"));

        await UploadAsync(c, editor, Local("contract.pdf", 100));

        Assert.IsNull(form.Error);
        Assert.IsEmpty((await c.Connection.FormAsync(form.WriteTo)).Problems);
        await c.Connection.WriteAsync(form.WriteTo);
        Assert.AreEqual(editor.File, c.Copy.Get(id).Get(Papers.Content));
        Assert.AreEqual("application/pdf", editor.File!.MediaType);
    }

    [TestMethod]
    public async Task A_file_is_an_argument_of_an_action()
    {
        byte[]? received = null;
        List<string> parts = [];
        await using var c = await Connected.StartAsync(await Papers.StartAsync(install: async a =>
        {
            using var bytes = new MemoryStream();
            await using var image = a.OpenFile(Papers.Image);
            await image.CopyToAsync(bytes);
            received = bytes.ToArray();
            parts.AddRange(a.Arguments.Get(Papers.Parts).Select(p => $"{p.Key} {p.Value.Name}"));
        }), "ada");
        await c.Test.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        await c.UntilAsync(copy => copy.Get(Id("ra")).Get(State) == RecorderState.Online, "the recorder is online");
        var action = c.TypeOf(Recorder.Name).FindAction(Papers.Install.Name)!;
        var form = new ArgumentForm(c.Copy, Id("ra"), action, (await c.Connection.ActionFormAsync(Id("ra"), action.Name, null)).Arguments.ToJson());

        await UploadAsync(c, EditorOf<FileEditor>(form.FieldOf("Paper.Image")), Local("firmware.zip", 5_000));
        await UploadAsync(c, (FileEditor)((MapField)form.FieldOf("Paper.Parts")!).Add("boot").Value, Local("boot.img"));

        Assert.IsNull(form.Error);
        Assert.IsEmpty((await c.Connection.ActionFormAsync(Id("ra"), action.Name, form.ToJson())).Problems.Where(p => p.Property != Count.Name));
        await c.Connection.InvokeAsync(Id("ra"), action.Name, form.ToJson());
        CollectionAssert.AreEqual(BytesOf(5_000), received);
        Assert.AreEqual("boot boot.img", string.Join(", ", parts));
    }

    // ---- refusals and failures ----

    [TestMethod]
    public async Task A_file_that_the_property_cannot_hold_is_not_sent_and_what_was_entered_stays()
    {
        var test = await Papers.StartAsync();
        var files = await FillAsync(test);
        await using var c = await Connected.StartAsync(test, "ada");
        var session = new EditSession(c.Copy, Id("A"));
        var plan = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        var picture = (FileEditor)((MapField)session.FieldOf("Paper.Pictures")!).Items[0].Value;
        await c.Host.DisposeAsync();   // it is not asked

        await UploadAsync(c, plan, Local("plan.pdf"));
        await UploadAsync(c, picture, Local("large.png", 1_001));

        Assert.AreEqual("plan.pdf was not uploaded: A file for Floor plan is of the type image/png or image/jpeg.", plan.Failure);
        Assert.AreEqual("large.png was not uploaded: A file for Pictures has at most 1000 B.", picture.Failure);
        Assert.AreEqual((files["plan.png"], plan.Failure), (plan.File, plan.Error), "it cannot be sent as if nothing had happened");
        StringAssert.StartsWith(session.Error, "Floor plan: plan.pdf");
        plan.Dismiss();
        picture.Dismiss();
        Assert.IsNull(session.Error);
        Assert.IsFalse(session.IsDirty, "back to what the user saw");
        await UploadAsync(c, plan, Local("plan.pdf"));
        plan.Clear();
        Assert.AreEqual((null, null, null), (plan.File, plan.Failure, session.Error), "nothing is entered, and no failure is left");
        await c.Session.SignOutAsync();
    }

    [TestMethod]
    public async Task What_the_server_refuses_is_shown_at_the_field()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(files: new FileSettings { UnusedFiles = 1 }), "ada");
        var session = new EditSession(c.Copy, Id("A"));
        var editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        await UploadAsync(c, editor, Local("one.png"));

        await UploadAsync(c, editor, Local("two.png"));

        Assert.AreEqual("two.png was not uploaded: You have too many uploads, or too many files that nothing uses yet.", editor.Failure, "the server's own text");
        Assert.AreEqual("one.png", editor.File!.Name);
        await c.Connection.WriteAsync(w => w.Set(Id("A"), "Paper.FloorPlan", editor.Json));
        await UploadAsync(c, editor, Local("two.png"));
        Assert.AreEqual((null, "two.png"), (editor.Failure, editor.File.Name), "the next one replaces the failure");
    }

    [TestMethod]
    public async Task A_file_that_cannot_be_read_and_a_server_that_cannot_be_reached_are_named()
    {
        var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        await using var _ = c;
        var editor = EditorOf<FileEditor>(new EditSession(c.Copy, Id("A")).FieldOf("Paper.FloorPlan"));

        await UploadAsync(c, editor, Path.Combine(_folder, "gone.png"));
        StringAssert.StartsWith(editor.Failure, "gone.png was not uploaded: ");
        StringAssert.Contains(editor.Failure, "gone.png'");
        await UploadAsync(c, editor, Local("\ud800.png"));   // Windows allows half of a character in a name
        StringAssert.EndsWith(editor.Failure, Strings.FileNameNotAllowed);
        using (new FileStream(Local("open.png"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            await UploadAsync(c, editor, Path.Combine(_folder, "open.png"));
        Assert.AreEqual((null, "open.png"), (editor.Failure, editor.File?.Name), "one that another program has open can be read");

        await c.Host.DisposeAsync();
        await UploadAsync(c, editor, Local("plan.png"));
        StringAssert.StartsWith(editor.Failure, "plan.png was not uploaded: " + string.Format(Strings.ServerUnreachable, ""));

        await c.Session.SignOutAsync();
    }

    [TestMethod]
    public async Task An_uploaded_file_that_the_server_no_longer_has_is_chosen_again()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var session = new EditSession(c.Copy, Id("A"));
        var editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        await UploadAsync(c, editor, Local("plan.png"));
        c.Test.Time.Now += TimeSpan.FromHours(1);   // B4

        var problems = (await c.Connection.FormAsync(session.WriteTo)).Problems;
        session.Show(problems);

        Assert.AreEqual("The file for Floor plan is no longer on the server. Choose it again.", session.TextsIn(c.Copy).TextOf(session.FieldOf("Paper.FloorPlan")!.Problems));
    }

    [TestMethod]
    public async Task The_limits_that_the_server_finds_broken_are_said_in_the_console_s_words()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var texts = new ProblemTexts(c.Copy);

        Assert.AreEqual("A file for Floor plan has at most 16 MiB.", texts.TextOf(new Problem(Why.Invalid, "Nodi.MaxSize", "…", Id("A"), "Paper.FloorPlan")));
        Assert.AreEqual("A file for Floor plan is of the type image/png or image/jpeg.", texts.TextOf(new Problem(Why.Invalid, "Nodi.Accept", "…", Id("A"), "Paper.FloorPlan")));
    }

    // ---- while it is uploaded ----

    /// <summary>Holds the server's reading of uploads until the test says so.</summary>
    private static TaskCompletionSource Hold(TestServer test)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.Store.Creating = _ => held.Task;
        return held;
    }

    [TestMethod]
    public async Task A_file_cannot_be_sent_before_it_is_uploaded_and_the_field_does_not_follow_the_copy_meanwhile()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var held = Hold(c.Test);
        var session = new EditSession(c.Copy, Id("A"));
        var editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        var edits = 0;
        session.Edited += (_, _) => edits++;

        var uploading = UploadAsync(c, editor, Local("plan.png", 200_000));

        Assert.AreEqual(("plan.png", "Floor plan: plan.png is still being uploaded.", 1), (editor.Uploading, session.Error, edits));
        session.Refresh(c.Copy);
        Assert.AreSame(editor, EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan")));
        held.SetResult();
        await uploading;
        Assert.AreEqual((null, null, 2), (editor.Uploading, session.Error, edits), "progress is not an edit, which would ask the server each time");
        await Until(() => editor.Progress == 1, "all of it was sent");
    }

    [TestMethod]
    public async Task An_upload_that_the_user_cancels_leaves_what_was_entered_and_nothing_on_the_server()
    {
        var test = await Papers.StartAsync();
        var files = await FillAsync(test);
        await using var c = await Connected.StartAsync(test, "ada");
        var session = new EditSession(c.Copy, Id("A"));
        var editor = EditorOf<FileEditor>(session.FieldOf("Paper.FloorPlan"));
        var pictures = (MapField)session.FieldOf("Paper.Pictures")!;
        var shots = (ValuedRefsField)new EditSession(c.Copy, Id("ga")).FieldOf("Paper.Shots")!;
        shots.Add(new NodeLink(Id("a2"), "Channel 2"));
        var (added, shot) = (pictures.Add("gate"), shots.Items.Single(i => i.Link.Id == Id("a2")));
        var held = Hold(test);
        using var left = new CancellationTokenSource();
        var dismissed = UploadAsync(c, editor, Local("plan.png"));
        var (removed, unlisted) = (UploadAsync(c, (FileEditor)added.Value, Local("gate.png")), UploadAsync(c, (FileEditor)shot.Value, Local("shot2.png")));

        editor.Dismiss();
        pictures.Items.Remove(added);
        shots.Items.Remove(shot);
        await Task.WhenAll(dismissed, removed, unlisted);

        Assert.AreEqual((files["plan.png"], null, null, null), (editor.File, editor.Uploading, editor.Failure, session.Error));
        Assert.IsFalse(session.IsDirty);
        var leaving = UploadAsync(c, editor, Local("plan.png"), left.Token);
        left.Cancel();
        await leaving;
        Assert.AreEqual((null, null), (editor.Uploading, editor.Failure), "whoever leaves the form is told nothing");
        held.SetResult();
        await Until(() => test.Store.Files.SetEquals(files.Values.Select(f => f.Id)), "nothing remains of them");
    }

    [TestMethod]
    public async Task A_file_that_is_chosen_while_another_is_uploaded_replaces_it()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var held = Hold(c.Test);
        var editor = EditorOf<FileEditor>(new EditSession(c.Copy, Id("A")).FieldOf("Paper.FloorPlan"));
        var first = UploadAsync(c, editor, Local("first.png"));
        var second = UploadAsync(c, editor, Local("second.png"));

        await first;
        Assert.AreEqual(("second.png", null), (editor.Uploading, editor.File));
        held.SetResult();
        await second;

        Assert.AreEqual(("second.png", null), (editor.File!.Name, editor.Error));
    }

    [TestMethod]
    public void A_file_that_is_needed_is_replaced_but_not_cleared()
    {
        var file = """{"id":"XRzUypPutuomZYpfqYBY6W","name":"north.png","media_type":"image/png","size":5,"later":1}""";   // with what a newer server may add
        var property = new GuiConsole.PropertyInfo("Paper.Content", "Content", Shape.Property);
        var place = FilePlace.Named(Id("A"), null, "Paper.Content");
        var (needed, free) = (new FileEditor(place, property, file, nullable: false), new FileEditor(place, property, file, nullable: true));
        needed.Clear();
        free.Clear();

        Assert.AreEqual((file, (string?)null), (needed.Json, needed.Error));
        Assert.AreEqual(((string?)null, (string?)null), (free.Json, free.Error));
        Assert.AreEqual(Strings.NoFileChosen, new FileEditor(place, property, null, nullable: false).Error);
        Assert.IsNull(new FileEditor(place, property, null, nullable: true).Error);
    }

    // ---- saving ----

    [TestMethod]
    public async Task A_file_is_saved_with_all_its_bytes_and_marked_as_coming_from_elsewhere()
    {
        var test = await Papers.StartAsync();
        var file = await test.UploadAsync("ada", FilePlace.Of(Id("A"), Papers.FloorPlan), 200_000, "plan.png");
        await test.Do("ada", s => s.Set(Id("A"), Papers.FloorPlan, file));
        await using var c = await Connected.StartAsync(test, "olga");
        var path = Local("saved.png", 7);
        var progress = new Reports();

        await Files.SaveAsync(c.Connection, Id("A"), "Paper.FloorPlan", file, path, progress);

        CollectionAssert.AreEqual(BytesOf(200_000), File.ReadAllBytes(path), "it replaces what was there");
        Assert.AreEqual(200_000, progress.Last);
        Assert.AreEqual("saved.png", string.Join(" ", Directory.GetFiles(_folder).Select(Path.GetFileName)));
        if (new DriveInfo(_folder).DriveFormat == "NTFS")
            StringAssert.Contains(File.ReadAllText(path + ":Zone.Identifier"), "ZoneId=3");
    }

    [TestMethod]
    public async Task A_file_that_is_not_saved_leaves_what_was_there()
    {
        var test = await Papers.StartAsync();
        var files = await FillAsync(test);
        await using var c = await Connected.StartAsync(test, "ada");
        var path = Local("saved.png", 7);
        Task Save(FileRef file, CancellationToken cancelled = default) => Files.SaveAsync(c.Connection, Id("A"), "Paper.FloorPlan", file, path, null, cancelled);

        var refused = await Assert.ThrowsExactlyAsync<Refused>(() => Save(files["north.png"]));
        Assert.AreEqual(Why.NotFound, refused.Why, "the property does not name it");
        using var cancelled = new CancellationTokenSource();
        test.Store.Opening = _ => new Halting(BytesOf(1_000), cancelled.Cancel);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Save(files["plan.png"], cancelled.Token));
        test.Store.Opening = _ => new Halting(BytesOf(1_000), () => throw new IOException("the disk fails"));
        await Assert.ThrowsAsync<IOException>(() => Save(files["plan.png"]));

        CollectionAssert.AreEqual(BytesOf(7), File.ReadAllBytes(path));
        await Assert.ThrowsAsync<IOException>(() => Files.SaveAsync(c.Connection, Id("A"), "Paper.FloorPlan", files["plan.png"], Local("new.png", 0)));
        Assert.AreEqual("saved.png", string.Join(" ", Directory.GetFiles(_folder).Select(Path.GetFileName)), "nor the empty file that the dialog of Windows makes");
    }

    [TestMethod]
    [DataRow("north.png", "north.png")]
    [DataRow("a:b*c?.png", "a_b_c_.png")]
    [DataRow("dots. .", "dots")]
    [DataRow("...", "XRzUypPutuomZYpfqYBY6W")]
    public void A_name_that_Windows_does_not_allow_is_changed(string name, string local)
        => Assert.AreEqual(local, Files.LocalNameOf(new FileRef(Uuid.Parse("XRzUypPutuomZYpfqYBY6W"), name, "image/png", 1)));

    [TestMethod]
    public async Task A_failure_says_what_the_user_can_do()
    {
        await using var c = await Connected.StartAsync(await Papers.StartAsync(), "ada");
        var texts = new ProblemTexts(c.Copy);

        Assert.AreEqual(Strings.SessionEnded, Files.MessageOf(new ObjectDisposedException("x"), texts));
        Assert.AreEqual("the disk is full", Files.MessageOf(new IOException("the disk is full"), texts));
        Assert.AreEqual(string.Format(Strings.ServerUnreachable, "no route"), Files.MessageOf(new HttpRequestException("no route"), texts));
    }

    private static async Task Until(Func<bool> holds, string what)
    {
        for (var i = 0; i < Machine.More(500) && !holds(); i++)
            await Task.Delay(10);
        Assert.IsTrue(holds(), what);
    }

    private sealed class Reports : IProgress<long>
    {
        public long Last { get; private set; }

        public void Report(long value) => Last = value;
    }

    /// <summary>Gives some of the bytes of a file, and then does something before the rest.</summary>
    private sealed class Halting(byte[] bytes, Action then) : MemoryStream(bytes)
    {
        private bool _halted;

        public override long Length => 2_000;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            var read = await base.ReadAsync(buffer, cancelled);
            if (read > 0)
                return read;
            if (_halted)
                await Task.Delay(Timeout.Infinite, cancelled);
            _halted = true;
            await Task.Delay(100, cancelled);   // until the client has the first part
            then();
            return await ReadAsync(buffer, cancelled);
        }
    }
}
