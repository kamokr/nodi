using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What the store is told with a commit, for the audit log: for whom it was made, when, by which action, what the cells held before, and which facts are secrets.</summary>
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

        // an action that acts as the server, and renews its scope along the way
        number = (await t.Invoke("ada", "ra", Identify)).Sequence;
        commit = saved[^1];
        Assert.AreEqual(number, commit.Number);
        Assert.AreEqual(Id("ada"), commit.Account);
        Assert.IsTrue(commit.AsServer);
        Assert.AreEqual(new ActionCall(Identify.Name, Id("ra")), commit.Action);
        Assert.AreEqual("ra Cctv.Firmware = \"of 10.0.0.A\"", Show(commit.Written));
        Assert.IsEmpty(commit.Before);   // there was none

        // secrets, written and cleared: the store learns which properties hold them, also when only the earlier value was one, and is never told that value
        await t.Do("ada", s => s.Set(Id("ra"), Password, new Secret("new")));
        Assert.AreEqual("ra Cctv.Password = \"new\"", Show(saved[^1].Written));
        Assert.IsEmpty(saved[^1].Before);
        CollectionAssert.AreEquivalent(new[] { Password.Name }, saved[^1].Secrets.ToList());
        await t.Do("tom", s => s.Clear(Id("rb"), Password));
        Assert.AreEqual("rb Cctv.Password = nothing", Show(saved[^1].Written));
        Assert.IsEmpty(saved[^1].Before);
        CollectionAssert.AreEquivalent(new[] { Password.Name }, saved[^1].Secrets.ToList());

        // an element removed, and a delete, which removes every cell of the node
        await t.Do("ada", s => s.Remove(Id("ga"), Channels, Id("a1")));
        Assert.AreEqual("ga Cctv.Channels[a1] = nothing", Show(saved[^1].TakenOut));
        Assert.HasCount(1, saved[^1].Before);
        Assert.AreEqual(Id("a1").ToString(), saved[^1].Before[0].Key);
        await t.Do("tom", s => s.Delete(Id("b1")));
        Assert.IsEmpty(saved[^1].Written);
        Assert.AreEqual("b1 Nodi.Name = nothing, b1 Nodi.Parent = nothing, b1 Nodi.Type = nothing", Show(saved[^1].TakenOut));
        Assert.AreEqual($"b1 Nodi.Name = \"Channel 1\", b1 Nodi.Parent = \"{Id("rb")}\", b1 Nodi.Type = \"Cctv.Channel\"", Show(saved[^1].Before));

        // the server itself
        await t.Do(null, s => s.Set(Id("ra"), Port, 8002));
        commit = saved[^1];
        Assert.IsNull(commit.Account);
        Assert.IsFalse(commit.AsServer);
        Assert.IsNull(commit.Action);
        Assert.AreEqual("ra Cctv.Port = 8001", Show(commit.Before));
    }

    [TestMethod]
    public async Task The_store_is_told_which_record_belongs_to_a_commit_and_nothing_where_there_is_none()
    {
        var other = new NodeAction("X.Other", LiveView);
        TestServer t = null!;
        t = await StartAsync(s => s.Load(new Module("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = LiveView, Actions = [other] }] })
            .Handle(other, async c =>
            {
                await t.Engine.DoAsync(o => o.Set(Id("rb"), Port, 9000));   // a commit of the server's own, which the request did not make
                c.Renew();
                c.Scope.Put(c.Node.Id, Core.Tags, "k", new Tag("v"));
            }));
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        var ids = Enumerable.Range(0, 4).Select(_ => Uuid.NewRandom()).ToList();
        await t.Engine.DoAsync(s => s.Set(Id("ra"), Port, 8001), Id("ada"), request: ids[0]);
        await t.Engine.InvokeAsync(Id("ada"), Id("ra"), Identify, request: ids[1]);   // which acts as the server
        await t.Engine.InvokeAsync(Id("ada"), Id("a1"), "X.Other", null, request: ids[2]);
        await t.Engine.DoAsync(s => s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now)), request: ids[3]);   // stores nothing
        await t.Engine.DoAsync(s => s.Set(Id("ra"), Port, 8002), Id("ada"));
        CollectionAssert.AreEqual(new Uuid?[] { ids[0], ids[1], null, ids[2], null }, saved.Select(c => c.Request).ToList());
    }

    [TestMethod]
    public async Task The_store_is_told_which_facts_name_files_also_when_only_the_earlier_value_did()
    {
        var t = await Papers.StartAsync();
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        var file = await t.UploadAsync("tom", FilePlace.Of(Id("A"), Papers.FloorPlan));
        Assert.IsEmpty(saved, "an upload is no commit");
        await t.Do("tom", s => { s.Set(Id("A"), Papers.FloorPlan, file); s.Set(Id("ra"), Port, 1); });
        CollectionAssert.AreEqual(new[] { "Paper.FloorPlan" }, saved[^1].Files.ToList());
        await t.Do("tom", s => s.Put(Id("A"), Papers.Pictures, "k", file));
        CollectionAssert.AreEqual(new[] { "Paper.Pictures" }, saved[^1].Files.ToList());
        await t.Do("tom", s => { s.Clear(Id("A"), Papers.FloorPlan); s.Remove(Id("A"), Papers.Pictures, "k"); });
        CollectionAssert.AreEquivalent(new[] { "Paper.FloorPlan", "Paper.Pictures" }, saved[^1].Files.ToList());
        Assert.HasCount(2, saved[^1].Before);   // the audit log shows what was there
        await t.Do("tom", s => s.Set(Id("ra"), Port, 2));
        Assert.IsEmpty(saved[^1].Files);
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
        await t.Do(null, s => s.Send(Id("ra"), Restarted, v => v.Set(At, t.Time.Now)));   // a signal
        Assert.AreEqual(before + 2, t.Engine.Sequence);
        await t.Invoke("ada", "a1", Move);                                            // writes nothing, and is not committed
        Assert.AreEqual(before + 2, t.Engine.Sequence);
        Assert.IsEmpty(saved);
    }

    [TestMethod]
    public async Task What_a_delete_takes_out_is_told_with_what_it_held_but_for_secrets()
    {
        var t = await StartAsync();
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        await t.Do("tom", s => s.Delete(Id("rb")));
        var commit = saved.Single();
        Assert.AreEqual(Id("tom"), commit.Account);
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("rb") && f.Property == Host.Name));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("rb") && f.Property == Host.Name && f.Json == "\"10.0.0.B\""));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("b2") && f.Property == Core.Name.Name && f.Json == "\"Channel 2\""));   // what was deleted with it
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("rb") && f.Property == Password.Name));
        Assert.IsFalse(commit.Before.Any(f => f.Property == Password.Name));
        CollectionAssert.AreEquivalent(new[] { Password.Name }, commit.Secrets.ToList());
    }

    [TestMethod]
    public async Task What_a_delete_takes_out_of_a_module_that_is_not_loaded_is_gone_and_what_it_held_is_not_told()
    {
        var t = await (await StartAsync()).RestartAsync(_ => { });
        var saved = new List<StoredCommit>();
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        await t.Do(null, s => s.Delete(Id("A")));
        var commit = saved.Single();
        Assert.IsTrue(commit.TakenOut.Any(f => f.Node == Id("ra") && f.Property == Host.Name));
        Assert.IsFalse(commit.Before.Any(f => f.Property.StartsWith("Cctv.", StringComparison.Ordinal)), "no one can tell which of these are secrets");
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("ra") && f.Property == "Nodi.Type" && f.Json == "\"Cctv.Recorder\""));
        Assert.IsFalse(t.Store.Facts.Any(f => f.Node == Id("ra") || f.Node == Id("a1") || f.Node == Id("ga") || f.Key == Id("a1").ToString()));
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
        // what the kernel and loaded modules declare is told: which nodes were deleted, their names, and what referred to them
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("ra") && f.Property == "Nodi.Type" && f.Json == "\"Cctv.Recorder\""));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("ra") && f.Property == Core.Name.Name));
        Assert.IsTrue(commit.Before.Any(f => f.Node == Id("guard") && f.Property == Core.Nodes.Name && f.Key == Id("a1").ToString()));
    }

    /// <summary>Each fact as "node property[key] = JSON", in order.</summary>
    private static string Show(IEnumerable<Fact> facts) => string.Join(", ", facts
        .Select(f => $"{NameOf(f.Node)} {f.Property}{(f.Key is null ? "" : $"[{(Uuid.TryParse(f.Key, out var id) ? NameOf(id) : f.Key)}]")} = {f.Json ?? "nothing"}")
        .Order(StringComparer.Ordinal));
}
