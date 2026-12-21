using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Microsoft.Data.Sqlite;
using static Strom.Tests.FileServer;
using static Strom.Tests.Folder;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>P1 and P2: one file for each server, which only it uses, and whose layout has a version.</summary>
[TestClass]
public sealed class FileTests
{
    [TestMethod]
    public async Task A_second_server_that_opens_the_file_does_not_start()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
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
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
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
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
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
        // layout 1 is the first: files of older layouts come with the next one
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        using (var db = Open(path))
        {
            Assert.AreEqual(1L, Scalar(db, "PRAGMA user_version"));
            Assert.Contains("USING INDEX CommitsInTime", Plan(db, "SELECT * FROM Commits WHERE Time >= '2026-12-07'"), "the log is searched by time");
            Assert.Contains("USING INDEX ChangesOfNodes", Plan(db, "SELECT * FROM Changes WHERE Node = x'00'"), "and by node");
            Scalar(db, "PRAGMA user_version = 2");
        }
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SqliteStore.OpenAsync(path, keys));
        foreach (var file in new[] { path, path + ".lock" })   // the refused store has released both at once
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

        using (var db = Open(path))
            Scalar(db, "PRAGMA user_version = 1");
        await using (var server = await StartAsync(path, keys))   // and changed nothing
            Assert.AreEqual("Site A", server.Engine.Read().Get(Id("A")).Get(Core.Name));

        File.WriteAllBytes(folder.File("empty.db"), []);   // an empty file counts as none
        await using var empty = await StartAsync(folder.File("empty.db"), keys);
        Assert.IsNotNull(empty.Engine.Read().Find(Core.RootId));
    }

    [TestMethod]
    public async Task A_commit_is_refused_unless_its_number_is_greater_than_that_of_the_last_one_stored()
    {
        using var folder = new Folder();
        await using var store = await SqliteStore.OpenAsync(folder.File("strom.db"), [NewKey()]);
        await SaveAsync(5);
        await SaveAsync(9);   // the commits between them stored nothing
        foreach (var number in new[] { 9, 7, 5, 0 })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SaveAsync(number), $"{number}");
        await SaveAsync(10);

        Task SaveAsync(long number) => store.SaveAsync(new StoredCommit(number, DateTimeOffset.UnixEpoch, null, false, null, [new(Id("A"), Core.Name.Name, null, $"\"{number}\"")], [], [], new HashSet<string>()));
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
