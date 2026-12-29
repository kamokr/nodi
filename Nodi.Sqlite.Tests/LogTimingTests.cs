using System.Diagnostics;
using System.Globalization;
using System.Net;
using static Nodi.Tests.FileServer;
using static Nodi.Tests.Folder;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>The times and sizes that Audit states, measured as Persistence's are (<see cref="TimingTests"/>). They run alone, because other tests would slow them down.</summary>
[TestClass]
public sealed class LogTimingTests
{
    public TestContext TestContext { get; set; } = null!;

    private static bool IsSlow => Environment.GetEnvironmentVariable("NODI_SLOW_DISK") is not null;

    /// <summary>The times that some work took, in milliseconds.</summary>
    private readonly record struct Times(double Median, double Most, int Count)
    {
        public static Times Of(IEnumerable<double> times) => times.Order().ToList() is var all ? new(all[all.Count / 2], all[^1], all.Count) : default;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Median:F2} ms (the slowest of {Count}: {Most:F1})");
    }

    private static async Task<Times> TimesAsync(int count, Func<int, Task> work)
    {
        var times = new List<double>();
        for (var i = 0; i < count; i++)
        {
            var watch = Stopwatch.StartNew();
            await work(i);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        return Times.Of(times);
    }

    /// <summary>A log with this many commits of one change each and as many records of requests that stored none, over the last 80 days.</summary>
    /// <returns>The bytes that a request takes in the file, and that a commit with one change takes.</returns>
    private static (double Request, double Commit) FillLog(string path, List<Uuid> nodes, int count)
    {
        using var db = Open(path);
        Scalar(db, "PRAGMA journal_mode = WAL; PRAGMA synchronous = OFF; PRAGMA cache_size = -500000; CREATE TEMP TABLE Nodes (I INTEGER PRIMARY KEY, Node BLOB, Text TEXT)");
        foreach (var (i, node) in nodes.Index())
            Scalar(db, $"INSERT INTO Nodes VALUES ({i}, x'{Convert.ToHexString(node.ToByteArray())}', '{node}')");
        var (from, boss) = (DateTimeOffset.UtcNow.AddDays(-80), $"x'{Convert.ToHexString(Id("boss").ToByteArray())}'");
        // the sample tree was created just now: its commits move to the beginning, so that the log is in the order of time
        Scalar(db, string.Create(CultureInfo.InvariantCulture, $"UPDATE Commits SET Time = '{from.AddDays(-1):yyyy-MM-ddTHH:mm:ss.fff}+00:00'"));
        var last = (long)Scalar(db, "SELECT max(Number) FROM Commits")!;
        string At(string i) => string.Create(CultureInfo.InvariantCulture, $"strftime('%Y-%m-%dT%H:%M:%f', {from.ToUnixTimeMilliseconds() / 1000.0:F3} + {i} * {80 * 86400.0 / count:F6}, 'unixepoch') || '+00:00'");
        long Size() => (long)Scalar(db, "PRAGMA page_count")! * (long)Scalar(db, "PRAGMA page_size")!;
        var empty = Size();
        Scalar(db, $"""
            BEGIN;
            WITH RECURSIVE N(I) AS (SELECT 1 UNION ALL SELECT I + 1 FROM N WHERE I < {count})
            INSERT INTO Commits (Number, Time, Account, AsServer) SELECT {last} + I, {At("I")}, {boss}, 0 FROM N;
            WITH RECURSIVE N(I) AS (SELECT 1 UNION ALL SELECT I + 1 FROM N WHERE I < {count})
            INSERT INTO Changes SELECT {last} + I, (SELECT Node FROM Nodes WHERE Nodes.I = N.I * 7919 % {nodes.Count}), 'Cctv.Port', '', 8000 + I % 100, 8001 + I % 100 FROM N;
            UPDATE Store SET Value = {last + count} WHERE Name = 'Last';
            COMMIT;
            """);
        var withCommits = Size();
        Scalar(db, $"""
            BEGIN;
            WITH RECURSIVE N(I) AS (SELECT 1 UNION ALL SELECT I + 1 FROM N WHERE I < {count})
            INSERT INTO Records (Id, Kind, Time, Last, Refused, Account, Address, Arrived, Request, Size)
                SELECT I, 'request', {At("I")}, {last} + I, 0, {boss}, '10.1.4.22', {At("I")}, json_object('id', I, 'op', 'invoke', 'node', (SELECT Text FROM Nodes WHERE Nodes.I = N.I * 7927 % {nodes.Count}), 'action', 'Cctv.GetDeviceInfo'), 130 FROM N;
            INSERT INTO RecordNodes SELECT Nodes.Node, Records.Id FROM Records JOIN Nodes ON Nodes.I = Records.Id * 7927 % {nodes.Count};
            COMMIT;
            """);
        return ((double)(Size() - withCommits) / count, (double)(withCommits - empty) / count);
    }

    [TestMethod, DoNotParallelize]
    [DataRow(100_000, DisplayName = "a log of 100 000 changes and 100 000 requests")]
    [DataRow(2_000_000, DisplayName = "a log of 2 million of each")]
    public async Task The_log_takes_the_time_and_room_that_the_document_states(int count)
    {
        if (count > 100_000 && Environment.GetEnvironmentVariable("NODI_LARGER_WORLD") is null)
            Assert.Inconclusive("The larger log takes minutes to create: set NODI_LARGER_WORLD to measure it.");
        using var folder = new Folder();
        var (path, keys, nodes, random) = (folder.File("nodi.db"), new[] { NewKey() }, new List<Uuid>(), new Random(5));
        await using (var server = await StartAsync(path, keys, fill: true))
        {
            await server.Engine.DoAsync(s =>
            {
                for (var i = 0; i < 1_500; i++)
                    nodes.Add(s.Create(Cctv.Recorder, Id("B"), v => v.Set(Core.Name, $"Recorder {i}").Set(Cctv.Host, $"10.2.{i / 256}.{i % 256}")));
                s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "A quiet site"), Id("quiet"));   // with so many nodes that a search for it reads the whole log
                for (var i = 0; i < 1_500; i++)
                    s.Create(Cctv.Recorder, Id("quiet"), v => v.Set(Core.Name, $"Recorder {i}").Set(Cctv.Host, $"10.3.{i / 256}.{i % 256}"));
            });
        }
        var (perRequest, perCommit) = FillLog(path, nodes, count);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            file.Flush(flushToDisk: true);   // so that the disk is not still writing it while the reads are measured
        void Say(string text) => TestContext.WriteLine(text);
        Say($"{count:N0} of each: {new FileInfo(path).Length / 1e6:F0} MB, a request {perRequest:F0} bytes, a commit with one change {perCommit:F0}");
        Assert.IsInRange(300, 400, perRequest);

        await using var running = await StartAsync(path, keys);
        var (engine, store) = (running.Engine, running.Store);
        var admin = Id("boss");
        Task Commit(int i) => engine.DoAsync(s => s.Set(nodes[random.Next(nodes.Count)], Cctv.Port, 9_000 + i));
        async Task Read(LogSearch search, int pages = 1)
        {
            LogPosition? after = null;
            for (var i = 0; i < pages; i++)
            {
                (_, after) = await engine.ReadLogAsync(admin, search, after);
                Assert.IsNotNull(after, "there is more");
            }
        }

        // reading
        await Read(new());
        var first = await TimesAsync(20, _ => Read(new()));
        var ofNode = await TimesAsync(50, i => Read(new() { Node = nodes[i * 13], Limit = 100 }));
        var ofPart = await TimesAsync(5, _ => Read(new() { Node = Id("B"), Limit = 100 }));
        var rare = await TimesAsync(3, _ => Read(new() { Node = Id("quiet") }, 10));   // 10 000 for each page
        var newest = await TimesAsync(20, _ => Read(new()));
        Say($"The newest 100 entries: {first} at first, and then {newest}. Those of one node: {ofNode}. Those of a site with 1 500 nodes: {ofPart}. Reading 100 000 records: {rare}.");

        // commits, alone and while others read
        _ = await TimesAsync(50, Commit);
        var alone = await TimesAsync(300, Commit);
        Times whileReading;
        using (var enough = new CancellationTokenSource())
        {
            var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
            {
                while (!enough.IsCancellationRequested)
                    await Read(new() { Node = Id("quiet") }, 10);
            })).ToList();
            await Task.Delay(100);
            whileReading = await TimesAsync(300, Commit);
            await enough.CancelAsync();
            await Task.WhenAll(readers);
        }

        // batches of records, and commits during them
        var ends = new List<double>();
        var clock = Stopwatch.StartNew();
        List<double> Transactions(Action start)
        {
            ends.Clear();
            store.Disk = ended =>
            {
                if (ended)
                    ends.Add(clock.Elapsed.TotalMilliseconds);
            };
            start();
            store.Disk = null;
            return [.. ends.Zip(ends.Skip(1), (a, b) => b - a)];
        }
        void Flood(int records)
        {
            for (var i = 0; i < records; i++)
            {
                var now = DateTimeOffset.UtcNow;
                store.Add(new RequestRecord(Uuid.NewRandom(), now, now, admin, IPAddress.Loopback, $$"""{"id":{{i}},"op":"invoke","node":"{{nodes[i % nodes.Count]}}","action":"Cctv.GetDeviceInfo"}""", 130, null, null));
            }
        }
        var batches = Times.Of(Transactions(() =>
        {
            Flood(4_100);
            while (ends.Count < 41)
                Thread.Sleep(20);
        }));
        Flood(20_000);
        await Task.Delay(1_050);
        var whileWriting = await TimesAsync(100, Commit);

        // deleting the oldest 2 percent, and commits during it
        var deletions = Times.Of(Transactions(() => store.DeleteRecordsAsync(DateTimeOffset.UtcNow.AddDays(-78)).Wait()).Take(200));
        var deleting = Task.Run(() => store.DeleteRecordsAsync(DateTimeOffset.UtcNow.AddDays(-70)));
        var whileDeleting = await TimesAsync(100, Commit);
        Assert.IsFalse(deleting.IsCompleted && count > 100_000, "it deleted throughout");
        await deleting;
        Say($"A commit: {alone}. While three read: {whileReading}. While records are written: {whileWriting}. While old records are deleted: {whileDeleting}.");
        Say($"100 records written: {batches}. 100 rows deleted: {deletions}.");
        if (IsSlow)
            return;
        // the medians, with room for a disk that other programs use, and for tests that run in Debug
        Assert.IsLessThan(40, newest.Median);
        Assert.IsLessThan(80, ofNode.Median);   // in the larger log, each node has 20 times as many entries
        Assert.IsLessThan(3_000, rare.Median);
        Assert.IsLessThan(3 * alone.Median, whileReading.Median, "a commit does not wait for readers");
        Assert.IsLessThan(20, batches.Median);
        Assert.IsLessThan(20, deletions.Median);
        Assert.IsLessThan(alone.Median * 3 + batches.Median * 2, whileWriting.Median, "a commit waits for at most one transaction");
        Assert.IsLessThan(alone.Median * 3 + deletions.Median * 2, whileDeleting.Median, "a commit waits for at most one transaction");
    }
}
