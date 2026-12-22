using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Creating a node: where its fields start, what is sent, and where the server's problems are shown.</summary>
[TestClass]
public sealed class CreationTests
{
    private static async Task<CreationForm> FormAsync(Connected c, Uuid parent, NodeType type)
    {
        var id = Uuid.NewRandom();
        var initial = await c.Connection.FormAsync(w => w.Create(type.Name, parent, null, id));
        var form = new CreationForm(c.Copy, parent, c.TypeOf(type.Name), id, initial.Facts);
        form.Show(initial.Problems);
        return form;
    }

    private static TextEditor TextOf(ValuesForm form, Property property) => (TextEditor)((ValueField)form.FieldOf(property.Name)!).Editor;

    [TestMethod]
    public async Task A_new_node_starts_from_its_initial_values_and_only_what_the_user_enters_is_sent()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "ada");
        var form = await FormAsync(c, Id("A"), Recorder);

        Assert.AreEqual("8000", ((ValueField)form.FieldOf(Port.Name)!).ValueJson()!.ToJsonString(), "the initial value that form gives (F3)");
        Assert.IsNull(form.FieldOf(Firmware.Name), "no account writes it");
        Assert.IsTrue(form.FieldOf(Host.Name)!.Problems is [{ Name: "Strom.Required" }], "the problem is shown at its field");
        Assert.AreEqual("{}", form.ToJson());

        TextOf(form, Core.Name).Text = "Recorder 9";
        TextOf(form, Host).Text = "10.0.0.9";
        Assert.AreEqual("{\"Strom.Name\":\"Recorder 9\",\"Cctv.Host\":\"10.0.0.9\"}", form.ToJson());
        Assert.IsEmpty((await c.Connection.FormAsync(form.WriteTo)).Problems);
        await c.Connection.WriteAsync(form.WriteTo);   // when it returns, the copy holds the new node (G8)

        var created = c.Copy.Get(form.Id);
        Assert.AreEqual((Id("A"), "Recorder 9", "10.0.0.9", 8000), (created.Parent!.Id, created.Get(Core.Name), created.Get(Host), created.Get(Port)));
    }

    [TestMethod]
    public async Task The_fields_of_a_new_node_are_those_that_the_account_may_edit_once_it_exists()
    {
        foreach (var (account, parent, type) in new[] { ("ada", "A", Recorder), ("tom", "B", Recorder), ("boss", "root", Core.Ambit) })
        {
            await using var c = await Connected.StartAsync(await TestServer.StartAsync(), account);
            var form = await FormAsync(c, Id(parent), type);
            TextOf(form, Core.Name).Text = $"new of {account}";
            if (form.FieldOf(Host.Name) is not null)
                TextOf(form, Host).Text = "10.0.0.99";
            await c.Connection.WriteAsync(form.WriteTo);

            var editable = new EditSession(c.Copy, form.Id).Fields.Select(f => f.Property.Name).ToArray();
            CollectionAssert.AreEqual(editable, form.Fields.Select(f => f.Property.Name).ToArray(), account);
            Assert.IsNotEmpty(editable);
        }
    }

    [TestMethod]
    public async Task A_problem_about_another_node_is_shown_for_the_whole_form()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "ada");
        var form = await FormAsync(c, Id("A"), Recorder);
        Problem own = new(Why.Invalid, "Strom.Required", "Cctv.Host is needed.", form.Id, Host.Name), other = new(Why.Invalid, "Cctv.OwnHost", "has a host and port of its own", Id("ra"), Host.Name);

        form.Show([own, other]);

        CollectionAssert.AreEqual(new[] { own }, form.FieldOf(Host.Name)!.Problems.ToArray());
        CollectionAssert.AreEqual(new[] { other }, form.Problems.ToArray());
    }

    [TestMethod]
    public async Task An_entry_that_cannot_be_sent_says_which_field_it_is_in()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "ada");
        var form = await FormAsync(c, Id("A"), Recorder);
        TextOf(form, Port).Text = "eighty";

        StringAssert.StartsWith(form.Error, c.TypeOf(Recorder.Name).FindProperty(Port.Name)!.DisplayName + ": ");
    }
}
