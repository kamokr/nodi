using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Microsoft.Data.Sqlite;
using static Nodi.Tests.FileServer;
using static Nodi.Tests.Folder;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>P1 and P2: one file for each server, which only it uses, and whose layout has a version.</summary>
[TestClass]
public sealed class FileTests
{
    [TestMethod]
    public async Task A_second_server_that_opens_the_file_does_not_start()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        await using (var first = await StartAsync(path, keys, fill: true))
        {
            var waiting = Stopwatch.StartNew();
            await Assert.ThrowsAsync<IOException>(() => SqliteStore.OpenAsync(path, keys));
            Assert.IsGreaterThanOrEqualTo(SqliteStore.Patience, waiting.Elapsed, "it waits for the first to release the file");
            await first.Engine.DoAsync(s => s.Set(Id("rb"), Cctv.Port, 8001));   // and the first continues
        }
        await using var next = await StartAsync(path, keys);   // once the first has released the file
        Assert.AreEqual(8001, next.Engine.Read().Get(Id("rb")).Get(Cctv.Port));
    }

    [TestMethod]
    [DataRow(".lock", DisplayName = "the lock file is open")]
    [DataRow("-shm", DisplayName = "the -shm file is mapped")]
    public async Task A_server_starts_once_another_process_has_released_the_file(string suffix)
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        var held = new FileStream(path + suffix, FileMode.OpenOrCreate, FileAccess.ReadWrite, suffix == ".lock" ? FileShare.None : FileShare.ReadWrite | FileShare.Delete);
        var mapped = suffix == "-shm" ? MemoryMappedFile.CreateFromFile(held, null, 32 * 1024, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true) : null;
        var view = mapped?.CreateViewAccessor();

        var starting = StartAsync(path, keys);
        await Task.Delay(300);
        if (suffix == ".lock" || OperatingSystem.IsWindows())   // elsewhere, a mapped file can be truncated
            Assert.IsFalse(starting.IsCompleted, "it waits");
        view?.Dispose();
        mapped?.Dispose();
        held.Dispose();
        await using var server = await starting;
        Assert.AreEqual("Site A", server.Engine.Read().Get(Id("A")).Get(Core.Name));
    }

    [TestMethod]
    public async Task Reading_the_facts_stops_when_the_start_is_cancelled()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        await using var store = await SqliteStore.OpenAsync(path, keys);
        var read = 0;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => store.LoadAsync(_ => read++, new CancellationToken(canceled: true)));
        Assert.AreEqual(0, read);
    }

    [TestMethod]
    public async Task A_new_file_gets_the_layout_and_one_of_a_newer_layout_is_refused()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        using (var db = Open(path))
        {
            Assert.AreEqual(3L, Scalar(db, "PRAGMA user_version"));
            Assert.Contains("USING INDEX CommitsInTime", Plan(db, "SELECT * FROM Commits WHERE Time >= '2026-12-07'"), "the log is searched by time");
            Assert.Contains("USING INDEX ChangesOfNodes", Plan(db, "SELECT * FROM Changes WHERE Node = x'00'"), "and by node");
            Scalar(db, "PRAGMA user_version = 4");
        }
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SqliteStore.OpenAsync(path, keys));
        foreach (var file in new[] { path, path + ".lock" })   // the refused store has released both at once
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

        using (var db = Open(path))
            Scalar(db, "PRAGMA user_version = 3");
        await using (var server = await StartAsync(path, keys))   // and changed nothing
            Assert.AreEqual("Site A", server.Engine.Read().Get(Id("A")).Get(Core.Name));

        File.WriteAllBytes(folder.File("empty.db"), []);   // an empty file counts as none
        await using var empty = await StartAsync(folder.File("empty.db"), keys);
        Assert.IsNotNull(empty.Engine.Read().Find(Core.RootId));
    }

    /// <summary>A file with an older layout, which holds what the sample server stored.</summary>
    /// <returns>Its facts, and its commits with their changes.</returns>
    private static async Task<(string Facts, string Log)> CreateOldAsync(Folder folder, string path, IReadOnlyList<byte[]> keys, int layout = 1)
    {
        var current = folder.File("current.db");
        await using (var server = await StartAsync(current, keys, fill: true))
        {
            await server.Engine.DoAsync(s => s.Set(Id("rb"), Cctv.Port, 8001), Id("tom"));
            await server.Engine.InvokeAsync(Id("ada"), Id("ra"), Cctv.Identify);
        }
        OldFile.Create(path, current, layout);
        using var db = Open(path);
        return Held(db);
    }

    private static (string Facts, string Log) Held(SqliteConnection db) => (
        (string)Scalar(db, "SELECT group_concat(hex(Node) || Property || Key || ifnull(Json, '-') || ifnull(hex(Sealed), '-'), ';' ORDER BY Node, Property, Key) FROM Facts")!,
        (string)Scalar(db, "SELECT group_concat(Number || Time || ifnull(hex(Account), '-') || AsServer || ifnull(Action, '-') || ifnull(hex(ActionNode), '-'), ';' ORDER BY Number) FROM Commits")!
        + (string)Scalar(db, "SELECT group_concat(Number || hex(Node) || Property || Key || ifnull(Before, '-') || ifnull(After, '-'), ';' ORDER BY Number, Node, Property, Key) FROM Changes")!);

    [TestMethod]
    [DataRow(1, false, DisplayName = "layout 1, without a backup")]
    [DataRow(1, true, DisplayName = "layout 1, with a backup before it")]
    [DataRow(2, false, DisplayName = "layout 2, without a backup")]
    [DataRow(2, true, DisplayName = "layout 2, with a backup before it")]
    public async Task A_file_of_an_older_layout_is_upgraded_with_its_facts_and_its_log(int layout, bool backUp)
    {
        using var folder = new Folder();
        var (path, backup, keys, backups) = (folder.File("nodi.db"), folder.File("backup.db"), new[] { NewKey() }, 0);
        var held = await CreateOldAsync(folder, path, keys, layout);
        Func<Func<string, Task>, Task>? before = !backUp ? null : async make =>
        {
            backups++;
            using (var db = Open(path))
                Assert.AreEqual((long)layout, Scalar(db, "PRAGMA user_version"), "before anything is upgraded");
            await make(backup);
        };
        await using (await SqliteStore.OpenAsync(path, keys, beforeUpgrade: before))
        {
        }
        foreach (var file in backUp ? new[] { path, backup } : [path])
        {
            using var db = Open(file);
            Assert.AreEqual(file == path ? 3L : layout, Scalar(db, "PRAGMA user_version"));
            Assert.AreEqual(held, Held(db));
            Assert.AreEqual(file == path ? 1L : 0L, Scalar(db, "SELECT count(*) FROM Store WHERE Name = 'Tokens'"), "a backup never holds the token key (P8)");
        }
        Assert.AreEqual(backUp ? 1 : 0, backups);

        foreach (var file in backUp ? new[] { path, backup } : [path])   // the server continues with either
        {
            await using var server = await StartAsync(file, keys);
            Assert.AreEqual((8001, "of 10.0.0.A"), (server.Engine.Read().Get(Id("rb")).Get(Cctv.Port), server.Engine.Read().Get(Id("ra")).Get(Cctv.Firmware)));
            var (page, next) = await server.Engine.ReadLogAsync(Id("boss"), new() { Limit = 1000 });
            Assert.IsNull(next);
            Assert.IsTrue(page.Entries is [CommitEntry { Action.Name: "Cctv.Identify", Request: null }, CommitEntry { Changes.Count: 1, Request: null }, ..] && page.Entries.All(e => e is CommitEntry), "its commits are entries without requests");
        }

        // neither a file that has the layout nor a new one is upgraded
        await using (await SqliteStore.OpenAsync(path, keys, beforeUpgrade: before))
        await using (await SqliteStore.OpenAsync(folder.File("new.db"), keys, beforeUpgrade: before))
        {
        }
        Assert.AreEqual(backUp ? 1 : 0, backups);
    }

    [TestMethod]
    public async Task A_file_is_not_upgraded_if_the_backup_before_it_fails()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        var held = await CreateOldAsync(folder, path, keys);
        var waiting = Stopwatch.StartNew();
        var inUse = new IOException("The backup is in use.", unchecked((int)0x80070020));   // which it does not take for the database
        var failed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SqliteStore.OpenAsync(path, keys, beforeUpgrade: _ => throw inUse));
        Assert.IsLessThan(SqliteStore.Patience / 2, waiting.Elapsed, "it does not try again");
        Assert.AreEqual(inUse, failed.InnerException);
        using (new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // the store has released the file
        {
        }
        using var db = Open(path);
        Assert.AreEqual(1L, Scalar(db, "PRAGMA user_version"));
        Assert.AreEqual(held, Held(db));
    }

    [TestMethod]
    public async Task The_log_and_the_facts_that_name_files_are_searched_through_indexes()
    {
        using var folder = new Folder();
        await using (await StartAsync(folder.File("nodi.db"), [NewKey()], fill: true))
        {
        }
        using var db = Open(folder.File("nodi.db"));
        foreach (var (sql, index) in new[]
        {
            ("SELECT * FROM Commits WHERE (Time, Number) < ('2026', 5) AND Time >= '2025' ORDER BY Time DESC, Number DESC", "CommitsInTime"),
            ("SELECT * FROM Records WHERE (Time, Id) < ('2026', 5) AND Time >= '2025' ORDER BY Time DESC, Id DESC", "RecordsInTime"),
            ("SELECT * FROM Records WHERE (Time, Id) < ('2026', 5) AND Time >= '2025' AND Refused = 1 ORDER BY Time DESC, Id DESC", "RefusedInTime"),
            ("SELECT Number FROM Commits WHERE Request = x'00'", "CommitsOfRequests"),
            ("SELECT Number FROM Commits WHERE Account IN (x'00')", "CommitsOfAccounts"),
            ("SELECT Number FROM Commits WHERE ActionNode IN (x'00')", "CommitsOfActions"),
            ("SELECT Id FROM Records WHERE Account IN (x'00')", "RecordsOfAccounts"),
            ("SELECT * FROM Records WHERE Number = 5", "RecordsOfCommits"),
            ("SELECT Number, Before, After FROM Changes WHERE Node = x'00' AND Property = 'Nodi.Parent' ORDER BY Number", "LivesOfNodes"),
            ("SELECT Node FROM Changes WHERE Property = 'Nodi.Parent' AND Before = 'x'", "DeletedUnder"),
            ("DELETE FROM RecordNodes WHERE Record = 5", "NodesOfRecords"),
            ("SELECT 1 FROM Facts WHERE File = x'00' LIMIT 1", "FactsOfFiles"),
            ("SELECT File FROM Facts WHERE File IS NOT NULL", "FactsOfFiles"),
        })
        {
            var plan = Plan(db, sql);
            Assert.IsTrue(plan.Contains($"INDEX {index}") && !plan.Contains("TEMP B-TREE"), $"{sql}: {plan}");
        }
    }

    [TestMethod]
    public async Task A_commit_is_refused_unless_its_number_is_greater_than_that_of_the_last_one_stored()
    {
        using var folder = new Folder();
        await using var store = await SqliteStore.OpenAsync(folder.File("nodi.db"), [NewKey()]);
        await SaveAsync(5);
        await SaveAsync(9);   // the commits between them stored nothing
        foreach (var number in new[] { 9, 7, 5, 0 })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SaveAsync(number), $"{number}");
        await SaveAsync(10);

        Task SaveAsync(long number) => store.SaveAsync(new StoredCommit(number, DateTimeOffset.UnixEpoch, null, false, null, [new(Id("A"), Core.Name.Name, null, $"\"{number}\"")], [], [], new HashSet<string>(), new HashSet<string>()));
    }

    /// <returns>How SQLite would execute the query.</returns>
    private static string Plan(SqliteConnection db, string sql)
    {
        using var explain = db.CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN " + sql;
        using var row = explain.ExecuteReader();
        List<string> steps = [];
        while (row.Read())
            steps.Add(row.GetString(3));
        return string.Join("; ", steps);
    }
}
