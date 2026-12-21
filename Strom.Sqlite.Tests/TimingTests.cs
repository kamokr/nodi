using System.Diagnostics;
using static Strom.Tests.FileServer;
using static Strom.Tests.Folder;

namespace Strom.Tests;

/// <summary>The times and sizes that Persistence states, measured on an NVMe SSD under Windows 11. Each runs alone, because other tests would slow it down. With <c>STROM_SLOW_DISK</c> set, as on CI, the times are reported but not checked, because they depend on the disk; the sizes are always checked.</summary>
[TestClass]
public sealed class TimingTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <param name="commit">The time of a commit that sets one port, in milliseconds.</param>
    /// <param name="start">The time of a startup, in seconds.</param>
    [TestMethod, DoNotParallelize]
    [DataRow(1_000, 2.5, 0.5, DisplayName = "the example world")]
    [DataRow(10_000, 3.0, 6.6, DisplayName = "the larger world")]
    public async Task A_commit_a_start_a_fact_and_a_change_take_the_time_and_room_that_the_document_states(int recorders, double commit, double start)
    {
        if (recorders > 1_000 && Environment.GetEnvironmentVariable("STROM_LARGER_WORLD") is null)
            Assert.Inconclusive("The larger world takes minutes to create: set STROM_LARGER_WORLD to measure it.");
        using var folder = new Folder();
        var (path, keys, random) = (folder.File("strom.db"), new[] { NewKey() }, new Random(5));
        List<Uuid> ids = [];
        double perCommit;
        await using (var server = await StartAsync(path, keys, setup: s => s.Load(World.Module)))
        {
            var site = Uuid.NewRandom();
            await server.Engine.DoAsync(s => s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Site"), site));
            for (var r = 0; r < recorders; r++)
            {
                var host = $"10.{r / 65536}.{r / 256 % 256}.{r % 256}";
                await server.Engine.DoAsync(s =>
                {
                    ids.Add(s.Create(World.Recorder, site, v => v.Set(Core.Name, $"Recorder {host}").Set(World.Host, host).Set(World.Username, "admin").Set(World.Password, new Secret("device"))));
                    for (var c = 0; c < 20; c++)
                        s.Create(World.Channel, ids[^1], v => v.Set(Core.Name, $"Channel {c + 1}"));
                });
            }
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 300; i++)
                await server.Engine.DoAsync(s => s.Set(ids[random.Next(ids.Count)], World.Port, 8001 + random.Next(1000)));
            perCommit = watch.Elapsed.TotalMilliseconds / 300;
        }

        var started = TimeSpan.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var watch = Stopwatch.StartNew();
            await using var server = await StartAsync(path, keys, setup: s => s.Load(World.Module));
            started = TimeSpan.FromTicks(Math.Min(started.Ticks, watch.Elapsed.Ticks));
            Assert.AreEqual(recorders * 21, server.Engine.Read().OfType(World.Recorder).Count() + server.Engine.Read().OfType(World.Channel).Count());
        }
        var (perFact, perChange, facts, all) = Room(path);
        TestContext.WriteLine($"{recorders} recorders: a commit {perCommit:F2} ms (the document: {commit} ms), a start {started.TotalSeconds:F2} s (the document: {start} s), a fact {perFact:F0} bytes and a change {perChange:F0} (the document: 50 and 130), {facts / 1e6:F1} MB without the log and {all / 1e6:F1} MB with it");
        if (Environment.GetEnvironmentVariable("STROM_SLOW_DISK") is null)
        {
            Assert.IsLessThan(commit * 3, perCommit);   // a disk takes longer to sync while other programs write to it, and tests run in Debug
            Assert.IsLessThan(start * 3, started.TotalSeconds);
        }
        Assert.IsInRange(50 * 0.85, 50 * 1.15, perFact);   // about: within 15 percent
        Assert.IsInRange(130 * 0.85, 130 * 1.15, perChange);
    }

    /// <returns>The bytes that a fact takes, in the file without records and free pages, and that a change takes in the log, in the file as the server left it, as the document measures them. Then the bytes of all facts, and of the file. It deletes the records.</returns>
    private static (double PerFact, double PerChange, long Facts, long All) Room(string path)
    {
        using var db = Open(path);
        long Pragma(string name) => (long)Scalar(db, $"PRAGMA {name}")!;
        var (facts, changes) = ((long)Scalar(db, "SELECT count(*) FROM Facts")!, (long)Scalar(db, "SELECT count(*) FROM Changes")!);
        var withRecords = (Pragma("page_count") - Pragma("freelist_count")) * Pragma("page_size");
        foreach (var sql in new[] { "DELETE FROM Changes", "DELETE FROM Commits", "VACUUM" })
            Scalar(db, sql);
        var withoutRecords = Pragma("page_count") * Pragma("page_size");
        return ((double)withoutRecords / facts, (double)(withRecords - withoutRecords) / changes, withoutRecords, withRecords);
    }

    /// <summary>The core's example world, as Persistence measured it.</summary>
    private static class World
    {
        public static readonly Permission LiveView = new("W.LiveView"), DeviceInfo = new("W.DeviceInfo");
        public static readonly Permission Management = new("W.Management", LiveView, DeviceInfo);
        public static readonly Property<string> State = new("W.State") { Read = Permission.Anyone, Write = Permission.Nobody, Memory = true, Initial = "Unknown" };
        public static readonly Property<string> Host = new("W.Host") { Required = true, MaxLength = 255 };
        public static readonly Property<int> Port = new("W.Port") { Initial = 8000, Min = 1, Max = 65535 };
        public static readonly Property<string> Username = new("W.Username") { Read = Management };
        public static readonly Property<Secret> Password = new("W.Password") { Read = Management };
        public static readonly Property<string> Firmware = new("W.Firmware") { Write = Permission.Nobody };
        public static readonly Rule OwnHost = new("W.OwnHost", "has a host and port of its own", n =>
            n.Where(Host, n.Get(Host)).Count(o => o.Id != n.Id && o.Parent == n.Parent && o.Get(Port) == n.Get(Port)));
        public static readonly NodeType Recorder = new("W.Recorder")
        {
            Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Management,
            Properties = [Core.Name, Core.Tags, State, Host, Port, Username, Password, Firmware], Rules = [OwnHost],
        };
        public static readonly NodeType Channel = new("W.Channel") { Under = () => [Recorder], Read = LiveView, Manage = Management, Properties = [Core.Name, Core.Tags, State] };
        public static readonly Module Module = new("W") { Permissions = [LiveView, DeviceInfo, Management], Types = [Recorder, Channel] };
    }
}
