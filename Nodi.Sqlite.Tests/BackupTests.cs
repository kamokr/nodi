using System.Collections.Concurrent;
using static Nodi.Tests.Committer;
using static Nodi.Tests.FileServer;
using static Nodi.Tests.Folder;
using static Nodi.Tests.SecretTests;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>P7 and P8: what is replaced or removed does not remain in the file, and a backup is a copy of the file as it was after one commit.</summary>
[TestClass]
public sealed class BackupTests
{
    [TestMethod]
    public async Task What_a_commit_replaces_or_takes_out_is_in_no_page_of_the_file_but_those_of_records()
    {
        using var folder = new Folder();
        var path = folder.File("nodi.db");
        var sealedValues = new List<byte[]>();
        await using (var server = await StartAsync(path, [NewKey()], fill: true))
        {
            sealedValues.Add(SealedValues(path)[(Id("rb"), Cctv.Password.Name)]);
            await server.Engine.DoAsync(s =>
            {
                s.Create(Cctv.Recorder, Id("B"), v => v.Set(Cctv.Host, "taken-out-host").Set(Cctv.Password, new Secret("taken-out")), Id("rc"));
                s.Set(Id("rb"), Cctv.Host, "replaced-host");
                s.Set(Id("rb"), Cctv.Password, new Secret("replaced"));
            });
            sealedValues.AddRange([SealedValues(path)[(Id("rb"), Cctv.Password.Name)], SealedValues(path)[(Id("rc"), Cctv.Password.Name)]]);
            await server.Engine.DoAsync(s =>
            {
                s.Delete(Id("rc"));
                s.Set(Id("rb"), Cctv.Host, "10.0.0.B");
                s.Set(Id("rb"), Cctv.Password, new Secret("device"));
            });
        }   // which checkpoints the write-ahead log, and deletes it

        Assert.IsFalse(File.Exists(path + "-wal"));
        Assert.IsFalse(sealedValues.Any(v => Read(path).AsSpan().IndexOf(v) >= 0), "a sealed value is never in a record");
        Assert.IsTrue(Contains(Read(path), "taken-out-host") && Contains(Read(path), "replaced-host"), "but what was removed or replaced is there, in the records of the commits that wrote it and removed it");
        using (var db = Open(path))
        {
            foreach (var sql in new[] { "PRAGMA secure_delete = ON", "DELETE FROM Changes", "DELETE FROM Commits", "PRAGMA wal_checkpoint(TRUNCATE)" })
                Scalar(db, sql);
        }
        Assert.IsFalse(Contains(Read(path), "taken-out-host") || Contains(Read(path), "replaced-host"), "and nowhere else");
    }

    [TestMethod]
    public async Task A_backup_made_while_commits_go_on_holds_exactly_the_commits_up_to_one_number_each_whole_and_no_free_pages()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { NewKey() });
        await using var store = await SqliteStore.OpenAsync(path, keys);
        var engine = await new Server(store).Load(Committer.Module).StartAsync();
        await engine.DoAsync(Create);
        await engine.DoAsync(s =>
        {
            for (var i = 0; i < Machine.More(3000); i++)   // so that a copy takes a while
                s.Create(Counter, Core.RootId, v => v.Set(Count, i));
        });

        ConcurrentDictionary<long, int> counts = [];   // the count that each commit wrote to the counters
        using var stop = new CancellationTokenSource();
        var committing = Task.Run(async () =>
        {
            for (var count = 1; !stop.IsCancellationRequested; count++)
                counts[await engine.DoAsync(s => Set(s, count, count))] = count;
        });
        var (backups, whileCommitting) = (new List<string>(), 0);
        while (backups.Count < 5 || whileCommitting == 0 && backups.Count < Machine.More(50))
        {
            backups.Add(folder.File($"backup {backups.Count}.db"));
            var before = engine.Sequence;
            await store.BackupAsync(backups[^1]);
            whileCommitting += engine.Sequence > before ? 1 : 0;
        }
        await stop.CancelAsync();
        await committing;
        Assert.IsGreaterThan(0, whileCommitting, "commits continued while backups were made");

        foreach (var backup in backups)
        {
            var restored = folder.File($"restored {Path.GetFileName(backup)}");   // which replaces a file, without its -wal and -shm
            File.Copy(backup, restored);
            using (var db = Open(restored))
                Assert.AreEqual(0L, Scalar(db, "PRAGMA freelist_count"), "no free pages");
            await using var copy = await SqliteStore.OpenAsync(restored, keys);
            List<Fact> facts = [];
            var last = await copy.LoadAsync(facts.Add, CancellationToken.None);
            var count = Counters.Select(id => facts.Single(f => f.Node == id && f.Property == Count.Name).Json).Distinct().Single();   // each commit whole
            Assert.AreEqual(counts.GetValueOrDefault(last).ToString(), count, "the commits up to one number, and none after it");
            using var records = Open(restored);
            Assert.AreEqual(last, Scalar(records, "SELECT max(Number) FROM Commits"));
        }
    }
}
