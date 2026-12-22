using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A module with every shape that the sample module lacks: a map, a list with values, and a reference to any type.</summary>
internal static class Desk
{
    public static readonly Map<TimeSpan> Delays = new("Desk.Delays");
    public static readonly Refs<int> Placed = new("Desk.Placed") { To = () => [Channel] };
    public static readonly Ref Near = new("Desk.Near");
    public static readonly Property<Secret> Pin = new("Desk.Pin") { Read = Management };
    public static readonly NodeType Board = new("Desk.Board") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Delays, Placed, Near, Pin] };

    public static void LoadInto(Server server) => server.Load(new Module("Desk") { Types = [Board] });
}

/// <summary>What the details of the console show of a node: its properties as text and links, and its facts.</summary>
[TestClass]
public sealed class NodeDetailsTests
{
    private static async Task<TestServer> StartAsync()
    {
        var test = await TestServer.StartAsync(Desk.LoadInto);
        await test.Do(null, s => s.Create(Desk.Board, Id("A"), v => v
            .Set(Core.Name, "Wall")
            .Put(Desk.Delays, "b", TimeSpan.FromSeconds(2)).Put(Desk.Delays, "a", TimeSpan.FromMinutes(1))
            .Put(Desk.Placed, Id("a2"), 7).Put(Desk.Placed, Id("a1"), 3)
            .Set(Desk.Near, Id("ra"))
            .Set(Desk.Pin, new Secret("1234")), Id("wall")));
        return test;
    }

    private static Reader CopyOf(TestServer test, string account)
    {
        var copy = test.NewCopy();
        copy.Apply(test.Follow(account).Next()!);
        return copy.Read();
    }

    private static Dictionary<string, PropertyRow> Rows(NodeDetails details) => details.Properties.ToDictionary(r => r.Property.Name);

    [TestMethod]
    public async Task The_properties_are_in_the_order_of_the_description_with_their_values_as_text()
    {
        var test = await StartAsync();

        var details = NodeDetails.Of(CopyOf(test, "ada"), Id("ra"))!;

        Assert.AreEqual("Recorder 1", details.Label);
        Assert.AreEqual(("Cctv.Recorder", "Recorder"), (details.TypeName, details.TypeDisplayName));
        var description = GuiConsole.Description.Of(test.Engine.Schema).FindType("Cctv.Recorder")!;
        CollectionAssert.AreEqual(description.Properties.Select(p => p.Name).ToList(), details.Properties.Select(r => r.Property.Name).ToList());
        var rows = Rows(details);
        Assert.IsTrue(details.Properties.All(r => r.Readable), "ada holds every permission on her site");
        Assert.AreEqual("Recorder 1", rows["Strom.Name"].Text);
        Assert.AreEqual("", rows["Strom.Tags"].Text, "holds nothing");
        Assert.AreEqual("Unknown", rows["Cctv.State"].Text, "the display name of the enum member");
        Assert.AreEqual("10.0.0.A", rows["Cctv.Host"].Text);
        Assert.AreEqual("8000", rows["Cctv.Port"].Text);
        Assert.AreEqual("Set", rows["Cctv.Password"].Text, "a secret only as set");
        Assert.AreEqual("No", rows["Cctv.Recording"].Text);
    }

    [TestMethod]
    public async Task A_property_that_the_account_does_not_read_is_marked_as_such()
    {
        var test = await StartAsync();

        var rows = Rows(NodeDetails.Of(CopyOf(test, "olga"), Id("ra"))!);

        Assert.AreEqual("Strom.Name Strom.Tags Cctv.State", string.Join(" ", rows.Values.Where(r => r.Readable).Select(r => r.Property.Name)),
            "olga sees the recorder above her channels (V2), and reads what everyone who sees it reads");
        Assert.IsTrue(rows.Values.Where(r => !r.Readable).All(r => r.Text == "" && r.Links.Count == 0));
    }

    [TestMethod]
    public async Task An_account_that_audits_reads_what_someone_may_read()
    {
        var test = await StartAsync();
        await test.Do(null, s => AddAccount(s, "A", "auditor", "audrey", ["A"], Core.Audit.Name));

        var rows = Rows(NodeDetails.Of(CopyOf(test, "audrey"), Id("ra"))!);

        Assert.IsTrue(rows["Cctv.Password"].Readable, "Strom.Audit reads what any permission reads (V3)");
        Assert.AreEqual("Set", rows["Cctv.Password"].Text);
    }

    [TestMethod]
    public async Task References_are_links_and_a_list_is_in_its_own_order()
    {
        var test = await StartAsync();
        var copy = CopyOf(test, "ada");

        var group = Rows(NodeDetails.Of(copy, Id("ga"))!)["Cctv.Channels"];
        var wall = Rows(NodeDetails.Of(copy, Id("wall"))!);

        Assert.AreEqual("a2 a1", Names(group.Links.Select(l => l.Id)), "by rank, as they were put, not by label (W13)");
        Assert.AreEqual("Channel 2, Channel 1", group.Text);
        Assert.AreEqual("ra", Names(wall["Desk.Near"].Links.Select(l => l.Id)));
        Assert.AreEqual("Recorder 1", wall["Desk.Near"].Text);
        Assert.AreEqual("Channel 1: 3, Channel 2: 7", wall["Desk.Placed"].Text, "with their values, by label");
        CollectionAssert.AreEqual(new[] { "3", "7" }, wall["Desk.Placed"].Links.Select(l => l.Value).ToArray());
        Assert.AreEqual("a: 00:01:00\nb: 00:00:02", wall["Desk.Delays"].Text, "a map by key, one line for each");
        Assert.AreEqual("Set", wall["Desk.Pin"].Text);
    }

    [TestMethod]
    public async Task Roles_and_accounts_link_to_what_they_refer_to()
    {
        var test = await StartAsync();
        var copy = CopyOf(test, "boss");

        var role = Rows(NodeDetails.Of(copy, Id("operator"))!);
        var account = Rows(NodeDetails.Of(copy, Id("olga"))!);

        Assert.AreEqual("A", Names(role["Strom.Nodes"].Links.Select(l => l.Id)));
        Assert.AreEqual("Cctv.LiveView: Yes", role["Strom.Permissions"].Text);
        Assert.AreEqual("operator", Names(account["Strom.Roles"].Links.Select(l => l.Id)));
        Assert.AreEqual("Set", account["Strom.Password"].Text);
    }

    [TestMethod]
    public async Task The_facts_include_what_the_account_may_do_after_the_parent()
    {
        var test = await StartAsync();
        var copy = CopyOf(test, "ada");
        var node = copy.Get(Id("ra"));

        var facts = NodeDetails.Of(copy, Id("ra"))!.Facts;

        Assert.AreEqual("Strom.Type Strom.Parent", string.Join(" ", facts.Take(2).Select(f => f.Property)));
        var may = facts.Skip(2).TakeWhile(f => f.Property == "Strom.May").ToList();
        Assert.IsNotEmpty(may);
        CollectionAssert.AreEquivalent(node.May.Select(p => p.Name).ToList(), may.Select(f => f.Key).ToList());
        Assert.IsTrue(may.All(f => f.Node == node.Id && f.Json == "true"));
        CollectionAssert.AreEqual(node.Facts().ToList(), facts.ToList(), "every fact of the node, once, as a change message carries them");
    }

    [TestMethod]
    public async Task A_node_that_the_copy_does_not_have_has_no_details()
    {
        var test = await StartAsync();

        Assert.IsNull(NodeDetails.Of(CopyOf(test, "olga"), Id("rb")));
        Assert.IsNull(NodeDetails.Of(CopyOf(test, "boss"), Id("nowhere")));
    }
}
