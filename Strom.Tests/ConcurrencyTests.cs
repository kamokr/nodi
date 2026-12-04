using static Strom.Tests.Cctv;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Threads, and what waits: the disk, followers, and clients for their copies.</summary>
[TestClass]
public sealed class ConcurrencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task Increments_on_eight_threads_at_once_lose_none()
    {
        var t = await StartAsync();
        var conflicts = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                while (await Commit(t.Engine, null, s => s.Set(Id("ra"), Port, s.Get(Id("ra")).Get(Port) + 1)) is { } refused)
                {
                    Assert.AreEqual(Why.Conflict, refused.Why);
                    Interlocked.Increment(ref conflicts);
                }
            }
        })));
        Assert.AreEqual(8800, t.Read().Get(Id("ra")).Get(Port));
        TestContext.WriteLine($"{conflicts} conflicts");
    }

    [TestMethod]
    public async Task Readers_on_other_threads_see_each_commit_whole_or_not_at_all()
    {
        var t = await StartAsync();
        var writing = Task.Run(async () =>
        {
            for (var i = 1; i <= 300; i++)
                await t.Do(null, s => { s.Set(Id("ra"), Port, i); s.Set(Id("rb"), Port, i); });
        });
        var reads = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var reads = 0;
            do
            {
                var view = t.Read("tom");
                Assert.AreEqual(view.Get(Id("ra")).Get(Port), view.Get(Id("rb")).Get(Port));
                reads++;
            }
            while (!writing.IsCompleted);
            return reads;
        })));
        await writing;
        TestContext.WriteLine($"{reads.Sum()} reads");
    }

    [TestMethod]
    public async Task Followers_that_wait_on_other_threads_have_the_view_once_the_writers_stop()
    {
        var t = await StartAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var followers = new[] { "boss", "olga", "gus", "tom", null }
            .Select(name => name is null ? (Uuid?)null : Id(name))
            .Select(account => (Account: account, Follower: t.Engine.Follow(account, new Following(Core.RootId)), Copy: new Copy(t.Engine.Schema)))
            .ToList();
        var reading = followers.Select(f => Task.Run(async () =>
        {
            await foreach (var change in f.Follower.ReadAllAsync(stop.Token))
            {
                lock (f.Copy)
                    f.Copy.Apply(change);
            }
        })).ToList();

        var accepted = await Task.WhenAll(Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            var (random, accepted) = (new Random(w), 0);
            for (var i = 0; i < 150; i++)
            {
                var (channel, value) = (Id($"w{w}c{random.Next(20)}"), $"{w}.{i}");
                accepted += await Try(t.Engine, null, s =>
                {
                    switch (random.Next(4))
                    {
                        case 0: s.Create(Channel, Id(random.Next(2) == 0 ? "ra" : "rb"), v => v.Set(Core.Name, value), channel); break;
                        case 1: s.Set(channel, Core.Name, value); break;
                        case 2: s.Put(Id("ga"), Channels, channel); break;
                        default: s.Delete(channel); break;
                    }
                }) ? 1 : 0;
            }
            return accepted;
        })));
        var last = await t.Do(null, s => s.Set(Core.RootId, Core.Name, "the end"));   // which all of them see

        foreach (var (account, follower, copy) in followers)
        {
            while (SequenceOf(copy) < last)
                await Task.Delay(5, stop.Token);
            lock (copy)
            {
                var (mine, fresh) = (Facts(copy), Fresh(t.Engine, account, follower.What));
                Assert.IsTrue(mine.SetEquals(fresh), $"the copy of {Who(account)} is not the view. {Difference(mine, fresh)}");
            }
        }
        stop.Cancel();
        foreach (var task in reading)
            await Assert.ThrowsAsync<OperationCanceledException>(() => task);
        TestContext.WriteLine($"{accepted.Sum()} commits accepted");
    }

    private static long SequenceOf(Copy copy)
    {
        lock (copy)
            return copy.Sequence;
    }

    [TestMethod]
    public async Task A_commit_that_waits_for_the_disk_holds_up_the_ones_after_it_which_are_kept_in_their_order()
    {
        var t = await StartAsync();
        var (gate, waiting, first) = (new TaskCompletionSource(), new TaskCompletionSource(), 1);
        List<long> saved = [];
        t.Store.Saving = async commit =>
        {
            lock (saved)
                saved.Add(commit.Number);
            if (Interlocked.Exchange(ref first, 0) == 1)
            {
                waiting.SetResult();
                await gate.Task;
            }
        };
        var one = Task.Run(() => t.Do(null, s => s.Set(Id("ra"), Port, 1)));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var others = Enumerable.Range(2, 5).Select(port => Task.Run(() => t.Do(null, s => s.Set(Id("rb"), Port, port)))).ToList();
        await Task.Delay(100);
        Assert.IsFalse(others.Any(o => o.IsCompleted));
        Assert.AreEqual(8000, t.Read().Get(Id("ra")).Get(Port));

        gate.SetResult();
        var numbers = await Task.WhenAll(others.Prepend(one));
        CollectionAssert.AreEqual(numbers.Order().ToList(), saved);
        Assert.AreEqual(numbers.Max(), t.Engine.Sequence);
        Assert.AreEqual(1, t.Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task A_client_waits_for_its_copy_to_reach_the_commit_of_an_answer_and_then_has_what_the_action_wrote()
    {
        var t = await StartAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var (follower, copy) = (t.Follow("tom"), new Copy(t.Engine.Schema));
        var reading = Task.Run(async () =>
        {
            await foreach (var change in follower.ReadAllAsync(stop.Token))
            {
                lock (copy)
                    copy.Apply(change);
            }
        });

        var answer = await t.Invoke("tom", "ra", Identify);
        Assert.AreEqual(t.Engine.Sequence, answer.Sequence);
        while (SequenceOf(copy) < answer.Sequence)
            await Task.Delay(5, stop.Token);
        lock (copy)
            Assert.AreEqual("of 10.0.0.A", copy.Read().Get(Id("ra")).Get(Firmware));

        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        var nothing = await t.Invoke("tom", "ra", GetDeviceInfo);   // writes nothing: the answer has the last commit
        Assert.AreEqual(t.Engine.Sequence, nothing.Sequence);
        while (SequenceOf(copy) < nothing.Sequence)
            await Task.Delay(5, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => reading);
    }
}
