using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>What the store is told with a commit, for the audit log: who made it, when, by which action, what was before, and which facts are secrets.</summary>
[TestClass]
public sealed class StoreTests
{
    [TestMethod]
    public async Task The_store_is_told_who_made_a_commit_when_by_which_action_and_what_was_before()
    {
        var t = await StartAsync();
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        t.Time.Now = new DateTimeOffset(2026, 12, 6, 9, 30, 0, TimeSpan.Zero);

        // a write for an account
        var number = await t.Do("ada", s => s.Set(Id("ra"), Port, 8001));
        var commit = saved[^1];
        Assert.AreEqual(number, commit.Number);
        Assert.AreEqual(t.Time.Now, commit.Time);
        Assert.AreEqual(Id("ada"), commit.Account);
        Assert.IsFalse(commit.AsServer);
        Assert.IsNull(commit.Action);
        Assert.AreEqual("ra Cctv.Port = 8001", Show(commit.Written));
        Assert.AreEqual("ra Cctv.Port = 8000", Show(commit.Before));
        Assert.IsEmpty(commit.Secrets);

        // an action that acts as the server, and renews its scope on the way
        number = (await t.Invoke("ada", "ra", Identify)).Sequence;
        commit = saved[^1];
        Assert.AreEqual(number, commit.Number);
        Assert.AreEqual(Id("ada"), commit.Account);
        Assert.IsTrue(commit.AsServer);
        Assert.AreEqual(new ActionCall(Identify.Name, Id("ra")), commit.Action);
        Assert.AreEqual("ra Cctv.Firmware = \"of 10.0.0.A\"", Show(commit.Written));
        Assert.IsEmpty(commit.Before);   // there was none

        // secrets, written and cleared: the store learns which they are, also when only what was before is one, and is never told that
        await t.Do("ada", s => s.Set(Id("ra"), Password, new Secret("new")));
        Assert.AreEqual("ra Cctv.Password = \"new\"", Show(saved[^1].Written));
        Assert.IsEmpty(saved[^1].Before);
        CollectionAssert.AreEquivalent(new[] { Password.Name }, saved[^1].Secrets.ToList());
        await t.Do("tom", s => s.Clear(Id("rb"), Password));
        Assert.AreEqual("rb Cctv.Password = nothing", Show(saved[^1].Written));
        Assert.IsEmpty(saved[^1].Before);
        CollectionAssert.AreEquivalent(new[] { Password.Name }, saved[^1].Secrets.ToList());

        // an element taken out, and a delete, which is one fact
        await t.Do("ada", s => s.Remove(Id("ga"), Channels, Id("a1")));
        Assert.AreEqual("ga Cctv.Channels[a1] = nothing", Show(saved[^1].TakenOut));
        Assert.HasCount(1, saved[^1].Before);
        Assert.AreEqual(Id("a1").ToString(), saved[^1].Before[0].Key);
        await t.Do("tom", s => s.Delete(Id("b1")));
        Assert.AreEqual($"b1 Strom.Deleted = \"2026-12-06T09:30:00+00:00\"", Show(saved[^1].Written));
        Assert.IsEmpty(saved[^1].Before);

        // the server itself
        await t.Do(null, s => s.Set(Id("ra"), Port, 8002));
        commit = saved[^1];
        Assert.IsNull(commit.Account);
        Assert.IsFalse(commit.AsServer);
        Assert.IsNull(commit.Action);
        Assert.AreEqual("ra Cctv.Port = 8001", Show(commit.Before));
    }

    [TestMethod]
    public async Task A_commit_that_keeps_nothing_is_not_given_to_the_store()
    {
        var t = await StartAsync();
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        var before = t.Engine.Sequence;
        await t.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));        // Memory
        await t.Do(null, s => s.Send(Id("a1"), Motion, v => v.Set(At, t.Time.Now)));   // a signal
        Assert.AreEqual(before + 2, t.Engine.Sequence);
        await t.Invoke("ada", "a1", Move);                                            // writes nothing, and is not committed
        Assert.AreEqual(before + 2, t.Engine.Sequence);
        Assert.IsEmpty(saved);
    }

    [TestMethod]
    public async Task What_the_cleanup_takes_out_is_told_with_what_it_held_and_for_the_server()
    {
        var t = await StartAsync();
        await t.Do("tom", s => s.Delete(Id("rb")));
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        t.Time.Now += TimeSpan.FromDays(31);
        Assert.AreEqual(3, await t.Engine.CleanUpAsync());   // rb and its channels
        var commit = saved.Single();
        Assert.IsNull(commit.Account);
        Assert.IsNull(commit.Action);
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("rb") && f.Property == Host.Name));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("rb") && f.Property == Host.Name && f.Json == "\"10.0.0.B\""));
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("rb") && f.Property == Password.Name));
        Assert.IsFalse(commit.Before.Any(f => f.Property == Password.Name));
        CollectionAssert.AreEquivalent(new[] { Password.Name }, commit.Secrets.ToList());
    }

    [TestMethod]
    public async Task What_a_module_that_is_not_loaded_held_is_not_told_as_it_may_be_a_secret()
    {
        var t = await (await StartAsync()).RestartAsync(_ => { });
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        await t.Engine.ForgetAsync("Cctv");
        var commit = saved.Single();
        Assert.IsNull(commit.Account);
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("ra") && f.Property == Password.Name));
        Assert.IsFalse(commit.Before.Any(f => f.Property.StartsWith("Cctv.", StringComparison.Ordinal)), "no one can tell which of these are secrets");
        Assert.IsEmpty(commit.Secrets);
        // what the kernel and loaded modules declare is told: which nodes went, their names, and what named them
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("ra") && f.Property == "Strom.Type" && f.Json == "\"Cctv.Recorder\""));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("ra") && f.Property == Core.Name.Name));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("guard") && f.Property == Core.Nodes.Name && f.Key == Id("a1").ToString()));
    }

    /// <summary>Each fact as "node property[key] = JSON", in order.</summary>
    private static string Show(IEnumerable<Fact> facts) => string.Join(", ", facts
        .Select(f => $"{NameOf(f.Node)} {f.Property}{(f.Key is null ? "" : $"[{(Uuid.TryParse(f.Key, out var id) ? NameOf(id) : f.Key)}]")} = {f.Json ?? "nothing"}")
        .Order(StringComparer.Ordinal));
}
