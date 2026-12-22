using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Editing the properties of a node: what is written, what is expected, and how an edit follows the copy.</summary>
[TestClass]
public sealed class EditSessionTests
{
    /// <summary>The sample tree, with a board, eight channels on recorder ra, and a bookmark.</summary>
    private static async Task<Connected> StartAsync(string account = "ada")
    {
        var test = await TestServer.StartAsync(Desk.LoadInto);
        await test.Do(null, s =>
        {
            for (var i = 3; i <= 8; i++)
                s.Create(Channel, Id("ra"), v => v.Set(Core.Name, $"Channel {i}"), Id($"a{i}"));
            s.Create(Desk.Board, Id("A"), v => v
                .Set(Core.Name, "Wall")
                .Put(Desk.Delays, "a", TimeSpan.FromMinutes(1)).Put(Desk.Delays, "b", TimeSpan.FromSeconds(2))
                .Put(Desk.Placed, Id("a1"), 3).Put(Desk.Placed, Id("a2"), 4), Id("wall"));
            s.Create(Bookmark, Id("A"), v => v.Set(Core.Name, "Mark").Set(Of, Id("a1")), Id("mark"));
        });
        return await Connected.StartAsync(test, account);
    }

    private static T FieldOf<T>(EditSession session, string property) where T : Field => (T)session.FieldOf(property)!;

    private static string ListOf(Reader copy, Uuid node, string property) => Names(FieldOf<RefsField>(new EditSession(copy, node), property).Items.Select(i => i.Id));

    private static string ElementsOf(Reader copy, Uuid node, string property)
        => string.Join(", ", copy.Get(node).Facts().Where(f => f.Property == property && f.Key is not null).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => $"{(Uuid.TryParse(f.Key, out var id) ? NameOf(id) : f.Key)} {f.Json}"));

    [TestMethod]
    public async Task A_list_is_written_in_the_order_that_the_user_gives_it()
    {
        await using var c = await StartAsync();
        var random = new Random(6);
        var channels = Enumerable.Range(1, 8).Select(i => Id($"a{i}")).ToList();
        var written = 0;
        for (var round = 0; round < 40; round++)
        {
            var session = new EditSession(c.Copy, Id("ga"));
            var field = FieldOf<RefsField>(session, "Cctv.Channels");
            var kept = field.Items.Where(_ => random.Next(4) > 0).ToList();   // most stay, in a new order, with others added
            List<Uuid> desired = [.. kept.Select(i => i.Id).Concat(channels.Where(_ => random.Next(4) == 0)).Distinct().OrderBy(_ => random.Next())];
            field.Items.Clear();
            foreach (var id in desired)
                field.Add(new NodeLink(id, NameOf(id)));
            if (!session.IsDirty)
                continue;

            await c.Connection.WriteAsync(session.WriteTo);

            Assert.AreEqual(Names(desired), ListOf(c.Copy, Id("ga"), "Cctv.Channels"), $"round {round}");
            written++;
        }
        Assert.IsGreaterThan(30, written);
    }

    [TestMethod]
    public async Task A_map_and_a_list_with_values_are_written_element_by_element()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("wall"));
        var delays = FieldOf<MapField>(session, "Desk.Delays");
        var placed = FieldOf<ValuedRefsField>(session, "Desk.Placed");

        delays.Items.Remove(delays.Items.Single(i => i.Key == "a"));
        ((TextEditor)delays.Items.Single(i => i.Key == "b").Value).Text = "00:00:05";
        ((TextEditor)delays.Add("c").Value).Text = "1.00:00:00";
        placed.Items.Remove(placed.Items.Single(i => i.Link.Id == Id("a1")));
        ((TextEditor)placed.Items.Single(i => i.Link.Id == Id("a2")).Value).Text = "9";
        placed.Add(new NodeLink(Id("a3"), "Channel 3"));
        await c.Connection.WriteAsync(session.WriteTo);

        Assert.AreEqual("b \"00:00:05\", c \"1.00:00:00\"", ElementsOf(c.Copy, Id("wall"), "Desk.Delays"));
        Assert.AreEqual("a2 9, a3 0", ElementsOf(c.Copy, Id("wall"), "Desk.Placed"), "a new element with a value to start from");
    }

    [TestMethod]
    public async Task Keys_that_are_empty_or_the_same_are_not_sent()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("wall"));
        var delays = FieldOf<MapField>(session, "Desk.Delays");

        var added = delays.Add();
        Assert.AreEqual(Strings.EnterAKey, delays.KeyError);
        added.Key = "a";
        StringAssert.Contains(delays.KeyError, "\"a\"");
        StringAssert.StartsWith(session.Error, "Delays: ");
        added.Key = "z";
        Assert.IsNull(delays.KeyError);
        Assert.IsNull(session.Error);
    }

    [TestMethod]
    public async Task A_reference_is_set_and_cleared_but_an_essential_one_is_only_changed()
    {
        await using var c = await StartAsync();

        var session = new EditSession(c.Copy, Id("wall"));
        FieldOf<RefField>(session, "Desk.Near").Target = new NodeLink(Id("a1"), "Channel 1");
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual($"\"{Id("a1")}\"", c.Held(Id("wall"), "Desk.Near"));

        session = new EditSession(c.Copy, Id("wall"));
        FieldOf<RefField>(session, "Desk.Near").Target = null;
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.IsNull(c.Held(Id("wall"), "Desk.Near"));

        session = new EditSession(c.Copy, Id("mark"));
        var of = FieldOf<RefField>(session, "Cctv.Of");
        of.Target = null;
        Assert.AreEqual(Id("a1"), of.Target?.Id, "N4");
        Assert.IsFalse(session.IsDirty);
        of.Target = new NodeLink(Id("a2"), "Channel 2");
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual($"\"{Id("a2")}\"", c.Held(Id("mark"), "Cctv.Of"));
    }

    [TestMethod]
    public async Task A_secret_is_written_only_when_it_is_replaced_or_cleared()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("ra"));
        var password = FieldOf<ValueField>(session, "Cctv.Password");
        Assert.IsFalse(password.IsDirty);

        ((SecretEditor)password.Editor).Text = "a new one";
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual("a new one", c.Test.Read().Get(Id("ra")).Get(Password)?.Value);
        Assert.AreEqual("true", c.Held(Id("ra"), "Cctv.Password"), "the copy holds only that it is set (V3)");

        session = new EditSession(c.Copy, Id("ra"));
        ((SecretEditor)FieldOf<ValueField>(session, "Cctv.Password").Editor).Cleared = true;
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.IsNull(c.Test.Read().Get(Id("ra")).Get(Password));
    }

    [TestMethod]
    public async Task A_change_that_someone_else_made_meanwhile_refuses_the_commit_at_its_field()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("ra"));
        var host = FieldOf<ValueField>(session, "Cctv.Host");
        ((TextEditor)host.Editor).Text = "10.0.0.9";

        await c.Test.Do(null, s => s.Set(Id("ra"), Host, "elsewhere"));
        await c.UntilAsync(copy => copy.Get(Id("ra")).Get(Host) == "elsewhere", "the copy has the change");
        session.Refresh(c.Copy);

        Assert.AreEqual("elsewhere", host.Meanwhile);
        Assert.AreEqual("10.0.0.9", ((TextEditor)host.Editor).Text, "what the user entered stays");
        var refused = await Assert.ThrowsExactlyAsync<Refused>(() => c.Connection.WriteAsync(session.WriteTo));
        Assert.AreEqual(Why.Conflict, refused.Why);
        session.Show(refused.Problems);
        Assert.HasCount(1, host.Problems, string.Join(" ", refused.Problems));
        Assert.IsEmpty(session.Problems);
        Assert.AreEqual("elsewhere", c.Test.Read().Get(Id("ra")).Get(Host));
    }

    [TestMethod]
    public async Task A_field_that_the_user_has_not_changed_follows_the_copy()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("ra"));
        var port = FieldOf<ValueField>(session, "Cctv.Port");
        var resets = 0;
        port.Reset += (_, _) => resets++;

        await c.Test.Do(null, s => s.Set(Id("ra"), Port, 8080));
        await c.UntilAsync(copy => copy.Get(Id("ra")).Get(Port) == 8080, "the copy has the change");
        session.Refresh(c.Copy);

        Assert.AreEqual("8080", ((TextEditor)port.Editor).Text);
        Assert.AreEqual((false, null, 1), (port.IsDirty, port.Meanwhile, resets));
        session.Refresh(c.Copy);
        Assert.AreEqual(1, resets, "nothing changed again");
    }

    [TestMethod]
    public async Task The_form_shows_each_problem_at_its_field_and_writes_nothing()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("ra"));
        var port = FieldOf<ValueField>(session, "Cctv.Port");
        ((TextEditor)port.Editor).Text = "70000";

        var form = await c.Connection.FormAsync(session.WriteTo);
        session.Show(form.Problems);

        Assert.AreEqual("Cctv.Port is at most 65535.", string.Join(" ", port.Problems.Select(p => p.Text)));
        Assert.IsTrue(session.Fields.Where(f => f != port).All(f => f.Problems.Count == 0));
        Assert.IsEmpty(session.Problems);
        Assert.AreEqual("8000", c.Held(Id("ra"), "Cctv.Port"));

        ((TextEditor)port.Editor).Text = "8000";
        Assert.IsFalse(session.IsDirty, "back to what the user saw");
    }

    [TestMethod]
    public async Task The_fields_are_the_properties_that_the_account_may_edit()
    {
        await using var c = await StartAsync("olga");

        Assert.IsEmpty(new EditSession(c.Copy, Id("ra")).Fields, "she sees the recorder above her channels, and may change nothing of it");
        Assert.AreEqual("Strom.Tags", string.Join(" ", new EditSession(c.Copy, Id("a1")).Fields.Select(f => f.Property.Name)), "the tags of a channel take only Cctv.LiveView");
    }

    [TestMethod]
    public async Task An_edit_of_a_node_that_is_gone_says_so()
    {
        await using var c = await StartAsync();
        var session = new EditSession(c.Copy, Id("wall"));

        await c.Test.Do(null, s => s.Delete(Id("wall")));
        await c.UntilAsync(copy => copy.Find(Id("wall")) is null, "the copy has the change");
        session.Refresh(c.Copy);

        Assert.IsTrue(session.IsGone);
    }
}
