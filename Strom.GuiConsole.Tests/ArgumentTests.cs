using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Strom.GuiConsole;
using static Strom.Tests.Cctv;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>A module whose action has arguments of every shape, and gives them back as its results.</summary>
internal static class Asks
{
    public static readonly Property<string> From = new("Asks.From") { InitialFrom = n => n.Get(Core.Name) };
    public static readonly Property<int> Days = new("Asks.Days") { Required = true, Max = 9 };
    public static readonly Refs Shown = new("Asks.Shown") { To = () => [Channel] };
    public static readonly Ref Near = new("Asks.Near") { To = () => [Channel] };
    public static readonly Map<int> Delays = new("Asks.Delays");
    public static readonly Property<Secret> Pin = new("Asks.Pin");
    public static readonly Refs<int> Placed = new("Asks.Placed") { To = () => [Channel] };
    public static readonly NodeAction Ask = new("Asks.Ask", LiveView)
    {
        Arguments = [From, Days, Shown, Near, Delays, Pin, Placed], Results = [From, Days, Shown, Near, Delays, Placed],
    };

    /// <param name="received">Where the handler puts the arguments that it receives, as JSON.</param>
    public static void LoadInto(Server server, StrongBox<string?> received) => server
        .Load(new Module("Asks") { Extensions = [.. new[] { Core.Ambit, Recorder }.Select(type => new Extension(type) { Read = LiveView, Manage = Management, Actions = [Ask] })] })
        .Handle(Ask, c =>
        {
            var (arguments, results) = (c.Arguments, c.Results);
            var got = new JsonObject();
            if (arguments.Has(From))
                got[From.Name] = results.Set(From, arguments.Get(From)).Get(From);
            if (arguments.Has(Days))
                got[Days.Name] = results.Set(Days, arguments.Get(Days)).Get(Days);
            got[Shown.Name] = new JsonArray([.. arguments.Get(Shown).Select(id => (JsonNode)id.ToString())]);
            foreach (var id in arguments.Get(Shown))
                results.Put(Shown, id);
            got[Near.Name] = results.Set(Near, arguments.Get(Near)).Get(Near)?.ToString();
            got[Delays.Name] = new JsonObject([.. arguments.Get(Delays).Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value))]);
            foreach (var (key, value) in arguments.Get(Delays))
                results.Put(Delays, key, value);
            got[Pin.Name] = arguments.Get(Pin)?.Value;
            got[Placed.Name] = new JsonObject([.. arguments.Get(Placed).Select(e => KeyValuePair.Create(e.Key.ToString(), (JsonNode?)e.Value))]);
            foreach (var (id, value) in arguments.Get(Placed))
                results.Put(Placed, id, value);
            received.Value = got.ToJsonString();
            return Task.CompletedTask;
        });
}

/// <summary>The arguments of an action: where they start, what is sent, where the server's problems are shown, and how the results read.</summary>
[TestClass]
public sealed class ArgumentTests
{
    private static async Task<(Connected Connected, StrongBox<string?> Received)> StartAsync(string account = "olga")
    {
        var received = new StrongBox<string?>();
        var test = await TestServer.StartAsync(s => Asks.LoadInto(s, received));
        return (await Connected.StartAsync(test, account), received);
    }

    private static async Task<ArgumentForm> FormAsync(Connected c, Uuid node)
    {
        var action = c.TypeOf(c.Copy.Get(node).Type.Name).FindAction(Asks.Ask.Name)!;
        var form = await c.Connection.ActionFormAsync(node, action.Name, null);
        var arguments = new ArgumentForm(c.Copy, node, action, form.Arguments.ToJson());
        arguments.Show(form.Problems);
        return arguments;
    }

    private static T FieldOf<T>(ArgumentForm form, Property argument) where T : Field => (T)form.FieldOf(argument.Name)!;

    private static TextEditor TextOf(ArgumentForm form, Property argument) => (TextEditor)FieldOf<ValueField>(form, argument).Editor;

    private static NodeLink LinkOf(Connected c, string name) => new(Id(name), NodeTree.LabelOf(c.Copy.Get(Id(name))));

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    /// <summary>As JSON text, with the elements of a list with values in one order, since a list with values has none (the core's Names and JSON).</summary>
    private static string? InOrder(GuiConsole.PropertyInfo property, JsonNode? value)
        => property.Shape == Shape.Refs && value is JsonObject elements
            ? new JsonObject([.. elements.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => KeyValuePair.Create(e.Key, e.Value?.DeepClone()))]).ToJsonString(GuiConsole.Description.Json)
            : value?.ToJsonString(GuiConsole.Description.Json);

    [TestMethod]
    public async Task The_arguments_start_from_their_initial_values_and_only_what_the_user_changes_is_sent()
    {
        var (c, received) = await StartAsync();
        await using var _ = c;
        var form = await FormAsync(c, Id("A"));

        Assert.AreEqual("\"Site A\"", FieldOf<ValueField>(form, Asks.From).ValueJson()!.ToJsonString(), "the initial value that action_form gives");
        Assert.IsTrue(FieldOf<ValueField>(form, Asks.Days).Problems is [{ Name: "Strom.Required" }], "the problem is shown at its argument");
        Assert.IsEmpty(form.Problems);
        Assert.AreEqual("{}", form.ToJson(), "nothing is changed yet");

        TextOf(form, Asks.Days).Text = "5";
        FieldOf<RefsField>(form, Asks.Shown).Add(LinkOf(c, "a2"));
        FieldOf<RefsField>(form, Asks.Shown).Add(LinkOf(c, "a1"));
        FieldOf<RefField>(form, Asks.Near).Target = LinkOf(c, "a2");
        var delay = FieldOf<MapField>(form, Asks.Delays).Add("x");
        ((TextEditor)delay.Value).Text = "3";
        ((SecretEditor)FieldOf<ValueField>(form, Asks.Pin).Editor).Text = "1234";
        var placed = FieldOf<ValuedRefsField>(form, Asks.Placed);
        placed.Add(LinkOf(c, "a1"));
        ((TextEditor)placed.Items[0].Value).Text = "7";

        Assert.IsNull(form.Error);
        var sent = Parse(form.ToJson());
        CollectionAssert.AreEquivalent(new[] { "Asks.Days", "Asks.Shown", "Asks.Near", "Asks.Delays", "Asks.Pin", "Asks.Placed" }, sent.Select(m => m.Key).ToArray(), "From is left out, so it gets its initial value");
        var answer = await c.Connection.InvokeAsync(Id("A"), Asks.Ask.Name, form.ToJson());

        var got = Parse(received.Value!);
        Assert.AreEqual("Site A", (string?)got["Asks.From"]);
        Assert.AreEqual(5, (int?)got["Asks.Days"]);
        Assert.AreEqual($"[\"{Id("a2")}\",\"{Id("a1")}\"]", got["Asks.Shown"]!.ToJsonString(), "in the order that the user gave");
        Assert.AreEqual(Id("a2").ToString(), (string?)got["Asks.Near"]);
        Assert.AreEqual("{\"x\":3}", got["Asks.Delays"]!.ToJsonString());
        Assert.AreEqual("1234", (string?)got["Asks.Pin"]);
        Assert.AreEqual($"{{\"{Id("a1")}\":7}}", got["Asks.Placed"]!.ToJsonString());

        var rows = Actions.RowsOf(c.Copy, form.Action, answer.Results.ToJson()).ToDictionary(r => r.Name, r => r.Text);
        var (a1, a2) = (LinkOf(c, "a1").Label, LinkOf(c, "a2").Label);
        Assert.AreEqual("Site A", rows["From"]);
        Assert.AreEqual("5", rows["Days"]);
        Assert.AreEqual($"{a2}, {a1}", rows["Shown"], "a node by its label");
        Assert.AreEqual(a2, rows["Near"]);
        Assert.AreEqual("x: 3", rows["Delays"]);
        Assert.AreEqual($"{a1}: 7", rows["Placed"]);
    }

    [TestMethod]
    public async Task An_argument_that_the_user_clears_is_sent_as_nothing_and_does_not_get_its_initial_value()
    {
        var (c, received) = await StartAsync();
        await using var _ = c;
        var form = await FormAsync(c, Id("A"));
        TextOf(form, Asks.From).Text = "";
        TextOf(form, Asks.Days).Text = "1";

        Assert.AreEqual("{\"Asks.From\":null,\"Asks.Days\":1}", form.ToJson());
        await c.Connection.InvokeAsync(Id("A"), Asks.Ask.Name, form.ToJson());
        Assert.IsNull(Parse(received.Value!)["Asks.From"]);
    }

    [TestMethod]
    public async Task What_the_server_finds_wrong_is_shown_at_the_argument_that_it_is_about()
    {
        var (c, received) = await StartAsync();
        await using var _ = c;
        var form = await FormAsync(c, Id("A"));
        TextOf(form, Asks.Days).Text = "10";
        var checkedForm = await c.Connection.ActionFormAsync(Id("A"), Asks.Ask.Name, form.ToJson());

        form.Show(checkedForm.Problems);

        Assert.IsTrue(FieldOf<ValueField>(form, Asks.Days).Problems is [{ Property: "Asks.Days" }], string.Join(" | ", checkedForm.Problems));
        Assert.IsEmpty(FieldOf<ValueField>(form, Asks.From).Problems);
        await Assert.ThrowsExactlyAsync<Refused>(() => c.Connection.InvokeAsync(Id("A"), Asks.Ask.Name, form.ToJson()));
        Assert.IsNull(received.Value, "the handler did not run");
    }

    [TestMethod]
    public async Task An_account_changes_its_own_password_with_the_form_of_the_core_action()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "olga");
        var account = c.Connection.Account;
        var type = c.TypeOf(c.Copy.Get(account).Type.Name);
        var action = type.FindAction(Core.ChangePassword.Name)!;
        Assert.IsTrue(Offers.MayInvoke(c.Copy.Get(account), type, action), "she holds Self on her own account (V4)");
        var form = new ArgumentForm(c.Copy, account, action, (await c.Connection.ActionFormAsync(account, action.Name, null)).Arguments.ToJson());

        ((SecretEditor)FieldOf<ValueField>(form, Core.CurrentPassword).Editor).Text = Passphrase;
        ((SecretEditor)FieldOf<ValueField>(form, Core.NewPassword).Editor).Text = "a new passphrase for olga";
        await c.Connection.InvokeAsync(account, action.Name, form.ToJson());

        await using var again = new ConsoleSession();
        Assert.IsTrue(await again.SignInAsync(c.Host.Server(), "olga", "a new passphrase for olga"), again.Message);
    }

    [TestMethod]
    public async Task An_argument_that_the_user_does_not_touch_gives_back_what_it_started_with()
    {
        var test = await TestServer.StartAsync(Kinds.LoadInto);
        await using var c = await Connected.StartAsync(test, "ada");
        var random = new Random(8);
        var box = c.TypeOf(Kinds.Box.Name);
        var compared = 0;
        for (var round = 0; round < 30; round++)
        {
            foreach (var argument in box.Properties)
            {
                JsonNode value = argument.Shape switch
                {
                    Shape.Refs => new JsonObject([.. Randomly.Nodes(c.Copy).Take(random.Next(4)).Select(id => KeyValuePair.Create(id.ToString(), (JsonNode?)RandomValues.AnyOf(argument.ValueType!, [], random)))]),
                    Shape.Map => new JsonObject([.. Enumerable.Range(0, random.Next(4)).Select(i => KeyValuePair.Create($"k{i}", (JsonNode?)RandomValues.AnyOf(argument.ValueType!, [], random)))]),
                    _ when argument.Choices is { } choices => JsonNode.Parse(Randomly.Pick(random, choices))!,
                    _ => RandomValues.AnyOf(argument.ValueType!, ImmutableStack<JsonArray>.Empty, random),
                };
                var json = value.ToJsonString(GuiConsole.Description.Json);
                var field = Field.ForArgument(c.Copy, argument, json);

                Assert.IsFalse(field.IsDirty, argument.Name);
                Assert.AreEqual(InOrder(argument, value), InOrder(argument, field.ValueJson()), argument.Name);
                compared++;
            }
        }
        Assert.AreEqual(30 * box.Properties.Count, compared);
    }

    [TestMethod]
    public async Task A_list_and_a_reference_give_back_the_nodes_that_they_started_with()
    {
        var (c, _) = await StartAsync();
        await using var _c = c;
        var action = c.TypeOf(Core.Ambit.Name).FindAction(Asks.Ask.Name)!;
        var random = new Random(9);
        Uuid[] channels = [Id("a1"), Id("a2")];
        for (var round = 0; round < 20; round++)
        {
            var ids = channels.OrderBy(_ => random.Next()).Take(random.Next(3)).ToList();
            var values = new JsonObject
            {
                ["Asks.Shown"] = new JsonArray([.. ids.Select(id => (JsonNode)id.ToString())]),
                ["Asks.Near"] = ids.Count > 0 ? ids[0].ToString() : null,
            };
            var form = new ArgumentForm(c.Copy, Id("A"), action, values.ToJsonString());

            Assert.AreEqual(Names(ids), Names(FieldOf<RefsField>(form, Asks.Shown).Items.Select(i => i.Id)), $"round {round}");
            Assert.AreEqual(ids.Count > 0 ? ids[0] : null, FieldOf<RefField>(form, Asks.Near).Target?.Id);
            Assert.AreEqual("{}", form.ToJson());
        }
    }
}
