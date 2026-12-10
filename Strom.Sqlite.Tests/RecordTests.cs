using Microsoft.Data.Sqlite;
using static Strom.Tests.FileServer;
using static Strom.Tests.Folder;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>P4: each stored commit has its record, in the same transaction: for whom it was made, when, by which action on which node, and what each cell held before and after.</summary>
[TestClass]
public sealed class RecordTests
{
    [TestMethod]
    public async Task The_record_of_a_commit_says_who_made_it_when_by_which_action_on_which_node_and_what_each_cell_held_before_and_after()
    {
        using var folder = new Folder();
        var (path, time) = (folder.File("strom.db"), new TestTime { Now = new(2026, 12, 4, 14, 30, 0, TimeSpan.FromHours(1)) });
        await using var server = await StartAsync(path, [NewKey()], fill: true, time: time);
        var changed = await server.Engine.InvokeAsync(Id("ada"), Id("ada"), Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret(Passphrase)).Set(Core.NewPassword, new Secret("another horse battery staple")));
        time.Now = time.Now.AddSeconds(1.5);
        var set = await server.Engine.DoAsync(s => s.Set(Id("rb"), Cctv.Port, 8001), Id("tom"));
        var cleared = await server.Engine.DoAsync(s => s.Clear(Id("rb"), Cctv.Password));
        var group = server.Engine.Read().World.Find(Id("ga"))!.All.Select(f => $"ga {f.Property} {(f.Key.IsNone ? "" : NameOf(f.Key.Node))} {f.Held.ToJson() ?? "nothing"} nothing").Order().ToList();
        var deleted = await server.Engine.DoAsync(s => s.Delete(Id("ga")));

        using var db = Open(path);
        Assert.AreEqual("2026-12-04T13:30:00+00:00 ada 1 Strom.ChangePassword ada", Commit(db, changed.Sequence), "the time as W7 serializes it, in UTC");
        Assert.AreEqual("ada Strom.Password  true true", Changes(db, changed.Sequence), "a secret is never in the record");
        Assert.AreEqual("2026-12-04T13:30:01.5+00:00 tom 0 nothing nothing", Commit(db, set));
        Assert.AreEqual("rb Cctv.Port  8000 8001", Changes(db, set));
        Assert.AreEqual("2026-12-04T13:30:01.5+00:00 nothing 0 nothing nothing", Commit(db, cleared), "made by the server itself");
        Assert.AreEqual("rb Cctv.Password  true nothing", Changes(db, cleared));
        Assert.AreEqual(string.Join("; ", group), Changes(db, deleted));
    }

    [TestMethod]
    public async Task Where_the_store_was_not_told_what_a_cell_held_the_record_has_no_old_value_but_true_where_a_secret_was()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }

        await using var server = await StartAsync(path, keys, setup: _ => { });
        await server.Engine.ForgetAsync("Cctv");
        using var db = Open(path);
        var last = (long)Scalar(db, "SELECT max(Number) FROM Commits")!;
        var changes = Changes(db, last).Split("; ");
        Assert.Contains("ra Cctv.Host  nothing nothing", changes, "no loaded module declares it");
        Assert.Contains("ra Cctv.Password  true nothing", changes, "the store knows from its own row that a secret was set");
        Assert.Contains("ra Strom.Type  \"Cctv.Recorder\" nothing", changes);
    }

    [TestMethod]
    public async Task A_value_kept_in_clear_of_a_property_that_has_become_a_secret_is_true_in_the_record_when_it_is_written_again_and_then_sealed()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        static Action<Server> Box(Property property) => s => s.Load(new Module("X") { Types = [new NodeType("X.Box") { Under = () => [Core.Root], Manage = Permission.Nobody, Properties = [property] }] });
        await using (var server = await StartAsync(path, keys, setup: Box(new Property<string>("X.Code"))))
            await server.Engine.DoAsync(s => s.Create(server.Engine.Schema.Types.Single(t => t.Type.Name == "X.Box").Type, Core.RootId, v => v.Set(new Property<string>("X.Code"), "abc"), Id("box")));

        await using (var server = await StartAsync(path, keys, setup: Box(new Property<Secret>("X.Code"))))
        {
            Assert.AreEqual("abc", server.Engine.Read().Get(Id("box")).Get(new Property<Secret>("X.Code"))!.Value, "a stored value is deserialized as its type");
            await server.Engine.DoAsync(s => s.Set(Id("box"), new Property<Secret>("X.Code"), new Secret("def")));
        }
        using var db = Open(path);
        Assert.AreEqual("box X.Code  true true", Changes(db, (long)Scalar(db, "SELECT max(Number) FROM Commits")!));
        Assert.AreEqual(1L, Scalar(db, "SELECT count(*) FROM Facts WHERE Property = 'X.Code' AND Sealed IS NOT NULL AND Json IS NULL"));
    }

    /// <returns>When, by whom, whether as the server, and by which action on which node.</returns>
    private static string Commit(SqliteConnection db, long number)
    {
        using var read = db.CreateCommand();
        read.CommandText = $"SELECT Time, Account, AsServer, Action, ActionNode FROM Commits WHERE Number = {number}";
        using var row = read.ExecuteReader();
        Assert.IsTrue(row.Read());
        return string.Join(" ", Enumerable.Range(0, 5).Select(i => Shown(row, i)));
    }

    /// <returns>Each cell, with what it held before and after, in the order of names.</returns>
    private static string Changes(SqliteConnection db, long number)
    {
        using var read = db.CreateCommand();
        read.CommandText = $"SELECT Node, Property, Key, Before, After FROM Changes WHERE Number = {number}";
        using var row = read.ExecuteReader();
        List<string> changes = [];
        while (row.Read())
            changes.Add(string.Join(" ", Enumerable.Range(0, 5).Select(i => i == 2 && Uuid.TryParse(row.GetString(2), out var key) ? NameOf(key) : Shown(row, i))));
        return string.Join("; ", changes.Order());
    }

    private static string Shown(SqliteDataReader row, int i) => row.IsDBNull(i) ? "nothing" : row.GetValue(i) switch
    {
        byte[] id => NameOf(new Uuid(id)),
        var value => value.ToString()!,
    };
}
