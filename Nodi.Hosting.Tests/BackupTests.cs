using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using static Nodi.Tests.Installation;

namespace Nodi.Tests;

/// <summary>H9: the backups that a running server makes.</summary>
[TestClass]
public sealed class BackupTests
{
    [TestMethod]
    public async Task A_running_server_always_has_a_recent_backup_and_deletes_only_its_own_oldest_ones()
    {
        using var installation = new Installation();
        var time = new TestTime();   // noon on December 3
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) };
        string[] others = ["notes.txt", "nodi-old.db", "nodi-20200101T000000Z.db.bak", "Nodi-20200101T000000Z.db", "nodi-20200101.db"];
        foreach (var other in others)
            File.WriteAllText(In(other), "someone else's");
        File.WriteAllText(In("nodi-20261202T000000Z.db.partial"), "interrupted");

        await using (var app = await installation.StartAsync())
        {
            for (var day = 3; day <= 23; day++)
            {
                var name = $"nodi-202612{day:00}T120000Z.db";
                await UntilAsync(() => File.Exists(In(name)) && time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), name);
                await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Number, day));
                CollectionAssert.AreEquivalent(Enumerable.Range(3, day - 2).TakeLast(7).Select(d => $"nodi-202612{d:00}T120000Z.db").Concat(others).ToList(), Names());
                time.Now += TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1);
                Assert.HasCount(Math.Min(day - 2, 7) + others.Length, Names(), "not a second too early");
                time.Now += TimeSpan.FromSeconds(1);
            }
            await UntilAsync(() => File.Exists(In("nodi-20261224T120000Z.db")), "the last one");
            await app.StopAsync();
        }
        Assert.HasCount(22, installation.Log.Where(l => l.Level == LogLevel.Information && l.Text.StartsWith("The server has made the backup", StringComparison.Ordinal)));
        Assert.IsTrue(others.All(o => File.ReadAllText(In(o)) == "someone else's"));
        Assert.IsFalse(installation.Log.Any(l => l.Level >= LogLevel.Warning), "also without any files");

        // restored, each is the database as it was then
        foreach (var day in new[] { 18, 21, 24 })
        {
            File.Copy(In($"nodi-202612{day:00}T120000Z.db"), installation.Database, overwrite: true);
            await using var app = await installation.StartAsync(s => s.AddWork());
            await using var client = await ConnectAsync(app);
            Assert.AreEqual(day - 1, client.Copy.Get(Core.RootId).Get(Work.Number));
            await app.StopAsync();
        }

        string In(string name) => Path.Combine(installation.Backups, name);
        List<string> Names() => [.. Directory.EnumerateFiles(installation.Backups).Select(f => Path.GetFileName(f)!)];
    }

    [TestMethod]
    public async Task A_server_that_starts_makes_a_backup_only_if_the_newest_is_old_enough()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) { Every = TimeSpan.FromHours(2), Retained = 2 } };
        await RunAsync(1);
        time.Now += TimeSpan.FromHours(1);
        await RunAsync(1, waiting: TimeSpan.FromHours(1));
        time.Now += TimeSpan.FromHours(3);
        await RunAsync(2);
        time.Now += TimeSpan.FromDays(100);   // such as a server that was turned off
        await RunAsync(2);

        // a backup from the future, after the clock was set back, does not count as recent
        time.Now -= TimeSpan.FromDays(50);
        await RunAsync(2);
        Assert.IsTrue(File.Exists(Path.Combine(installation.Backups, $"nodi-{time.Now:yyyyMMdd'T'HHmmss'Z'}.db")));

        async Task RunAsync(int count, TimeSpan? waiting = null)
        {
            await using var app = await installation.StartAsync();
            await UntilAsync(() => time.HasTimerAt(time.Now + (waiting ?? TimeSpan.FromHours(2))), "it waits for the next one");
            Assert.HasCount(count, Directory.GetFiles(installation.Backups));
            await app.StopAsync();
        }
    }

    [TestMethod]
    public async Task A_backup_that_fails_is_logged_deletes_nothing_and_is_tried_again_after_an_hour()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) { Retained = 1 } };
        Directory.Delete(installation.Backups);   // a disk that is not connected
        await using var app = await installation.StartAsync();
        for (var i = 1; i <= 2; i++)
        {
            await UntilAsync(() => Faults() == i && time.HasTimerAt(time.Now + TimeSpan.FromHours(1)), "a failure");
            Assert.IsFalse(Directory.Exists(installation.Backups), "the server does not create the folder");
            time.Now += TimeSpan.FromHours(1);
        }
        await UntilAsync(() => Faults() == 3 && time.HasTimerAt(time.Now + TimeSpan.FromHours(1)), "a failure");
        Directory.CreateDirectory(installation.Backups);
        time.Now += TimeSpan.FromHours(1);
        await UntilAsync(() => Directory.Exists(installation.Backups) && Directory.GetFiles(installation.Backups, "*.db").Length == 1 && time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "a backup");

        // one that fails after it has begun
        var made = Directory.GetFiles(installation.Backups).Single();
        time.Now += TimeSpan.FromHours(23);
        var blocked = Path.Combine(installation.Backups, $"nodi-{time.Now + TimeSpan.FromHours(1):yyyyMMdd'T'HHmmss'Z'}.db");
        Directory.CreateDirectory(blocked);
        time.Now += TimeSpan.FromHours(1);
        await UntilAsync(() => Faults() == 4 && time.HasTimerAt(time.Now + TimeSpan.FromHours(1)), "a failure");
        Assert.IsTrue(File.Exists(made), "nothing is deleted");
        Assert.IsTrue(File.Exists(blocked + ".partial"));
        Directory.Delete(blocked);
        time.Now += TimeSpan.FromHours(1);
        await UntilAsync(() => time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "a backup");
        Assert.AreEqual($"nodi-{time.Now:yyyyMMdd'T'HHmmss'Z'}.db", Path.GetFileName(Directory.GetFiles(installation.Backups).Single()), "without the interrupted one");
        await using var client = await ConnectAsync(app);   // and the server ran throughout

        int Faults() => installation.Log.Count(l => l.Level == LogLevel.Error && l.Text.Contains("The backup in", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task A_server_that_stops_while_it_makes_a_backup_finishes_it_first()
    {
        using var installation = new Installation();
        installation.Settings = installation.Settings with { Backups = new(installation.Backups) { Retained = 1 } };
        var old = Path.Combine(installation.Backups, "nodi-20200101T000000Z.db");
        File.WriteAllText(old, "");
        using var made = new ManualResetEventSlim();
        installation.Logged = text =>
        {
            if (!text.StartsWith("The server has made the backup", StringComparison.Ordinal))
                return;
            made.Set();
            Thread.Sleep(500);   // the old one is still to be deleted
        };
        await using var app = await installation.StartAsync();
        Assert.IsTrue(made.Wait(TimeSpan.FromSeconds(15)));
        await app.StopAsync();
        Assert.IsFalse(File.Exists(old));
        Assert.HasCount(1, Directory.GetFiles(installation.Backups));
    }

    [TestMethod]
    public async Task A_program_makes_a_backup_of_the_running_server_when_it_asks_for_one()
    {
        using var installation = new Installation();
        await using var app = await installation.StartAsync();
        var path = Path.Combine(installation.Backups, "mine.db");
        await app.BackupAsync(path);
        await app.StopAsync();
        Assert.IsEmpty(Directory.GetFiles(installation.Backups).Except([path]), "the server makes none itself");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => app.BackupAsync(path + "2"));
        await using var store = await SqliteStore.OpenAsync(path, KeyFile.Read(installation.KeyFile));
    }
}
