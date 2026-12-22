using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Actions: who invokes them, with what, and what their handlers commit (C1 to C3).</summary>
[TestClass]
public sealed class ActionTests
{
    [TestMethod]
    public async Task The_permission_of_an_action_is_needed_on_every_node_its_arguments_name()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            AddRole(s, "north", "partly", ["ra"], Playback.Name, DeviceInfo.Name);
            s.Put(Id("gus"), Core.Roles, Id("partly"));
            s.Put(Id("guard"), Core.Nodes, Id("b1"));
        });
        Assert.AreEqual(2, (await t.Invoke("gus", "ra", Export, v => v.Put(Exported, Id("a1")).Put(Exported, Id("a2")))).Results.Get(Count));
        Assert.AreEqual("Nodi.Forbidden", (await Fails(Why.Forbidden, () => t.Invoke("gus", "ra", Export, v => v.Put(Exported, Id("b1"))))).Name);    // sees it, without Playback
        await Fails(Why.NotFound, () => t.Invoke("gus", "ra", Export, v => v.Put(Exported, Id("b2"))));
        Assert.AreEqual("Nodi.WrongTarget", (await Fails(Why.Invalid, () => t.Invoke("gus", "ra", Export, v => v.Put(Exported, Id("ra"))))).Name);
        Assert.AreEqual("Nodi.Required", (await Fails(Why.Invalid, () => t.Invoke("gus", "ra", Export))).Name);
        Assert.AreEqual("Nodi.NoProperty", (await Fails(Why.Invalid, () => t.Invoke("gus", "ra", Export, v => v.Put(Exported, Id("a1")).Set(Port, 1)))).Name);
    }

    [TestMethod]
    public async Task An_action_is_invoked_on_a_node_that_has_it_with_its_permission_and_when_its_conditions_hold()
    {
        var t = await StartAsync();
        Assert.AreEqual("Nodi.NoAction", (await Fails(Why.Invalid, () => t.Invoke("tom", "a1", Export))).Name);
        await Fails(Why.Forbidden, () => t.Invoke("olga", "ra", GetDeviceInfo));
        var notNow = await Fails(Why.NotNow, () => t.Invoke("tom", "ra", GetDeviceInfo));
        Assert.IsTrue(notNow is { Name: "Nodi.NotNow", Problems: [{ Property: "Cctv.State" }] }, notNow.Message);
        await t.Do(null, s => { s.Set(Id("ra"), State, RecorderState.Online); s.Set(Id("ra"), Firmware, "5.1"); });
        Assert.AreEqual("5.1", (await t.Invoke("tom", "ra", GetDeviceInfo)).Results.Get(Firmware));
    }

    [TestMethod]
    public async Task Conditions_are_checked_on_what_the_node_holds_whether_or_not_the_caller_may_read_it()
    {
        var level = new Property<int>("X.Level") { Read = Management };
        var ping = new NodeAction("X.Ping", LiveView) { When = [level.Is(1)] };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = Management, Properties = [level with { Initial = 0 }], Actions = [ping] }] })
            .Handle(ping, _ => Task.CompletedTask));
        await Fails(Why.NotNow, () => t.Invoke("olga", "a1", ping));
        await t.Do(null, s => s.Set(Id("a1"), level, 1));
        Assert.IsFalse(t.Read("olga").Get(Id("a1")).Has(level));
        await t.Invoke("olga", "a1", ping);
    }

    [TestMethod]
    public async Task What_a_handler_answers_is_declared_too_and_a_handler_that_answers_something_else_has_written_nothing()
    {
        var count = new Property<int>("X.Count") { Required = true, Max = 9 };
        var ask = new NodeAction("X.Ask", LiveView) { Results = [count], AsServer = true };
        Action<Values> answer = _ => { };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [ask] }] })
            .Handle(ask, c =>
            {
                c.Scope.Set(c.Node.Id, Core.Name, "asked");
                answer(c.Results);
                return Task.CompletedTask;
            }));
        foreach (var wrong in new Action<Values>[] { _ => { }, v => v.Set(count, 10), v => v.Set(count, 9).Set(Firmware, "5") })
        {
            answer = wrong;
            await Assert.ThrowsExactlyAsync<Failed>(() => t.Invoke("olga", "A", ask));
            Assert.AreEqual("Site A", t.Read().Get(Id("A")).Get(Core.Name));
        }
        Assert.HasCount(3, t.Faults);
        answer = v => v.Set(count, 9);
        Assert.AreEqual(9, (await t.Invoke("olga", "A", ask)).Results.Get(count));
        Assert.AreEqual("asked", t.Read().Get(Id("A")).Get(Core.Name));
    }

    [TestMethod]
    public async Task What_an_action_answers_goes_through_the_view_too()
    {
        var found = new Ref("X.Found");
        var all = new Refs("X.All");
        var find = new NodeAction("X.Find", LiveView) { AsServer = true, Results = [found, all, Password] };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [find] }] })
            .Handle(find, c =>
            {
                c.Results.Set(found, Id("b1")).Put(all, Id("b1")).Put(all, Id("a1")).Set(Password, c.Scope.Get(Id("rb")).Get(Password));
                return Task.CompletedTask;
            }));
        var (olga, boss) = ((await t.Invoke("olga", "A", find)).Results, (await t.Invoke("boss", "A", find)).Results);
        Assert.IsNull(olga.Get(found));
        Assert.AreEqual("a1", Names(olga.Get(all)));
        Assert.AreEqual(Secret.Withheld, olga.Get(Password));   // Read counts only on nodes
        Assert.AreEqual(Id("b1"), boss.Get(found));
        Assert.AreEqual("b1 a1", Names(boss.Get(all)));
        Assert.AreEqual(Secret.Withheld, boss.Get(Password));
        Assert.AreEqual("Nodi.NoAction", (await Fails(Why.Invalid, () => t.Invoke("olga", "a1", find))).Name);
    }

    [TestMethod]
    public async Task A_handler_serializes_its_arguments_with_the_initial_values_of_those_that_the_caller_left_out()
    {
        var from = new Property<string>("X.From") { InitialFrom = n => n.Get(Core.Name) };
        var days = new Property<int>("X.Days");
        var shown = new Refs("X.Shown") { To = () => [Channel] };
        var pin = new Property<Secret>("X.Pin");
        var ask = new NodeAction("X.Ask", LiveView) { Arguments = [from, days, shown, pin] };
        string? received = null;
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Recorder) { Read = LiveView, Manage = Management, Actions = [ask] }] })
            .Handle(ask, c =>
            {
                received = c.Arguments.ToJson();
                return Task.CompletedTask;
            }));
        await t.Invoke("boss", "ra", ask, v => v.Set(days, 3).Put(shown, Id("a2")).Put(shown, Id("a1")).Set(pin, new Secret("1234")));

        var back = Values.FromJson(received!, ask.Arguments);
        Assert.AreEqual(("Recorder 1", 3, "a2 a1", "1234"), (back.Get(from), back.Get(days), Names(back.Get(shown)), back.Get(pin)!.Value), received);
        Assert.HasCount(4, System.Text.Json.Nodes.JsonNode.Parse(received!)!.AsObject(), received);
    }

    [TestMethod]
    public async Task A_form_for_an_action_shows_the_initial_values_of_its_arguments_and_all_that_is_wrong_with_them()
    {
        var ran = 0;
        var from = new Property<string>("X.From") { InitialFrom = n => n.Get(Core.Name) };
        var days = new Property<int>("X.Days") { Required = true, Max = 9 };
        var shown = new Refs("X.Shown") { To = () => [Channel] };
        var ask = new NodeAction("X.Ask", LiveView) { Arguments = [from, days, shown] };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [.. new[] { Core.Ambit, Recorder }.Select(type => new Extension(type) { Read = LiveView, Manage = Management, Actions = [ask] })] })
            .Handle(ask, _ =>
            {
                ran++;
                return Task.CompletedTask;
            }));
        var form = t.Engine.FormOf(Id("olga"), Id("A"), ask);
        Assert.AreEqual("Site A", form.Arguments.Get(from));
        Assert.IsTrue(form.Problems is [{ Name: "Nodi.Required", Property: "X.Days" }], string.Join(" | ", form.Problems));
        Assert.AreEqual("Recorder 1", t.Engine.FormOf(Id("olga"), Id("ra"), ask).Arguments.Get(from));
        Assert.HasCount(2, t.Engine.FormOf(Id("olga"), Id("A"), ask, v => v.Set(days, 10).Put(shown, Id("b1"))).Problems);   // olga does not see b1
        Assert.IsEmpty(t.Engine.FormOf(Id("olga"), Id("A"), ask, v => v.Set(days, 9).Put(shown, Id("a1"))).Problems);
        Assert.AreEqual(0, ran);
        Assert.ThrowsExactly<Refused>(() => t.Engine.FormOf(Id("olga"), Id("B"), ask));
        await t.Do(null, s => AddAccount(s, "A", "mover", "mia", ["A"], Ptz.Name));
        Assert.AreEqual(Why.Forbidden, Assert.ThrowsExactly<Refused>(() => t.Engine.FormOf(Id("mia"), Id("A"), ask)).Why);
        await t.Invoke("olga", "ra", ask, v => v.Set(days, 9));
        Assert.AreEqual(1, ran);
    }

    [TestMethod]
    public async Task A_handler_that_waits_for_a_device_goes_on_with_the_world_as_it_is_then()
    {
        Func<Task>? device = null;
        var t = await StartEmptyAsync(s => LoadInto(s, device: () => device?.Invoke() ?? Task.CompletedTask));
        await t.Do(null, s => s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "A"), Id("A")));
        await t.Do(null, s => { s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("ra")); AddAccount(s, "A", "technician", "tom", ["A"], Management.Name); });
        device = () => t.Do(null, s => { s.Set(Id("ra"), State, RecorderState.Online); s.Set(Id("ra"), Username, "root"); });
        Assert.AreEqual("of 10.0.0.A", (await t.Invoke("tom", "ra", Identify)).Results.Get(Firmware));
        Assert.AreEqual("of 10.0.0.A", t.Read().Get(Id("ra")).Get(Firmware));
        device = () => t.Do(null, s => s.Set(Id("ra"), Host, "other"));
        Assert.AreEqual("Cctv.HostChanged", (await Fails(Why.NotNow, () => t.Invoke("tom", "ra", Identify))).Name);
    }

    [TestMethod]
    public async Task A_handler_that_throws_has_written_nothing_and_the_caller_learns_only_that_something_went_wrong()
    {
        var fail = new NodeAction("X.Fail", LiveView);
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [fail] }] })
            .Handle(fail, c =>
            {
                c.Scope.Put(Id("a1"), Core.Tags, "x", new Tag("y"));
                throw new InvalidOperationException("the secret reason");
            }));
        var failed = await Assert.ThrowsExactlyAsync<Failed>(() => t.Invoke("olga", "A", fail));
        Assert.DoesNotContain("secret", failed.Message);
        Assert.Contains("the handler of X.Fail", t.Faults);
        Assert.IsEmpty(t.Read().Get(Id("a1")).Get(Core.Tags));
    }

    [TestMethod]
    public async Task A_handler_that_refuses_with_a_name_not_made_as_names_are_or_of_no_loaded_module_has_a_fault()
    {
        var refuse = new NodeAction("X.Refuse", LiveView);
        var name = "";
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [refuse] }] })
            .Handle(refuse, _ => throw new Refused(Why.NotNow, name, "Not now.")));
        foreach (var made in new[] { "X.NotNow", "Nodi.NotFound", "Cctv.HostChanged" })
        {
            name = made;
            Assert.AreEqual(made, (await Fails(Why.NotNow, () => t.Invoke("olga", "A", refuse))).Name);
        }
        Assert.IsEmpty(t.Faults);
        foreach (var other in new[] { "X.notNow", "X", "Y.NotNow", "x.NotNow", "X.Not now", "" })
        {
            name = other;
            await Assert.ThrowsExactlyAsync<Failed>(() => t.Invoke("olga", "A", refuse));
        }
        Assert.HasCount(6, t.Faults);
    }

    [TestMethod]
    public async Task What_a_handler_refuses_and_a_cancelled_call_reach_the_caller_as_they_are()
    {
        var wait = new NodeAction("X.Wait", LiveView);
        var started = new TaskCompletionSource();
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [wait] }] })
            .Handle(wait, async c =>
            {
                c.Scope.Put(Id("a1"), Core.Tags, "x", new Tag("y"));
                started.SetResult();
                await Task.Delay(Timeout.Infinite, c.Cancelled);
            }));
        using var cancel = new CancellationTokenSource();
        var call = t.Engine.InvokeAsync(Id("olga"), Id("A"), wait, cancelled: cancel.Token);
        await started.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => call.WaitAsync(Machine.More(TimeSpan.FromSeconds(10))));
        Assert.IsEmpty(t.Faults);
        Assert.IsEmpty(t.Read().Get(Id("a1")).Get(Core.Tags));
    }

    [TestMethod]
    public async Task A_handler_that_writes_nothing_commits_nothing_and_one_that_commits_itself_fails()
    {
        var (look, commit) = (new NodeAction("X.Look", LiveView), new NodeAction("X.Commit", LiveView));
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [look, commit] }] })
            .Handle(look, c => { _ = c.Node.Get(Core.Name); return Task.CompletedTask; })
            .Handle(commit, c => c.Scope.CommitAsync()));
        var sequence = t.Engine.Sequence;
        Assert.AreEqual(sequence, (await t.Invoke("olga", "A", look)).Sequence);
        Assert.AreEqual(sequence, t.Engine.Sequence);
        await Assert.ThrowsExactlyAsync<Failed>(() => t.Invoke("olga", "A", commit));
    }

    [TestMethod]
    public async Task A_handler_acts_for_its_caller_unless_the_action_says_otherwise()
    {
        var rename = new NodeAction("X.Rename", LiveView);
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = Management, Actions = [rename] }] })
            .Handle(rename, c =>
            {
                c.Scope.Set(c.Node.Id, Core.Name, "renamed");
                return Task.CompletedTask;
            }));
        await Fails(Why.Forbidden, () => t.Invoke("olga", "a1", rename));
        await t.Invoke("tom", "a1", rename);
        Assert.AreEqual("renamed", t.Read().Get(Id("a1")).Get(Core.Name));
    }

    [TestMethod]
    public async Task A_handler_sends_signals_that_reach_followers_once_its_commit_has_happened()
    {
        var alarm = new NodeAction("X.Alarm", LiveView) { AsServer = true };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Channel) { Read = LiveView, Manage = Management, Actions = [alarm] }] })
            .Handle(alarm, c =>
            {
                c.Scope.Send(c.Node.Parent!.Id, Restarted, v => v.Set(At, c.Scope.Get(c.Node.Id).Get(Core.Name) == "Channel 1" ? DateTimeOffset.UnixEpoch : default));
                return Task.CompletedTask;
            }));
        var follower = t.Follow("tom");
        follower.Next();
        var answer = await t.Invoke("olga", "a1", alarm);
        Assert.AreEqual(t.Engine.Sequence, answer.Sequence);
        Assert.AreEqual(DateTimeOffset.UnixEpoch, follower.Next()!.Signals.Single().Values.Get(At));
    }
}
