using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Everything the core holds is a fact (F1 to F4).</summary>
[TestClass]
public sealed class FactTests
{
    [TestMethod]
    public async Task Writing_the_value_that_is_there_changes_nothing_so_no_commit_fails_and_no_one_is_told()
    {
        var t = await StartAsync();
        var boss = t.Follow("boss");
        boss.Next();
        var edit = t.Begin();
        edit.Set(Id("ra"), Username, edit.Get(Id("ra")).Get(Host));
        var sequence = t.Engine.Sequence;
        await t.Do(null, s => { s.Set(Id("ra"), Host, "10.0.0.A"); s.Put(Id("technician"), Core.Permissions, Management.Name, true); });
        Assert.AreEqual(sequence, t.Engine.Sequence);
        Assert.IsNull(boss.Next());
        await edit.CommitAsync();
    }

    [TestMethod]
    public async Task Initial_values_are_written_once_so_a_new_default_changes_no_node_and_what_was_cleared_stays_cleared()
    {
        var size = new Property<int>("S.Size") { Initial = 1 };
        static NodeType Thing(params Property[] properties) => new("S.Thing") { Under = () => [Core.Ambit], Manage = Management, Properties = properties };
        static Action<Server> With(NodeType type) => s => { LoadInto(s); s.Load(new Module("S") { Types = [type] }); };

        var v1 = Thing(size);
        var one = await StartAsync(s => s.Load(new Module("S") { Types = [v1] }));
        await one.Do(null, s => { s.Create(v1, Id("A"), id: Id("t1")); s.Create(v1, Id("A"), id: Id("t2")); s.Clear(Id("t2"), size); });
        var color = new Property<string>("S.Color") { InitialFrom = n => $"color {n.Get(size)}" };
        var v2 = Thing(size with { Initial = 2 }, color);
        var two = await one.RestartAsync(With(v2));
        Assert.AreEqual(1, Read(two, "t1", size));
        Assert.IsFalse(two.Read().Get(Id("t2")).Has(size));
        Assert.AreEqual("color 1", Read(two, "t1", color));
        Assert.AreEqual("color 0", Read(two, "t2", color));
        await two.Do(null, s => s.Create(v2, Id("A"), id: Id("t3")));
        Assert.AreEqual(2, Read(two, "t3", size));

        // back to the older version, which adds a node, and forward again
        var back = await two.RestartAsync(With(v1));
        await back.Do(null, s => s.Create(v1, Id("A"), id: Id("t4")));
        var forward = await back.RestartAsync(With(Thing(size, color with { Initial = "late" })));
        Assert.AreEqual("late", Read(forward, "t4", color));
        Assert.AreEqual("color 1", Read(forward, "t1", color));

        static T? Read<T>(TestServer t, string node, Property<T> property) => t.Read().Get(Id(node)).Get(property);
    }

    [TestMethod]
    public async Task A_renamed_property_starts_with_what_the_old_one_held_and_an_older_server_still_has_the_old_one()
    {
        var seconds = new Property<int>("T.Seconds");
        var timeout = new Property<TimeSpan>("T.Timeout") { InitialFrom = n => TimeSpan.FromSeconds(n.Old<int?>("T.Seconds") ?? 10) };
        var (v1, v2) = (Thing(seconds), Thing(timeout));
        var old = await StartAsync(s => s.Load(new Module("T") { Types = [v1] }));
        await old.Do(null, s => { s.Create(v1, Core.RootId, v => v.Set(seconds, 5), Id("t")); s.Create(v1, Core.RootId, id: Id("u")); });
        var t = await old.RestartAsync(With(v2));
        Assert.AreEqual(TimeSpan.FromSeconds(5), t.Read().Get(Id("t")).Get(timeout));
        Assert.AreEqual(TimeSpan.FromSeconds(10), t.Read().Get(Id("u")).Get(timeout));
        Assert.AreEqual(5, t.Read().Get(Id("t")).Old<int>("T.Seconds"));
        Assert.AreEqual(0, t.Read("boss").Find(Id("t"))?.Old<int>("T.Seconds") ?? 0);   // only the server reads what no declaration covers
        Assert.AreEqual(5, (await t.RestartAsync(With(v1))).Read().Get(Id("t")).Get(seconds));

        static NodeType Thing(Property property) => new("T.T") { Under = () => [Core.Root], Manage = Core.ManageAmbits, Properties = [property] };
        static Action<Server> With(NodeType type) => s => { LoadInto(s); s.Load(new Module("T") { Types = [type] }); };
    }

    [TestMethod]
    public async Task An_initial_value_is_computed_from_what_the_creator_sees_and_at_the_start_from_everything()
    {
        var (p, q) = (new Permission("X.P"), new Permission("X.Q"));
        var hidden = new NodeType("X.Hidden") { Under = () => [Core.Ambit], Manage = q };
        var siblings = new Property<int>("X.Siblings") { InitialFrom = n => n.Parent!.Children.Count(c => c.Type.Name == hidden.Name) };
        var type = new NodeType("X.T") { Under = () => [Core.Ambit], Manage = p, Properties = [siblings] };
        var later = new NodeType("X.T") { Under = () => [Core.Ambit], Manage = p };
        static Action<Server> With(Permission[] permissions, params NodeType[] types) => s => s.Load(new Module("X") { Permissions = permissions, Types = types });

        var t = await StartAsync(With([p, q], type, hidden));
        await t.Do(null, s => { s.Create(hidden, Id("A"), id: Id("h1")); s.Create(hidden, Id("A"), id: Id("h2")); AddAccount(s, "A", "xs", "xena", ["A"], p.Name); });
        await t.Do("xena", s => s.Create(type, Id("A"), id: Id("t1")));
        await t.Do(null, s => s.Create(type, Id("A"), id: Id("t2")));
        Assert.AreEqual(0, t.Read().Get(Id("t1")).Get(siblings));
        Assert.AreEqual(2, t.Read().Get(Id("t2")).Get(siblings));

        // also for what is not there, because it may be there again
        var old = await StartAsync(With([p, q], later, hidden));
        await old.Do(null, s => { s.Create(hidden, Id("A"), id: Id("h1")); s.Create(later, Id("A"), id: Id("t1")); });
        var elsewhere = new NodeType("X.T") { Under = () => [Core.Root], Manage = p, Properties = [siblings] };
        var started = await old.RestartAsync(s => { LoadInto(s); With([p, q], elsewhere, hidden)(s); });
        Assert.IsFalse(started.Exists("t1"));
        await started.Do(null, s => s.Create(hidden, Id("A"), id: Id("h2")));
        var again = await started.RestartAsync(s => { LoadInto(s); With([p, q], type, hidden)(s); });
        Assert.AreEqual(1, again.Read().Get(Id("t1")).Get(siblings));   // from the start when it was not there
    }

    [TestMethod]
    public async Task An_initial_value_needs_no_permission_and_what_the_creator_writes_over_it_does()
    {
        var t = await StartAsync();
        await t.Do("tom", s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h2"), Id("r2")));   // Recording, which only the server writes, has one
        Assert.IsFalse(t.Read().Get(Id("r2")).Get(Recording));
        await t.Fails(Why.Forbidden, "tom", s => { s.Create(Recorder, Id("A"), v => v.Set(Host, "h3"), Id("r3")); s.Set(Id("r3"), Recording, true); });
        await t.Fails(Why.Forbidden, "tom", s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h3").Set(Recording, false)));
        Assert.AreEqual("Recorder 2", t.Read().Get(Id("r2")).Get(Core.Name));
    }

    [TestMethod]
    public async Task What_is_Memory_is_gone_after_a_restart_and_what_is_kept_is_there()
    {
        var t = await StartAsync();
        await t.Do(null, s => { s.Set(Id("ra"), State, RecorderState.Online); s.Set(Id("ra"), Recording, true); s.Set(Id("ra"), Port, 9000); });
        Assert.IsFalse(t.Store.Facts.Any(f => f.Property is "Cctv.State" or "Cctv.Recording"));
        var again = await t.RestartAsync();
        var ra = again.Read().Get(Id("ra"));
        Assert.AreEqual(RecorderState.Unknown, ra.Get(State));
        Assert.IsFalse(ra.Get(Recording));
        Assert.AreEqual(9000, ra.Get(Port));
        Assert.AreEqual("a2 a1", Names(again.Read().Get(Id("ga")).Get(Channels)));
        Assert.AreEqual(t.Engine.Sequence + 1, again.Engine.Sequence);   // the initial values of what is in memory
        Assert.IsFalse(again.Store.Facts.Any(f => f.Property is "Cctv.State" or "Cctv.Recording"));
    }

    [TestMethod]
    public async Task What_a_new_version_says_is_Memory_is_taken_out_of_the_store_at_the_start()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Set(Id("ra"), Port, 9000));
        var module = new Module("Cctv")
        {
            Permissions = Cctv.Module.Permissions,
            Types = Cctv.Module.Types,
            Extensions = [new Extension(Core.Ambit) { Read = DeviceInfo, Manage = Management, Properties = [Retention with { Memory = true }] }],
        };
        await t.Do(null, s => s.Set(Id("A"), Retention, 90));
        var memory = await t.RestartAsync(s => LoadInto(s, module));
        Assert.AreEqual(30, memory.Read().Get(Id("A")).Get(Retention));
        Assert.IsFalse(memory.Store.Facts.Any(f => f.Property == Retention.Name));
        Assert.AreEqual(30, (await memory.RestartAsync(s => LoadInto(s))).Read().Get(Id("A")).Get(Retention));
    }

    [TestMethod]
    public async Task A_restart_keeps_the_numbers_of_commits_going_up_also_after_commits_that_only_took_something_out()
    {
        var t = await StartAsync();
        var deleted = await t.Do(null, s => s.Delete(Id("rb")));   // removes facts, and writes none
        var again = await t.RestartAsync();
        Assert.IsGreaterThanOrEqualTo(deleted, again.Engine.Sequence);
        Assert.IsGreaterThan(deleted, await again.Do(null, s => s.Set(Id("ra"), Port, 1)));
    }

    [TestMethod]
    public async Task A_commit_that_the_store_cannot_keep_has_not_happened()
    {
        var t = await StartAsync();
        var follower = t.Follow("boss");
        follower.Next();
        t.Store.Saving = _ => throw new IOException("the disk is full");
        await Assert.ThrowsExactlyAsync<IOException>(() => t.Do(null, s => s.Set(Id("ra"), Port, 1)));
        Assert.AreEqual(8000, t.Read().Get(Id("ra")).Get(Port));
        Assert.IsNull(follower.Next());

        t.Store.Saving = null;
        await t.Do(null, s => s.Set(Id("ra"), Port, 2));
        Assert.AreEqual(2, (await t.RestartAsync()).Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task What_is_kept_is_on_disk_before_anyone_sees_it()
    {
        var t = await StartAsync();
        var saving = new TaskCompletionSource();
        var saved = new TaskCompletionSource();
        t.Store.Saving = async _ => { saved.SetResult(); await saving.Task; };
        var commit = t.Do(null, s => s.Set(Id("ra"), Port, 1));
        await saved.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(8000, t.Read().Get(Id("ra")).Get(Port));
        saving.SetResult();
        await commit;
        Assert.AreEqual(1, t.Read().Get(Id("ra")).Get(Port));
    }

    [TestMethod]
    public async Task Secrets_records_and_arrays_are_not_kept_where_nodes_are_looked_up_by_value()
    {
        var (tag, list) = (new Property<Tag>("X.Tag"), new Property<System.Collections.Immutable.ImmutableArray<int>>("X.List"));
        var type = new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, tag, list] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [type] }));
        await t.Do(null, s => s.Create(type, Id("A"), v => v.Set(Core.Name, "x").Set(tag, new Tag("t")).Set(list, System.Collections.Immutable.ImmutableArray.Create(1, 2)), Id("x")));
        var world = t.Read().World;
        foreach (var (node, property) in new[] { ("x", tag.Name), ("x", list.Name), ("ra", Password.Name) })
            Assert.AreEqual(0, world.Having(property, world.Find(Id(node))![property]!.Json!).Count, property);
        Assert.AreEqual(1, world.Having(Core.Name.Name, "\"x\"").Count);
    }

    [TestMethod]
    public async Task A_server_without_a_store_starts_with_the_root_only()
    {
        var engine = await new Server().StartAsync();
        Assert.AreEqual("Root", engine.Read().Get(Core.RootId).Get(Core.Name));
        Assert.HasCount(1, engine.Read().OfType(Core.Root));
        Assert.AreEqual("Nodi.HasAdministrator", engine.Broken().Single().Problem.Name);
    }
}
