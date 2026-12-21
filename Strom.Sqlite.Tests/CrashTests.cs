using System.Diagnostics;
using System.Security.Cryptography;
using static Strom.Tests.Committer;
using static Strom.Tests.Folder;

namespace Strom.Tests;

/// <summary>P3 and P4: after any crash, a commit whose answer arrived is there, complete and with its record; one whose caller was told that it had not happened is not, unless the disk had it.</summary>
[TestClass]
public sealed class CrashTests
{
    [TestMethod]
    public async Task A_server_killed_at_random_moments_keeps_every_commit_whose_answer_came_back_whole_and_with_its_record()
    {
        // four files at a time, so that the hundreds of kills take less time
        var whileCommitting = await Task.WhenAll(Enumerable.Range(1, 4).Select(seed => KillAgainAndAgainAsync(seed, runs: 50)));
        Assert.IsGreaterThan(100, whileCommitting.Sum(), "most kills happen while the server commits, the others while it starts");
    }

    /// <returns>How many times it was killed after it had committed.</returns>
    private static async Task<int> KillAgainAndAgainAsync(int seed, int runs)
    {
        using var folder = new Folder();
        var (path, key, random) = (folder.File("strom.db"), RandomNumberGenerator.GetBytes(32), new Random(seed));
        var (kept, count, whileCommitting) = (0L, 0, 0);   // the number of the last commit stored, and the count it wrote
        for (var run = 0; run < runs; run++)
        {
            var (answered, answeredCount, numbers) = (kept, count, new List<long>());
            var (lines, _) = await RunAndKillAsync(["commit", path, Convert.ToHexString(key)], onceStarted: random.Next(4) > 0, TimeSpan.FromMilliseconds(random.Next(400)));
            foreach (var words in lines.Select(l => l.TrimEnd(';').Split(' ')))
            {
                if (words[0] == "started")
                {
                    Assert.IsGreaterThanOrEqualTo(kept, long.Parse(words[1]));   // numbers continue from the last one stored
                    Assert.AreEqual(count, int.Parse(words[2]));
                }
                else if (words[0] == "kept")
                {
                    Assert.IsGreaterThan(answered, long.Parse(words[1]));
                    (answered, answeredCount) = (long.Parse(words[1]), int.Parse(words[2]));
                    numbers.Add(answered);
                }
            }
            whileCommitting += numbers.Count > 0 ? 1 : 0;

            await using (var store = await SqliteStore.OpenAsync(path, [key]))
            {
                List<Fact> facts = [];
                kept = await store.LoadAsync(facts.Add, CancellationToken.None);
                Assert.IsGreaterThanOrEqualTo(answered, kept, "every commit whose answer arrived is there");
                var counts = Counters.Select(id => facts.SingleOrDefault(f => f.Node == id && f.Property == Count.Name)?.Json).Distinct().ToList();
                Assert.HasCount(1, counts, "a commit is there as a whole");
                count = counts[0] is { } json ? int.Parse(json) : 0;
                Assert.IsTrue(count == answeredCount || count == answeredCount + 1, "and so is at most one whose answer did not arrive");
                if (count > 0)
                    Assert.AreEqual($"\"secret {count}\"", facts.Single(f => f.Node == Counters[0] && f.Property == Hidden.Name).Json);
            }
            using var db = Open(path);
            Assert.AreEqual(kept, Scalar(db, "SELECT ifnull(max(Number), 0) FROM Commits"), "the last commit stored has its record");
            foreach (var number in numbers)
                Assert.AreEqual(6L, Scalar(db, $"SELECT count(*) FROM Changes WHERE Number = {number}"), "and so has each whose answer arrived");
            Assert.AreEqual(0L, Scalar(db, "SELECT count(*) FROM Changes WHERE After = '-1'"), "none that was refused is there");
        }
        return whileCommitting;
    }

    /// <summary>Runs a server and kills it some time later, counted from its launch or, however long it takes to start, from when it has started.</summary>
    /// <param name="arguments">Which server (<see cref="Program"/>).</param>
    /// <returns>The complete lines that the server wrote before it was killed, and when it was.</returns>
    public static async Task<(string[] Lines, DateTimeOffset Killed)> RunAndKillAsync(string[] arguments, bool onceStarted, TimeSpan after)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments.Prepend(typeof(Committer).Assembly.Location))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var (started, errors) = (process.StandardOutput.ReadLineAsync(), process.StandardError.ReadToEndAsync());   // its first line says that it has started
        var others = ReadOthersAsync();
        if (onceStarted)
            await started;
        await Task.Delay(after);
        if (process.HasExited)
            Assert.Fail($"The server stopped by itself: {await errors}");
        var killed = DateTimeOffset.UtcNow;
        process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
        return ([.. $"{await started}\n{await others}".Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.EndsWith(';'))], killed);

        async Task<string> ReadOthersAsync()
        {
            await started;
            return await process.StandardOutput.ReadToEndAsync();
        }
    }

    [TestMethod]
    public async Task A_commit_whose_disk_failed_is_there_after_the_start_only_if_the_disk_had_it_and_then_no_commit_after_it_was_kept()
    {
        using var folder = new Folder();
        var (path, keys, random) = (folder.File("strom.db"), new[] { RandomNumberGenerator.GetBytes(32) }, new Random(1));
        await using (var store = await SqliteStore.OpenAsync(path, keys))
            await (await new Server(store) { SignIn = TestServer.Quick }.Load(Committer.Module).StartAsync()).DoAsync(Create);

        // the disk fails before a step of the transaction, including its end, or after the end: while a transaction ends, the disk may have it or not
        int[] failures = [0, 0, 0];   // it did not fail, the disk did not have it, the disk had it
        var overtaken = 0;            // how often a commit that stores nothing took the number of one that the disk had
        for (var (round, count) = (0, 0); round < 150; round++, count++)
        {
            var (number, hadIt) = (0L, (bool?)null);
            await using (var store = await SqliteStore.OpenAsync(path, keys))
            {
                var engine = await new Server(store) { SignIn = TestServer.Quick }.Load(Committer.Module).StartAsync();
                number = engine.Sequence + 1;
                var (afterTheEnd, steps, failAt) = (random.Next(3) == 0, 0, random.Next(1, 30));
                store.Disk = ended =>
                {
                    if (ended ? afterTheEnd : !afterTheEnd && ++steps == failAt)
                    {
                        hadIt = ended;
                        throw new IOException("The disk failed.");
                    }
                };
                try
                {
                    await engine.DoAsync(s => Set(s, count + 1, count + 1, "first"));
                }
                catch (IOException)
                {
                }
                store.Disk = null;
                failures[hadIt switch { null => 0, false => 1, true => 2 }]++;
                if (hadIt is null)
                    continue;   // it did not fail

                Assert.AreEqual(count, engine.Read().Get(Counters[0]).Get(Count), "for everyone, the commit has not happened");
                var storingNothing = random.Next(3);
                for (var i = 0; i < storingNothing; i++)   // such commits have numbers too, and the store is not told of them
                    await engine.DoAsync(s => s.Send(Counters[0], Ticked));
                if (hadIt == true)
                {
                    overtaken += storingNothing > 0 ? 1 : 0;
                    for (var i = 0; i < 2; i++)
                        await Assert.ThrowsExactlyAsync<RestartNeededException>(() => engine.DoAsync(s => Set(s, count + 1, count + 1, "next")), "the next commit is refused, whatever its number, and so is every one after it");
                }
                else
                {
                    number += storingNothing;
                    Assert.AreEqual(number, await engine.DoAsync(s => Set(s, count + 1, count + 1, "next")), "it is stored as if nothing had happened");
                }
            }

            await using (var store = await SqliteStore.OpenAsync(path, keys))
            {
                var engine = await new Server(store) { SignIn = TestServer.Quick }.Load(Committer.Module).StartAsync();
                Assert.AreEqual(number, engine.Sequence);
                Assert.AreEqual($"{(hadIt == true ? "first" : "next")} {count + 1}", engine.Read().Get(Counters[0]).Get(Hidden)!.Value);
                Assert.AreEqual(count + 1, engine.Read().Get(Counters[^1]).Get(Count));
            }
            using var db = Open(path);
            Assert.AreEqual(number, Scalar(db, "SELECT max(Number) FROM Commits"), "with its record");
        }
        Assert.IsTrue(failures.All(n => n > 20) && overtaken > 10, $"{string.Join(", ", failures)}, {overtaken}");
    }

    [TestMethod]
    public async Task A_store_that_is_closed_finishes_the_commit_that_it_is_storing_and_refuses_every_later_one()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { RandomNumberGenerator.GetBytes(32) });
        for (var (round, count) = (0, 0); round < 20; round++)
        {
            var store = await SqliteStore.OpenAsync(path, keys);
            var engine = await new Server(store) { SignIn = TestServer.Quick }.Load(Committer.Module).StartAsync();
            if (round == 0)
                await engine.DoAsync(Create);
            using var storing = new ManualResetEventSlim();
            var steps = 0;
            store.Disk = _ =>
            {
                if (++steps < 3)
                    return;
                storing.Set();
                Thread.Sleep(1);   // so that the store is closed in the middle of the commit
            };
            var committing = Task.Run(() => engine.DoAsync(s => Set(s, count + 1, count + 1, "last")));
            storing.Wait();
            await Task.WhenAll(Task.Run(async () => await store.DisposeAsync()), Task.Run(async () => await store.DisposeAsync()));   // closing it twice does nothing more
            var number = await committing;
            count++;
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => engine.DoAsync(s => Set(s, count + 1, count + 1, "later")));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => store.BackupAsync(folder.File("backup.db")));

            using var db = Open(path);
            Assert.AreEqual(number, Scalar(db, "SELECT max(Number) FROM Commits"), "exactly the commits whose callers were told so");
            Assert.AreEqual(6L, Scalar(db, $"SELECT count(*) FROM Changes WHERE Number = {number}"), "each of them whole");
        }
    }
}
