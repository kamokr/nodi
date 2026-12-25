using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using static Nodi.Tests.Installation;

namespace Nodi.Tests;

/// <summary>What a server does for the audit log: it stores the records of requests and sign-ins (Audit's E3 and E4), deletes old ones (E10), and makes a backup before it upgrades the file (H9).</summary>
[TestClass]
public sealed class AuditTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>What the administrator reads of the log, oldest entries first.</summary>
    private static async Task<List<LogEntry>> LogOf(WebApplication app)
    {
        var engine = EngineOf(app);
        var administrator = engine.Read().Where(Core.Login, "admin").Single().Id;
        var entries = new List<LogEntry>();
        LogPosition? after = null;
        do
        {
            (var page, after) = await engine.ReadLogAsync(administrator, new() { Limit = 1000 }, after);
            entries.InsertRange(0, page.Entries.Reverse());
        }
        while (after is not null);
        return entries;
    }

    private static int Texts(Installation installation, LogLevel level, string start) => installation.Log.Count(l => l.Level == level && l.Text.StartsWith(start, StringComparison.Ordinal));

    [TestMethod]
    public async Task What_people_do_is_in_the_log_and_the_program_receives_its_records_too()
    {
        using var installation = new Installation();
        var (requests, signIns) = (new ConcurrentQueue<RequestRecord>(), new ConcurrentQueue<SignInRecord>());
        installation.Settings = installation.Settings with
        {
            Gateway = installation.Settings.Gateway with { Recorded = requests.Enqueue }, SignIn = installation.Settings.SignIn with { Recorded = signIns.Enqueue },
        };
        await installation.SetUpAsync();
        await using (var app = await installation.StartAsync())
        {
            await Assert.ThrowsExactlyAsync<Refused>(() => NodiClient.SignInAsync(ServerAt(app), "admin", "not the password"));
            await using var client = await ConnectAsync(app);
            await client.WriteAsync(w => w.Set(Core.RootId, Work.Number, 7));
            await client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, 1));
            await Assert.ThrowsExactlyAsync<Failed>(() => client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, -5)));   // the handler fails
            await UntilAsync(() => LogOf(app).Result.OfType<RequestEntry>().Any(), "the records are written while the server runs");
            await client.WriteAsync(w => w.Set(Core.RootId, Work.Number, 8));
            await app.StopAsync();   // which writes the last one
        }
        Assert.HasCount(4, requests);
        CollectionAssert.AreEqual(new[] { SignInOutcome.WrongPassword, SignInOutcome.SignedIn }, signIns.Select(s => s.Outcome).ToList());

        await using var again = await installation.StartAsync();
        var entries = await LogOf(again);
        CollectionAssert.AreEqual(signIns.Select(s => (s.Time.ToUnixTimeMilliseconds(), s.Outcome)).ToList(), entries.OfType<SignInEntry>().Select(e => (e.Time.ToUnixTimeMilliseconds(), e.Outcome)).ToList());
        var made = entries.Select(e => e is CommitEntry { Request: { } r } ? r : (e as RequestEntry)?.Request).Where(r => r is not null).ToList();
        CollectionAssert.AreEqual(requests.Select(r => (r.Arrived.ToUnixTimeMilliseconds(), r.Request)).ToList(), made.Select(r => (r!.Arrived.ToUnixTimeMilliseconds(), r.Json)).ToList());
        Assert.HasCount(1, entries.OfType<RequestEntry>().ToList(), "only the refused one stored no commit");
        await again.StopAsync();
    }

    [TestMethod]
    public async Task While_the_disk_is_full_the_records_wait_and_the_operator_is_told()
    {
        using var installation = new Installation();
        var full = false;
        var records = new ConcurrentQueue<RequestRecord>();
        installation.Settings = installation.Settings with { Gateway = installation.Settings.Gateway with { Recorded = records.Enqueue } };
        await using var app = await installation.StartAsync(opened: s => s.Disk = ended =>
        {
            if (!ended && full)
                throw new IOException("The disk is full.");
        });
        await using var client = await ConnectAsync(app);
        full = true;
        const string Fails = "The records of requests and sign-ins cannot be written", Succeeds = "The records of requests and sign-ins can be written";
        for (var i = 1; i <= 5; i++)
        {
            await Assert.ThrowsAsync<Exception>(() => client.WriteAsync(w => w.Set(Core.RootId, Work.Number, i)));
            await Task.Delay(500);   // through several attempts to write them
        }
        await UntilAsync(() => Texts(installation, LogLevel.Error, Fails) == 1, "the operator is told");
        full = false;
        await UntilAsync(() => Texts(installation, LogLevel.Information, Succeeds) == 1, "the operator is told again");
        Assert.AreEqual(1, Texts(installation, LogLevel.Error, Fails), "once for each outage");
        Assert.HasCount(5, (await LogOf(app)).OfType<RequestEntry>().ToList());
        Assert.HasCount(5, records);
        await app.StopAsync();
        Assert.AreEqual(5L, installation.InDatabase("SELECT count(*) FROM Records WHERE Kind = 'request'"), "none is there twice");
    }

    [TestMethod]
    public async Task A_server_that_cannot_write_its_last_records_says_how_many_are_missing()
    {
        using var installation = new Installation();
        var full = false;
        await using var app = await installation.StartAsync(opened: s => s.Disk = ended =>
        {
            if (!ended && full)
                throw new IOException("The disk is full.");
        });
        await using var client = await ConnectAsync(app);
        await UntilAsync(() => LogOf(app).Result.OfType<SignInEntry>().Any(), "the record of the sign-in is written");
        full = true;
        for (var i = 1; i <= 3; i++)
            await Assert.ThrowsAsync<Exception>(() => client.WriteAsync(w => w.Set(Core.RootId, Work.Number, i)));
        await app.StopAsync();
        Assert.AreEqual(1, Texts(installation, LogLevel.Error, "The audit log lacks 3 records of requests and sign-ins, from "));
    }

    [TestMethod]
    public async Task Every_request_that_ended_before_the_server_stopped_is_in_its_log()
    {
        using var installation = new Installation();
        var records = new ConcurrentQueue<RequestRecord>();
        installation.Settings = installation.Settings with { Gateway = installation.Settings.Gateway with { Recorded = records.Enqueue } };
        var cancelled = Machine.More(60_000);   // the milliseconds of the one that is cancelled
        await using (var app = await installation.StartAsync(stopIn: TimeSpan.FromSeconds(2)))
        {
            await using var client = await ConnectAsync(app);
            var others = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ConnectAsync(app)));
            var stubborn = client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, Machine.More(4000)).Set(Work.Stubborn, true));
            var working = client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, cancelled));   // which heeds that it is cancelled
            var writing = others.Select(async other =>
            {
                try
                {
                    for (var i = 0; ; i++)
                    {
                        if (i % 2 == 0)
                            await other.WriteAsync(w => w.Set(other.Account, Core.Name, $"{Uuid.NewRandom()}"));
                        else
                            await other.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, 3));
                    }
                }
                catch (Exception e) when (e is ConnectionLost or OperationCanceledException or Refused { Why: Why.NotNow })
                {
                }
            }).ToList();
            await UntilAsync(() => records.Count > 100 && installation.Events.Count(e => e == "handler runs") >= 2, "requests");
            await app.StopAsync();
            await app.DisposeAsync();   // as RunAsync does
            Assert.IsFalse(records.Any(r => r.Request!.Contains("true", StringComparison.Ordinal)), "the stubborn handler still runs");
            await Task.WhenAll(writing);
            foreach (var other in others)
                await other.DisposeAsync();
            await Assert.ThrowsAsync<Exception>(() => working);
            await Assert.ThrowsAsync<Exception>(() => stubborn);
            await UntilAsync(() => records.Any(r => r.Request!.Contains("true", StringComparison.Ordinal)), "the stubborn handler ends");
        }
        await using var again = await installation.StartAsync();
        var ended = records.Where(r => !r.Request!.Contains("true", StringComparison.Ordinal)).Select(r => r.Request).ToList();
        Assert.Contains(r => r!.Contains($"{cancelled}", StringComparison.Ordinal), ended, "the one that was cancelled");
        var made = (await LogOf(again)).Select(e => (e is CommitEntry { Request: { } r } ? r : (e as RequestEntry)?.Request)?.Json).Where(r => r is not null).ToList();
        CollectionAssert.AreEquivalent(ended, made);
        await again.StopAsync();
    }

    [TestMethod]
    public async Task Records_are_deleted_within_an_hour_of_becoming_too_old()
    {
        using var installation = new Installation();
        var time = new TestTime();   // noon on December 3
        installation.Settings = installation.Settings with { Time = time, AuditRetention = TimeSpan.FromDays(30) };
        await installation.SetUpAsync();   // at noon
        var failing = false;
        await using (var app = await installation.StartAsync(opened: s => s.Disk = ended =>
        {
            if (!ended && failing)
                throw new IOException("The disk is full.");
        }))
        {
            await Next();
            var start = time.Now;
            for (var day = 1; day <= 40; day++)
            {
                time.Now = start + TimeSpan.FromDays(day);
                await Next();
                await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Number, day));
                var oldest = installation.InDatabase("SELECT min(Time) FROM Commits");
                Assert.AreEqual(Text(start + TimeSpan.FromDays(Math.Max(day - 30, 0))), ((string)oldest!)[..16], $"day {day}");
            }
            // hour by hour
            time.Now += Hour / 2;
            await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Number, 99));
            Assert.AreEqual(31L + 1, installation.InDatabase("SELECT count(*) FROM Commits"));
            Assert.HasCount(31, (await EngineOf(app).ReadLogAsync(null, new() { Limit = 1000 })).Page.Entries.OfType<CommitEntry>().ToList(), "the one that is too old is not read, although it has not been deleted");
            time.Now += Hour / 2;
            await Next();
            Assert.AreEqual(30L + 1, installation.InDatabase("SELECT count(*) FROM Commits"), "one of 30 days and an hour ago");

            // a deletion that fails is tried again
            failing = true;
            time.Now += TimeSpan.FromDays(1);
            await Next();
            Assert.AreEqual(1, Texts(installation, LogLevel.Error, "Old records of the audit log could not be deleted. The server tries again in 1 hour."));
            Assert.AreEqual(31L, installation.InDatabase("SELECT count(*) FROM Commits"));
            failing = false;
            time.Now += Hour;
            await Next();
            Assert.AreEqual(30L, installation.InDatabase("SELECT count(*) FROM Commits"));
            await app.StopAsync();
        }

        // a server that starts deletes what has become too old while it was stopped
        time.Now += TimeSpan.FromDays(10);
        await using (var app = await installation.StartAsync())
        {
            await Next();
            Assert.AreEqual(20L, installation.InDatabase("SELECT count(*) FROM Commits"));
            await app.StopAsync();
        }

        // and one without a period retains everything
        time.Now += TimeSpan.FromDays(10_000);
        installation.Settings = installation.Settings with { AuditRetention = null };
        await using (var app = await installation.StartAsync())
        {
            await Task.Delay(500);
            Assert.IsFalse(time.HasTimerAt(time.Now + Hour));
            Assert.HasCount(20, (await EngineOf(app).ReadLogAsync(null, new() { Limit = 1000 })).Page.Entries.OfType<CommitEntry>().ToList());
            await app.StopAsync();
        }
        Assert.AreEqual(20L, installation.InDatabase("SELECT count(*) FROM Commits"));

        Task Next() => UntilAsync(() => time.HasTimerAt(time.Now + Hour), "the next deletion is planned");
        static string Text(DateTimeOffset time) => $"{time:yyyy-MM-ddTHH:mm}";
    }

    [TestMethod]
    public async Task A_server_that_stops_waits_for_a_deletion_and_says_when_it_does_not_end_in_time()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, AuditRetention = TimeSpan.FromDays(30) };
        await installation.SetUpAsync();
        using var ends = new ManualResetEventSlim();
        var (deletes, blocks) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), false);
        await using var app = await installation.StartAsync(stopIn: TimeSpan.FromSeconds(1), opened: s => s.Disk = ended =>
        {
            if (ended || !Volatile.Read(ref blocks))
                return;
            deletes.TrySetResult();
            ends.Wait();
        });
        await UntilAsync(() => time.HasTimerAt(time.Now + Hour), "the first deletion has ended");
        Volatile.Write(ref blocks, true);
        time.Now += TimeSpan.FromDays(40);
        await deletes.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(30)));
        var stopping = Task.Run(() => app.StopAsync());
        await UntilAsync(() => Texts(installation, LogLevel.Warning, "The deletion of old records did not end within the time limit.") == 1, "the operator is told");
        Assert.IsFalse(stopping.IsCompleted, "the store closes after the transaction");
        ends.Set();
        await stopping;
        Assert.AreEqual(0L, installation.InDatabase("SELECT count(*) FROM Commits"), "the transaction was completed");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task A_server_does_not_start_with_a_period_that_is_not_positive(int days)
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        installation.Settings = installation.Settings with { AuditRetention = TimeSpan.FromDays(days) };
        Assert.AreEqual(nameof(RunSettings.AuditRetention), (await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => installation.StartAsync())).ParamName);
    }

    [TestMethod]
    public async Task A_server_makes_a_backup_before_it_upgrades_its_database_and_does_not_start_if_that_fails()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        var current = Path.Combine(installation.Root, "current.db");
        File.Move(installation.Database, current);
        OldFile.Create(installation.Database, current);
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) };
        Directory.Delete(installation.Backups);   // a disk that is not connected
        var failed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => installation.StartAsync());
        Assert.IsInstanceOfType<DirectoryNotFoundException>(failed.InnerException);
        Assert.AreEqual(1L, installation.InDatabase("PRAGMA user_version"));

        Directory.CreateDirectory(installation.Backups);
        await using (var app = await installation.StartAsync())
        {
            await UntilAsync(() => time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "it waits for the next one");
            await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Number, 5));
            await app.StopAsync();
        }
        var backup = Directory.GetFiles(installation.Backups).Single();
        Assert.AreEqual($"nodi-{time.Now:yyyyMMdd'T'HHmmss'Z'}.db", Path.GetFileName(backup));
        using (var db = Folder.Open(backup))
            Assert.AreEqual(1L, Folder.Scalar(db, "PRAGMA user_version"), "it still has the old layout");
        Assert.AreEqual(3L, installation.InDatabase("PRAGMA user_version"));

        // the backup is a database that a server starts with; one that makes no backups says so
        File.Copy(backup, installation.Database, overwrite: true);
        installation.Settings = installation.Settings with { Backups = null };
        await using (var app = await installation.StartAsync())
        {
            Assert.AreEqual(0, EngineOf(app).Read().Get(Core.RootId).Get(Work.Number));
            Assert.AreEqual(1, Texts(installation, LogLevel.Warning, $"The layout of the database {installation.Database} is upgraded without a backup"));
            await app.StopAsync();
        }
        await using (var app = await installation.StartAsync())
            await app.StopAsync();
        Assert.AreEqual(1, Texts(installation, LogLevel.Warning, "The layout of the database"), "only when it is upgraded");
    }
}
