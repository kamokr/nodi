using System.Collections.Immutable;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>No commit makes a rule worse (R1 to R3). R3 is in <see cref="ViewTests"/>.</summary>
[TestClass]
public sealed class RuleTests
{
    [TestMethod]
    public async Task Two_recorders_with_one_host_and_port_are_refused_in_one_commit_too_whatever_the_order()
    {
        var t = await StartAsync();
        var refused = await t.Fails(Why.Invalid, null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("r2")));
        Assert.AreEqual("Cctv.OwnHost", refused.Name);
        Assert.AreEqual("r2 ra", Sorted(refused.Problems.Select(p => p.Node!.Value)));   // both are worse
        await t.Fails(Why.Invalid, null, s => { s.Create(Recorder, Id("A"), v => v.Set(Host, "h"), Id("r2")); s.Create(Recorder, Id("A"), v => v.Set(Host, "h"), Id("r3")); });
        await t.Do(null, s => { s.Create(Recorder, Id("A"), v => v.Set(Host, "10.0.0.A"), Id("r2")); s.Set(Id("ra"), Port, 8001); });
        await t.Do(null, s => { s.Set(Id("ra"), Port, 8000); s.Set(Id("r2"), Port, 8001); });
    }

    [TestMethod]
    public async Task A_rule_added_to_data_that_break_it_stops_no_other_work_and_it_can_be_mended_and_not_made_worse()
    {
        var lax = new NodeType(Recorder.Name) { Under = () => [Core.Ambit], Manage = Management, Properties = [Recorder.Properties[0], new Property<string>(Host.Name), new Property<int>(Port.Name) { Initial = 8000 }] };
        var channel = new NodeType(Channel.Name) { Under = () => [lax], Manage = Management, Properties = Channel.Properties };
        var old = await StartEmptyAsync(s => s.Load(new Module("Cctv") { Permissions = Cctv.Module.Permissions, Types = [lax, channel] }));
        await old.Do(null, s =>
        {
            s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "A"), Id("A"));
            foreach (var recorder in new[] { "r1", "r2", "r3" })
                s.Create(lax, Id("A"), v => v.Set(Host, recorder == "r3" ? null : "h"), Id(recorder));
        });

        var t = await old.RestartAsync(s => LoadInto(s));
        Assert.AreEqual("Cctv.OwnHost Cctv.OwnHost Strom.HasAdministrator Strom.Required", string.Join(" ", t.Engine.Broken().Select(b => b.Problem.Name).Order(StringComparer.Ordinal)));
        Assert.IsEmpty(t.Faults);
        await t.Do(null, s => s.Set(Id("r1"), Core.Name, "x"));
        await t.Do(null, s => s.Set(Id("r3"), Recording, true));   // r3 has no host, which is required now
        await t.Fails(Why.Invalid, null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h")));
        await t.Do(null, s => s.Set(Id("r1"), Port, 1));
        await t.Fails(Why.Invalid, null, s => s.Set(Id("r1"), Port, 8000));
        await t.Do(null, s => s.Set(Id("r3"), Host, "other"));
        Assert.AreEqual("Strom.HasAdministrator", t.Engine.Broken().Single().Problem.Name);
    }

    [TestMethod]
    public async Task A_rule_is_checked_again_when_what_it_has_read_changes_wherever_that_is()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h").Set(Port, 1), Id("r2")));
        await t.Do(null, s => s.Set(Id("ra"), Host, "h"));                    // another port
        var refused = await t.Fails(Why.Invalid, null, s => s.Set(Id("r2"), Port, 8000));
        Assert.AreEqual("r2 ra", Sorted(refused.Problems.Select(p => p.Node!.Value)));   // the rule of ra has read the port of r2
        await t.Do(null, s => s.Create(Core.Ambit, Id("A"), v => v.Set(Core.Name, "x"), Id("sub")));
        await t.Do(null, s => s.Create(Recorder, Id("sub"), v => v.Set(Host, "h")));   // another parent
        await t.Do(null, s => s.Delete(Id("r2")));
        await t.Do(null, s => s.Set(Id("ra"), Port, 1));
        await t.Fails(Why.Invalid, null, s => s.Create(Recorder, Id("A"), v => v.Set(Host, "h").Set(Port, 1), Id("r2")));
    }

    [TestMethod]
    public async Task A_rule_that_reads_only_whether_a_reference_is_there_is_checked_again_when_the_node_it_names_goes()
    {
        var to = new Ref("X.To") { To = () => [Channel] };
        var points = new Rule("X.Points", "points to a channel", n => n.Get(to) is null ? 1 : 0);
        var pointer = new NodeType("X.Pointer") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, to], Rules = [points] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [pointer] }));
        await t.Do(null, s => s.Create(pointer, Id("A"), v => v.Set(Core.Name, "p").Set(to, Id("a1")), Id("p")));
        Assert.AreEqual(points.Name, (await t.Fails(Why.Invalid, null, s => s.Delete(Id("a1")))).Name);
        await t.Do(null, s => s.Delete(Id("a2")));
    }

    [TestMethod]
    public async Task A_rule_that_throws_is_as_broken_as_can_be_and_an_initial_value_that_throws_is_none()
    {
        var size = new Property<int>("X.Size");
        var color = new Property<string>("X.Color") { InitialFrom = _ => throw new FormatException("a fault") };
        var works = new Rule("X.Works", "works", n => n.Get(size) == 13 ? throw new FormatException("a fault") : n.Get(size) > 100 ? 1 : 0);
        var type = new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, size, color], Rules = [works] };
        Action<Server> With(Property[] properties, params Rule[] rules)
            => s => { LoadInto(s); s.Load(new Module("X") { Types = [new NodeType("X.T") { Under = () => [Core.Ambit], Manage = Management, Properties = properties, Rules = rules }] }); };

        var t = await StartAsync(s => s.Load(new Module("X") { Types = [type] }));
        await t.Do(null, s => s.Create(type, Id("A"), v => v.Set(Core.Name, "1").Set(size, 1), Id("t1")));
        Assert.IsNull(t.Read().Get(Id("t1")).Get(color));
        Assert.Contains("the initial value of X.Color", t.Faults);
        Assert.AreEqual("X.Works", (await t.Fails(Why.Invalid, null, s => s.Set(Id("t1"), size, 13))).Name);
        Assert.Contains("the rule X.Works", t.Faults);
        await t.Do(null, s => s.Set(Id("t1"), size, 14));

        // at startup it is accepted, like anything that is broken at that time, and other work continues
        var without = await t.RestartAsync(With([Core.Name, size]));
        await without.Do(null, s => s.Set(Id("t1"), size, 13));
        var started = await without.RestartAsync(With([Core.Name, size, color], works));
        Assert.IsTrue(started.Engine.Broken().Any(b => b.Problem.Name == "X.Works" && b.Broken == int.MaxValue));
        await started.Do(null, s => s.Set(Id("t1"), Core.Name, "one"));
        await started.Do(null, s => s.Set(Id("t1"), size, 101));   // broken too, but less so
        await started.Do(null, s => s.Set(Id("t1"), size, 1));
        await started.Fails(Why.Invalid, null, s => s.Set(Id("t1"), size, 101));

        // once the formula works, the startup writes its result
        var mended = await started.RestartAsync(With([Core.Name, size, color with { Initial = "red" }]));
        Assert.AreEqual("red", mended.Read().Get(Id("t1")).Get(color));
    }

    [TestMethod]
    public async Task Required_holds_for_everyone_who_writes_the_server_included()
    {
        var t = await StartAsync();
        var refused = await t.Fails(Why.Invalid, null, s => s.Create(Recorder, Id("A")));
        Assert.IsTrue(refused is { Name: "Strom.Required", Problems: [{ Property: "Cctv.Host" }] }, refused.Message);
        await t.Fails(Why.Invalid, null, s => s.Clear(Id("ra"), Host));
        await t.Fails(Why.Invalid, null, s => s.Set(Id("ra"), Host, null));
        await t.Fails(Why.Invalid, "tom", s => s.Clear(Id("a1"), Core.Name));
    }

    [TestMethod]
    public async Task Required_refuses_nothing_and_an_empty_string_secret_or_array_in_a_property_or_an_argument_but_not_a_string_of_spaces()
    {
        var text = new Property<string>("X.Text") { Required = true };
        var key = new Property<Secret>("X.Key") { Required = true };
        var list = new Property<ImmutableArray<int>>("X.List") { Required = true };
        var given = new NodeType("X.Given") { Under = () => [Core.Ambit], Manage = Management, Properties = [Core.Name, text, key, list] };
        var check = new NodeAction("X.Check", LiveView) { Arguments = [text, key, list] };
        var ran = 0;
        var t = await StartAsync(s => s
            .Load(new Module("X") { Types = [given], Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [check] }] })
            .Handle(check, _ =>
            {
                ran++;
                return Task.CompletedTask;
            }));
        Action<Values> spaces = v => v.Set(text, " ").Set(key, new Secret(" ")).Set(list, [0]);
        await t.Do(null, s => s.Create(given, Id("A"), v => { v.Set(Core.Name, "g"); spaces(v); }, Id("g")));
        await t.Invoke("olga", "A", check, spaces);
        Assert.AreEqual(1, ran);

        (Action<Values> Made, Action<Scope> Written)[] empty =
        [
            (v => v.Set(text, ""), s => s.Set(Id("g"), text, "")),
            (v => v.Set(key, new Secret("")), s => s.Set(Id("g"), key, new Secret(""))),
            (v => v.Set(list, []), s => s.Set(Id("g"), list, [])),
            (v => v.Set(text, null), s => s.Clear(Id("g"), text)),
            (v => v.Set(key, null), s => s.Clear(Id("g"), key)),
        ];
        foreach (var ((made, written), index) in empty.Select((e, index) => (e, index)))
        {
            string[] problems =
            [
                Shown(await t.Fails(Why.Invalid, null, s => s.Create(given, Id("A"), v => { v.Set(Core.Name, "h"); spaces(v); made(v); }))),
                Shown(await Fails(Why.Invalid, () => t.Invoke("olga", "A", check, v => { spaces(v); made(v); }))),
                Shown(await t.Fails(Why.Invalid, null, written)),
            ];
            Assert.IsTrue(problems.All(p => p is "Strom.Required"), $"{index}: {string.Join(" | ", problems)}");
        }
        Assert.AreEqual(1, ran);

        static string Shown(Refused refused) => refused.Problems is [{ Name: var name }] ? name : refused.Message;
    }

    [TestMethod]
    public async Task All_rules_that_are_worse_are_named_in_an_order_that_depends_on_nothing_else()
    {
        var t = await StartAsync();
        var refused = await t.Fails(Why.Invalid, "tom", s =>
        {
            s.Create(Recorder, Id("B"), v => v.Set(Host, "10.0.0.B"), Id("r2"));
            s.Create(Recorder, Id("B"), v => v.Set(Host, "h").Set(Port, 0), Id("r3"));
            s.Clear(Id("a1"), Core.Name);
        });
        var expected = new[] { ("a1", "Strom.Required"), ("r2", "Cctv.OwnHost"), ("r3", "Strom.Min"), ("rb", "Cctv.OwnHost") }.OrderBy(p => Id(p.Item1)).ThenBy(p => p.Item2, StringComparer.Ordinal);
        Assert.AreEqual(string.Join(" ", expected.Select(p => $"{p.Item1}:{p.Item2}")), string.Join(" ", refused.Problems.Select(p => $"{NameOf(p.Node!.Value)}:{p.Name}")));
    }
}
