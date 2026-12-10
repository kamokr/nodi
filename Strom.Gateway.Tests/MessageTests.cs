using System.Text;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The JSON of change messages (G6) and refusals ([Refusals]), as the document specifies it.</summary>
[TestClass]
public sealed class MessageTests
{
    [TestMethod]
    public void A_change_message_holds_every_part_of_the_change()
    {
        var at = new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.FromHours(1));
        var change = new Change(1048577, [Id("rb")],
            [
                new Fact(Id("ra"), "Strom.Name", null, "\"Recorder 7\""),
                new Fact(Id("ra"), "Strom.Tags", "Entrance", """{"value":"north","description":null}"""),
                new Fact(Id("ra"), "Cctv.Host", null, null),
            ],
            [new SentSignal(Id("ra"), Cctv.Restarted, new Values().Set(Cctv.At, at))], SignalsLost: true);
        Assert.AreEqual(
            $$$"""{"op":"change","sequence":1048577,"gone":["{{{Id("rb")}}}"],"facts":[["{{{Id("ra")}}}","Strom.Name",null,"Recorder 7"],["{{{Id("ra")}}}","Strom.Tags","Entrance",{"value":"north","description":null}],["{{{Id("ra")}}}","Cctv.Host",null,null]],"signals":[{"node":"{{{Id("ra")}}}","signal":"Cctv.Restarted","values":{"Cctv.At":"2026-12-08T14:30:00+01:00"}}],"signals_lost":true}""",
            Encoding.UTF8.GetString(Messages.Change(change)));
        Assert.AreEqual("""{"op":"change","sequence":7,"gone":[],"facts":[],"signals":[],"signals_lost":false}""", Encoding.UTF8.GetString(Messages.Change(new Change(7, [], [], [], false))));
    }

    [TestMethod]
    public void A_refusal_says_why_for_each_problem_and_when_to_try_again()
    {
        var problems = new[] { Why.NotFound, Why.Forbidden, Why.Invalid, Why.Conflict, Why.NotNow }
            .Select((why, i) => new Problem(why, $"Strom.P{i}", "t", i == 0 ? Id("ra") : null, i == 1 ? "Strom.Name" : null)).ToList();
        Assert.AreEqual(
            $$$"""{"id":7,"refused":[{"why":"not_found","name":"Strom.P0","text":"t","node":"{{{Id("ra")}}}","property":null},{"why":"forbidden","name":"Strom.P1","text":"t","node":null,"property":"Strom.Name"},{"why":"invalid","name":"Strom.P2","text":"t","node":null,"property":null},{"why":"conflict","name":"Strom.P3","text":"t","node":null,"property":null},{"why":"not_now","name":"Strom.P4","text":"t","node":null,"property":null}],"retry_after":2}""",
            Encoding.UTF8.GetString(Messages.Refusal(7, new Refused(problems, TimeSpan.FromSeconds(1.2)))), "whole seconds, rounded up");
        Assert.AreEqual(
            """{"refused":[{"why":"cancelled","name":"Strom.Cancelled","text":"The request was cancelled before its commit started.","node":null,"property":null}],"retry_after":null}""",
            Encoding.UTF8.GetString(Messages.Refusal(null, Trouble.Cancelled)));
    }
}
