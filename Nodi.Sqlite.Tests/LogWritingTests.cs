using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using static Nodi.Tests.Folder;
using static Nodi.Tests.LogTests;
using static Nodi.Tests.SecretTests;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>How the records of requests and sign-ins reach the file (Audit's E3 and E4), and how old records leave it (E10).</summary>
[TestClass]
public sealed class LogWritingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    /// <summary>The record of a request, which its number identifies.</summary>
    public static RequestRecord Request(int number, DateTimeOffset time, int length = 0)
        => new(Uuid.NewRandom(), time, time, Id("boss"), IPAddress.Loopback, $$"""{"number": {{number}}, "op": "write", "writes": []{{(length == 0 ? "" : $", \"text\": \"{new string('x', length)}\"")}}}""", 100, null, null);

    /// <returns>The numbers of the requests in the file, in the order in which they were made.</returns>
    private static List<long> Numbers(string path)
    {
        using var db = Open(path);
        using var read = db.CreateCommand();
        read.CommandText = "SELECT json_extract(Request, '$.number') FROM Records WHERE Kind = 'request' ORDER BY Id";
        using var row = read.ExecuteReader();
        List<long> numbers = [];
        while (row.Read())
            numbers.Add(row.GetInt64(0));
        return numbers;
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var waiting = Stopwatch.StartNew(); !condition(); await Task.Delay(10))
            Assert.IsLessThan(Machine.More(TimeSpan.FromSeconds(30)), waiting.Elapsed, what);
    }

    // ---- E3 ----

    [TestMethod]
    public async Task A_server_killed_at_random_moments_loses_no_record_that_is_older_than_a_batch_and_has_none_twice()
    {
        // ten files at a time, so that the hundreds of kills take less time
        var older = await Task.WhenAll(Enumerable.Range(1, 10).Select(seed => KillAgainAndAgainAsync(seed, runs: 20)));
        Console.WriteLine($"{older.Sum()} records were older than a batch.");
        Assert.IsGreaterThan(2_000, older.Sum(), "many records were older");   // about 10 000 on a fast computer
    }

    /// <returns>How many records had to be there.</returns>
    private static async Task<int> KillAgainAndAgainAsync(int seed, int runs)
    {
        var slower = Machine.More(TimeSpan.FromSeconds(1)) - TimeSpan.FromSeconds(1);   // what a slower machine adds to the time that a batch can take
        var batch = TimeSpan.FromSeconds(1) + TimeSpan.FromSeconds(1) + slower;           // a batch, and the time that it can take while other tests use the disk
        using var folder = new Folder();
        var (path, key, random, all, old) = (folder.File("nodi.db"), RandomNumberGenerator.GetBytes(32), new Random(seed), new HashSet<long>(), new HashSet<long>());
        for (var run = 0; run < runs; run++)
        {
            var (lines, killed) = await CrashTests.RunAndKillAsync(["record", path, Convert.ToHexString(key), $"{run * 1_000_000}"], onceStarted: random.Next(5) > 0, TimeSpan.FromMilliseconds(random.Next(3_300)) + slower);   // often long enough for records older than a batch
            foreach (var words in lines.Select(l => l.TrimEnd(';').Split(' ')).Where(w => w[0] == "made"))
            {
                all.Add(long.Parse(words[1]));
                if (new DateTimeOffset(long.Parse(words[2]), TimeSpan.Zero) < killed - batch)
                    old.Add(long.Parse(words[1]));
            }
        }
        await using (await SqliteStore.OpenAsync(path, [key]))   // as the next start would find it
        {
        }
        var numbers = Numbers(path);
        Assert.HasCount(numbers.Count, numbers.Distinct().ToList(), "none is there twice");
        Assert.IsTrue(old.IsSubsetOf(numbers), $"seed {seed}: {old.Except(numbers).Count()} of {old.Count} are missing");
        CollectionAssert.AreEqual(numbers.Order().ToList(), numbers, "their ids grow, also over restarts");
        return old.Count;
    }

    // ---- E4 ----

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3), DataRow(4)]
    public async Task While_the_disk_fails_at_random_points_every_record_waits_and_is_stored_once(int seed)
    {
        using var folder = new Folder();
        var (path, random, reports) = (folder.File("nodi.db"), new Random(seed), new List<bool>());
        await using var store = await SqliteStore.OpenAsync(path, [FileServer.NewKey()]);
        store.RecordsWaiting = e => reports.Add(e is null);
        var (steps, failAt, afterTheEnd, hadIt, failures) = (0, random.Next(1, 40), false, 0, 0);
        store.Disk = ended =>
        {
            if (ended ? !afterTheEnd : afterTheEnd || ++steps < failAt)
                return;
            failures++;
            hadIt += ended ? 1 : 0;
            (steps, failAt, afterTheEnd) = (0, random.Next(1, 900), random.Next(2) == 0);
            throw new IOException("The disk failed.");
        };
        for (var i = 0; i < 700; i++)
        {
            store.Add(Request(i, Start.AddSeconds(i)) with { Request = $$"""{"number": {{i}}, "op": "write", "writes": [{"op": "delete", "node": "{{Id("A")}}"}]}""" });
            if (i % 100 == 99)
                await Task.Delay(500);
        }
        await UntilAsync(() => Numbers(path).Count >= 600 || failures > 5, "most of them are stored");
        store.Disk = null;
        await UntilAsync(() => Numbers(path).Count == 700 && reports.LastOrDefault(true), "all of them are stored");
        CollectionAssert.AreEqual(Enumerable.Range(0, 700).Select(i => (long)i).ToList(), Numbers(path));
        using (var db = Open(path))
            Assert.AreEqual(700L, Scalar(db, "SELECT count(*) FROM RecordNodes"));
        Assert.IsGreaterThan(0, failures);
        for (var i = 0; i < reports.Count; i++)
            Assert.AreEqual(i % 2 == 1, reports[i], "it reports once that they wait, and once that they are written again");
        Assert.IsTrue(seed != 1 || hadIt > 0, "the disk had one of them, and reported a failure");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "nothing more happens")]
    [DataRow(true, DisplayName = "more is recorded before the disk works for good")]
    public async Task When_too_much_waits_the_log_shows_how_many_records_are_missing_and_from_when_to_when(bool more)
    {
        await using var server = await LoggedServer.StartAsync(1, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"])));
        var dropped = new List<GapRecord>();
        server.Store.RecordsDropped = dropped.Add;
        var fails = true;
        server.Store.Disk = ended =>
        {
            if (fails)
                throw new IOException("The disk is full.");
            fails = ended && more;   // after one batch, it is full again
        };
        const int Length = 60_000;
        var fitting = (int)(SqliteStore.MostWaitingBytes / (2 * Request(100, Start, Length).Request!.Length + 500));
        for (var i = 100; i < 100 + fitting + 50; i++)
            server.Store.Add(Request(i, Start.AddSeconds(i), Length));
        Assert.IsEmpty(Numbers(server.Path));

        fails = false;
        if (more)
        {
            await UntilAsync(() => Numbers(server.Path).Count == 100, "one batch is written");
            await UntilAsync(() => fails, "and the disk is full again");
            server.Store.Add(Request(9_999, Start.AddSeconds(9_999)));
            Assert.IsEmpty(dropped, "the log does not show it yet");
            server.Store.Disk = null;
        }
        var expected = Enumerable.Range(100, fitting).Select(i => (long)i).Concat(more ? [9_999L] : []).ToList();
        await UntilAsync(() => Numbers(server.Path).Count == expected.Count && dropped.Count == 1, "all that fitted are written");
        CollectionAssert.AreEqual(expected, Numbers(server.Path));
        var gap = new GapRecord(Start.AddSeconds(100 + fitting), Start.AddSeconds(100 + fitting + 49), 50);
        Assert.AreEqual(gap, dropped.Single());

        server.Time.Now = Start.AddDays(1);
        var read = await ReadAsync(server.Engine, Id("all"), new() { Limit = 1000 });
        Assert.AreEqual(new GapEntry(gap.From, false, gap.Until, 50), read.Entries.OfType<GapEntry>().Single());
        var at = read.Entries.FindIndex(e => e is GapEntry);
        Assert.IsTrue((at == (more ? 1 : 0)) && read.Entries[at + 1].Time == gap.From.AddSeconds(-1), "it is where the records are missing");
        Assert.IsEmpty((await ReadAsync(server.Engine, Id("of-a"), new() { Limit = 1000 })).Entries.OfType<GapEntry>().ToList(), "a gap concerns the root");
        Assert.IsEmpty((await ReadAsync(server.Engine, Id("all"), new() { Refused = true })).Entries);

        server.Store.Add(Request(10_000, server.Time.Now, Length));   // and it continues: what is written no longer takes any of the 64 MiB
        await UntilAsync(() => Numbers(server.Path)[^1] == 10_000, "it continues");
        Assert.HasCount(1, dropped);
    }

    [TestMethod]
    public async Task A_store_that_refuses_commits_until_a_restart_still_writes_records_and_the_commit_that_the_disk_had_gets_its_request()
    {
        await using var server = await LoggedServer.StartAsync();
        var (time, id) = (server.Time.Now += TimeSpan.FromSeconds(1), Uuid.NewRandom());
        server.Store.Disk = ended =>
        {
            if (ended)
                throw new IOException("The disk failed.");
        };
        await Assert.ThrowsExactlyAsync<IOException>(() => server.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001), Id("ada"), request: id));
        server.Store.Disk = null;
        server.Store.Add(new RequestRecord(id, time, time, Id("ada"), IPAddress.Loopback, """{"op":"write"}""", 1, "failed", "Nodi.Failed"));
        await Assert.ThrowsExactlyAsync<RestartNeededException>(() => server.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8002)));
        server.Store.Add(new SignInRecord(time, IPAddress.Loopback, Id("ada"), "ada", SignInOutcome.SignedIn));
        using (var db = Open(server.Path))
            await UntilAsync(() => (long)Scalar(db, "SELECT count(*) FROM Records")! == 2, "both are written");
        Assert.IsTrue((await ReadAsync(server.Engine, null, new() { From = time })).Entries is [SignInEntry], "for everyone, the commit has not happened");
        server.Store.Add(new SignInRecord(time, IPAddress.Loopback, Id("tom"), "tom", SignInOutcome.SignedIn));

        await server.RestartAsync();   // which writes the last one
        var entries = (await ReadAsync(server.Engine, null, new() { From = time })).Entries;
        Assert.IsTrue(entries is [CommitEntry { Account: { } by, Request.Json: """{"op":"write"}""" }, SignInEntry { Login: "tom" }, SignInEntry { Login: "ada" }] && by == Id("ada"), string.Join("\n", entries.Select(Named)));
    }

    [TestMethod]
    public async Task A_node_that_a_commit_deleted_only_in_the_file_is_still_there_for_everyone()
    {
        await using var server = await LoggedServer.StartAsync();
        await server.Engine.DoAsync(s => AddAccount(s, "root", "auditor of ra", "of-ra", ["ra"], Core.Audit.Name));
        var from = server.Time.Now += TimeSpan.FromSeconds(1);
        await server.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001));
        server.Store.Disk = ended =>
        {
            if (ended)
                throw new IOException("The disk failed.");
        };
        await Assert.ThrowsExactlyAsync<IOException>(() => server.Engine.DoAsync(s => s.Delete(Id("ra"))));
        server.Store.Disk = null;
        var page = await ReadAsync(server.Engine, Id("of-ra"), new() { From = from });
        Assert.IsTrue(page.Entries is [CommitEntry { More: false, Changes: [{ Property: "Cctv.Port" }] }], "they hold the permission on the recorder, and not on what is above it");
        Assert.IsEmpty(page.Removed);
    }

    [TestMethod]
    public async Task A_store_that_is_closed_writes_what_waits_and_drops_what_comes_later()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("nodi.db"), new[] { FileServer.NewKey() });
        for (var round = 0; round < 5; round++)
        {
            var (store, dropped, reported) = (await SqliteStore.OpenAsync(path, keys), new List<GapRecord>(), new List<Exception?>());
            store.RecordsDropped = dropped.Add;
            store.RecordsWaiting = reported.Add;
            for (var i = 0; i < 250; i++)
                store.Add(Request(1_000 * round + i, Start.AddSeconds(i)));
            if (round == 4)
                store.Disk = _ => throw new IOException("The disk is full.");
            await store.DisposeAsync();
            store.Add(Request(1_000 * round + 999, Start));
            Assert.ThrowsExactly<ObjectDisposedException>(() => store.Read());
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => store.DeleteRecordsAsync(Start));
            if (round < 4)
                Assert.IsEmpty(dropped);
            else
            {
                Assert.AreEqual(new GapRecord(Start, Start.AddSeconds(249), 250), dropped.Single(), "what the disk does not take is reported");
                Assert.IsInstanceOfType<IOException>(reported.Single());
            }
        }
        await Task.Delay(1_200);   // when the next batches would be written
        CollectionAssert.AreEqual(Enumerable.Range(0, 4).SelectMany(round => Enumerable.Range(0, 250).Select(i => 1_000L * round + i)).ToList(), Numbers(path));
    }

    [TestMethod]
    public async Task A_long_outage_leaves_one_gap_however_few_records_were_waiting()
    {
        using var folder = new Folder();
        var (path, dropped, attempts) = (folder.File("nodi.db"), new List<GapRecord>(), 0);
        await using var store = await SqliteStore.OpenAsync(path, [FileServer.NewKey()]);
        store.RecordsDropped = dropped.Add;
        store.Disk = _ =>
        {
            attempts++;
            throw new IOException("The disk is full.");
        };
        for (var i = 0; i < 80; i++)
        {
            if (i >= 60)   // while it goes on
            {
                var before = Volatile.Read(ref attempts);
                if (before < 3)
                    await UntilAsync(() => Volatile.Read(ref attempts) > before, "it tries again");
            }
            store.Add(Request(i, Start.AddSeconds(i), 700_000));
        }
        store.Disk = null;
        await UntilAsync(() => dropped.Count > 0, "the gap is written");
        var written = Numbers(path).Count;
        Assert.IsLessThan(60, written);
        Assert.AreEqual(new GapRecord(Start.AddSeconds(written), Start.AddSeconds(79), 80 - written), dropped.Single());
        using var db = Open(path);
        Assert.AreEqual(1L, Scalar(db, "SELECT count(*) FROM Records WHERE Kind = 'gap'"));
    }

    [TestMethod]
    [DataRow(0, DisplayName = "none has been written")]
    [DataRow(1, DisplayName = "one batch has been written")]
    public async Task A_store_that_cannot_write_what_waits_when_it_closes_also_reports_what_it_dropped_before(int batches)
    {
        using var folder = new Folder();
        var (store, dropped) = (await SqliteStore.OpenAsync(folder.File("nodi.db"), [FileServer.NewKey()]), new List<GapRecord>());
        store.RecordsDropped = dropped.Add;
        var left = 0;   // how many batches the disk still takes
        store.Disk = ended =>
        {
            if (ended ? Interlocked.Decrement(ref left) < 0 : Volatile.Read(ref left) == 0)
                throw new IOException("The disk is full.");
        };
        for (var i = 0; i < 700; i++)
            store.Add(Request(i, Start.AddSeconds(i), 60_000));
        Volatile.Write(ref left, batches);
        await UntilAsync(() => Volatile.Read(ref left) == 0, "they are written");
        await store.DisposeAsync();
        Assert.AreEqual(new GapRecord(Start.AddSeconds(100 * batches), Start.AddSeconds(699), 700 - 100 * batches), dropped.Single());
    }

    // ---- E10 ----

    [TestMethod]
    public async Task Records_that_are_too_old_are_not_read_and_are_deleted_in_small_transactions_and_nothing_of_them_remains()
    {
        await using var server = await LoggedServer.StartAsync(12, s => AddAuditors(s, ("all", ["root"]), ("of-a", ["A"])));
        Uuid[] accounts = [Id("boss"), Id("ada"), Id("tom"), Id("all")];
        await server.WriteAsync(Id("ada"), """{"op": "write", "text": "an-old-request", "writes": []}""", s =>
        {
            for (var i = 0; i < 4_000; i++)
                s.Create(Cctv.Group, Id("A"), v => v.Set(Core.Name, $"an-old-name-{i}"), Id($"old {i}"));
        });
        await server.DoAsync(null, s =>
        {
            for (var i = 0; i < 4_000; i++)
                s.Delete(Id($"old {i}"));
        });
        for (var day = 0; day < 130; day++)
        {
            server.Time.Now += TimeSpan.FromDays(1);
            for (var i = 0; i < 4; i++)
                await server.HappenAsync(accounts);
        }
        await server.WrittenAsync();

        var oldest = server.Time.Now - TimeSpan.FromDays(90);
        using var db = Open(server.Path);
        long Rows(string where = "") => new[] { "Commits", "Records" }.Sum(table => (long)Scalar(db, $"SELECT count(*) FROM {table} {where}")!) + (long)Scalar(db, "SELECT count(*) FROM Changes")! + (long)Scalar(db, "SELECT count(*) FROM RecordNodes")!;
        long Old() => new[] { "Commits", "Records" }.Sum(table => (long)Scalar(db, string.Create(CultureInfo.InvariantCulture, $"SELECT count(*) FROM {table} WHERE datetime(Time) < datetime('{oldest:yyyy-MM-ddTHH:mm:ss}')"))!);
        Assert.IsGreaterThan(100, Old());
        foreach (var deleted in new[] { false, true })
        {
            if (deleted)
            {
                var (before, most, transactions) = (Rows(), 0L, 0);
                server.Store.Disk = ended =>
                {
                    if (!ended)
                        return;
                    var now = Rows();
                    (most, before, transactions) = (Math.Max(most, before - now), now, transactions + 1);
                };
                var (all, rows) = (before, await server.DeleteRecordsAsync(oldest));
                server.Store.Disk = null;
                Assert.IsTrue(all - Rows() == rows && rows > 16_000, $"{rows} rows");
                Assert.IsTrue(most == 100 && transactions >= rows / 100, $"{most} rows at most in {transactions} transactions");
                Assert.AreEqual(0L, Old());
                Assert.AreEqual(0L, await server.Store.DeleteRecordsAsync(oldest));
            }
            foreach (var reader in new Uuid?[] { null, Id("all"), Id("of-a") })
            {
                foreach (var search in Enumerable.Range(0, 10).Select(i => i == 0 ? new LogSearch() : server.RandomSearch(accounts)))
                {
                    var from = search.From > oldest ? search.From : oldest;
                    Same(server.Expected(reader, search with { From = from }).Entries, (await ReadAsync(server.Engine, reader, search)).Entries, $"{deleted}, {Randomly.Who(reader)}, {search}");
                }
            }
            if (!deleted)
                Assert.IsTrue(Contains(Copied(), "an-old-name-3999") && Contains(Copied(), "an-old-request"));
        }

        // the newest number is stored elsewhere, so numbers never go back, also when no record is left
        var last = (long)Scalar(db, "SELECT Value FROM Store WHERE Name = 'Last'")!;
        await server.Store.DeleteRecordsAsync(DateTimeOffset.MaxValue);
        Assert.AreEqual(0L, Rows());
        db.Dispose();
        await server.RestartAsync();
        Assert.IsGreaterThanOrEqualTo(last, server.Engine.Sequence);
        Assert.IsFalse(Contains(Copied(), "an-old-name-") || Contains(Copied(), "an-old-request"), "what was deleted is overwritten");

        // the file with its write-ahead log, while the server has it open
        byte[] Copied() => [.. Read(server.Path), .. Read(server.Path + "-wal")];
    }

    [TestMethod]
    public async Task What_is_stored_and_deleted_while_a_page_is_read_does_not_change_the_page()
    {
        await using var server = await LoggedServer.StartAsync();
        await server.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8001));
        using var log = server.Store.Read();
        var before = All(log);
        Assert.IsTrue(before.Any(line => line.Contains("Cctv.Port")));

        await server.Store.DeleteRecordsAsync(DateTimeOffset.MaxValue);
        await server.Engine.DoAsync(s => s.Set(Id("ra"), Cctv.Port, 8002));
        CollectionAssert.AreEqual(before, All(log));
        using var next = server.Store.Read();
        Assert.HasCount(2, All(next), "the last commit, with one change");

        static List<string> All(ILogReader log)
            => [.. log.Records(new(null, null, false, null, null, null)).SelectMany(r => log.Changes(r.Position.Id).Select(c => $"{c}").Prepend($"{r}"))];
    }

    [TestMethod]
    public async Task A_deletion_stops_when_it_is_told_to()
    {
        await using var server = await LoggedServer.StartAsync();
        await server.DoAsync(null, s =>
        {
            for (var i = 0; i < 100; i++)
                s.Create(Cctv.Group, Id("A"), v => v.Set(Core.Name, $"{i}"));
        });
        using var db = Open(server.Path);
        var before = (long)Scalar(db, "SELECT count(*) FROM Changes")!;
        using var stopping = new CancellationTokenSource();
        server.Store.Disk = ended =>
        {
            if (ended)
                stopping.Cancel();
        };
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => server.Store.DeleteRecordsAsync(DateTimeOffset.MaxValue, stopping.Token));
        Assert.IsInRange(90, 100, before - (long)Scalar(db, "SELECT count(*) FROM Changes")!, "after the transaction that it was in");
    }
}
