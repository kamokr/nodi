using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Strom.Client takes its schema from the server's description on each connection, so that applications need no declarations of their own.</summary>
[TestClass]
public sealed class SchemaTests
{
    // ---- an application without declarations ----

    [TestMethod]
    public async Task With_names_and_JSON_an_application_writes_and_receives_what_one_with_declarations_does()
    {
        var (first, second) = (await TestServer.StartAsync(), await TestServer.StartAsync());   // with the same tree
        await using var firstHost = await GatewayHost.StartAsync(first.Engine);
        await using var secondHost = await GatewayHost.StartAsync(second.Engine);
        await using var typed = await StromClient.ConnectAsync(firstHost.Server(), await first.Token("tom"));
        await using var named = await StromClient.ConnectAsync(secondHost.Server(), await second.Token("tom"));
        var (ra, ga, a1, a2, b1) = (Id("ra"), Id("ga"), Id("a1"), Id("a2"), Id("b1"));

        foreach (var (declared, byName) in new (Action<Writes>, Action<Writes>)[]
        {
            (w => w.Set(ra, Cctv.Host, "10.0.0.9"), w => w.Set(ra, "Cctv.Host", "\"10.0.0.9\"")),
            (w => w.Set(ra, Cctv.Port, 0), w => w.Set(ra, "Cctv.Port", "0")),   // refused: less than Min
            (w => w.Set(ra, Cctv.Password, new Secret("hush")), w => w.Set(ra, "Cctv.Password", " \"hush\" ")),
            (w => w.Clear(ra, Cctv.Username), w => w.Set(ra, "Cctv.Username", null)),
            (w => w.Create(Cctv.Channel, ra, v => v.Set(Core.Name, "Yard").Put(Core.Tags, "floor", new Tag("2", null)), Id("a3")), w => w.Create("Cctv.Channel", ra, """{"Strom.Name": "Yard", "Strom.Tags": {"floor": {"value": "2", "description": null}}}""", Id("a3"))),
            (w => w.Create(Cctv.Recorder, Id("A"), id: Id("rc")), w => w.Create("Cctv.Recorder", Id("A"), id: Id("rc"))),   // refused: has no host
            (w => w.Create(Cctv.Tile, ga, v => v.Set(Core.Name, "One").Set(Cctv.Shown, a1), Id("t")), w => w.Create("Cctv.Tile", ga, $$"""{"Strom.Name": "One", "Cctv.Shown": "{{a1}}"}""", Id("t"))),
            (w => w.Set(Id("t"), Cctv.Shown, a2), w => w.Set(Id("t"), "Cctv.Shown", $"\"{a2}\"")),
            (w => w.Set(Id("t"), Cctv.Shown, null), w => w.Set(Id("t"), "Cctv.Shown", null)),   // refused: required
            (w => w.Put(ga, Cctv.Channels, b1, before: a1), w => w.Put(ga, "Cctv.Channels", b1.ToString(), null, before: a1)),
            (w => w.Put(ga, Cctv.Channels, Id("a3"), after: a2), w => w.Put(ga, "Cctv.Channels", Id("a3").ToString(), null, after: a2)),
            (w => w.Remove(ga, Cctv.Channels, a1), w => w.Remove(ga, "Cctv.Channels", a1.ToString())),
            (w => w.Put(a1, Core.Tags, "wall", new Tag("north", "outside")), w => w.Put(a1, "Strom.Tags", "wall", """{"value": "north", "description": "outside"}""")),
            (w => w.Remove(Id("a3"), Core.Tags, "floor"), w => w.Remove(Id("a3"), "Strom.Tags", "floor")),
            (w => w.Expect(ra, Cctv.Host, "10.0.0.9"), w => w.Expect(ra, "Cctv.Host", null, "\"10.0.0.9\"")),
            (w => w.Expect(ra, Cctv.Host, "10.0.0.8"), w => w.Expect(ra, "Cctv.Host", null, "\"10.0.0.8\"")),   // refused: a conflict
            (w => w.Expect(ga, Cctv.Channels, a1, true), w => w.Expect(ga, "Cctv.Channels", a1.ToString(), "true")),   // refused: removed above
            (w => w.Expect(ga, Cctv.Channels, a1, false), w => w.Expect(ga, "Cctv.Channels", a1.ToString(), "false")),
            (w => w.Expect(a1, Core.Tags, "wall", null), w => w.Expect(a1, "Strom.Tags", "wall", null)),   // refused: there is one
            (w => w.ExpectNothing(ra, Cctv.Username), w => w.ExpectNothing(ra, "Cctv.Username")),
            (w => w.ExpectNothing(ra, Cctv.Host), w => w.ExpectNothing(ra, "Cctv.Host")),   // refused: there is one
        })
        {
            Assert.AreEqual(await Outcome(Written(() => typed.FormAsync(declared))), await Outcome(Written(() => named.FormAsync(byName))));
            Assert.AreEqual(await Outcome(() => typed.WriteAsync(declared)), await Outcome(() => named.WriteAsync(byName)));
        }
        Assert.AreEqual(Lines(Randomly.Facts(typed.Copy)), Lines(Randomly.Facts(named.Copy)));
        Assert.AreEqual(Lines(FollowingTests.Expected(second.Read("tom"))), Lines(Randomly.Facts(named.Copy)), "the copy is the view");
        Assert.AreEqual("a2 a3 b1", Names(named.Copy.Get(ga).Get(Cctv.Channels)));

        foreach (var (node, action, arguments, json) in new (Uuid, NodeAction, Action<Values>?, string?)[]
        {
            (ra, Cctv.Identify, null, null), (ra, Cctv.Identify, null, "{}"), (ra, Cctv.Export, null, null), (ra, Cctv.Export, v => v.Put(Cctv.Exported, a1).Put(Cctv.Exported, a2), $$"""{"Cctv.Exported": ["{{a1}}", "{{a2}}"]}"""),
            (a1, Cctv.Move, null, null), (a1, Cctv.Export, null, null),
        })
        {
            Assert.AreEqual(await Outcome(Form(() => typed.ActionFormAsync(node, action, arguments))), await Outcome(Form(() => named.ActionFormAsync(node, action.Name, json))), action.Name);
            Assert.AreEqual(await Outcome(Invoke(() => typed.InvokeAsync(node, action, arguments))), await Outcome(Invoke(() => named.InvokeAsync(node, action.Name, json))), action.Name);
        }
        var answer = await named.InvokeAsync(ra, "Cctv.Identify", null);
        Assert.AreEqual("""{"Cctv.Firmware":"of 10.0.0.9"}""", answer.Results.ToJson());
        Assert.AreEqual("of 10.0.0.9", answer.Results.Get(Cctv.Firmware));
        var form = await named.ActionFormAsync(ra, "Cctv.Export", $$"""{"Cctv.Exported": ["{{a1}}"]}""");
        Assert.AreEqual("a1", Names(form.Arguments.Get(Cctv.Exported)));
        Assert.AreEqual("Channel 1", form.Arguments.Targets(Cctv.Exported).Single().Get(Core.Name));
        var count = (Property<int>)named.Copy.Schema.FindAction("Cctv.Export")!.Results.Single();
        Assert.AreEqual(2, (await named.InvokeAsync(ra, "Cctv.Export", $$"""{"Cctv.Exported": ["{{a1}}", "{{a2}}"]}""")).Results.Get(count));

        static Func<Task<string>> Form(Func<Task<Form>> ask) => async () => await ask() is var form ? $"{form.Arguments.ToJson()} {string.Join(" ", form.Problems)}" : "";
        static Func<Task<string>> Invoke(Func<Task<Answer>> invoke) => async () => await invoke() is var answer ? $"{answer.Sequence} {answer.Results.ToJson()}" : "";
        static Func<Task<string>> Written(Func<Task<WriteForm>> ask) => async () => await ask() is var form ? string.Join("\n", form.Facts.Select(Randomly.Text).Concat(form.Problems.Select(p => p.ToString()))) : "";
        static string Lines(IEnumerable<string> facts) => string.Join("\n", facts.Order(StringComparer.Ordinal));
        static async Task<string> Outcome<T>(Func<Task<T>> request)
        {
            try
            {
                return $"{await request()}";
            }
            catch (Refused refused)
            {
                return string.Join(" ", refused.Problems);
            }
        }
    }

    [TestMethod]
    public async Task A_name_that_the_server_does_not_declare_and_a_value_that_does_not_fit_are_refused()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var tom = await StromClient.ConnectAsync(host.Server(), await test.Token("tom"));
        foreach (var (writes, problem) in new (Action<Writes>, string)[]
        {
            (w => w.Create("Cctv.Doorbell", Id("ra")), "Strom.NoType"), (w => w.Create("Cctv.Channel", Id("ra"), """{"Cctv.Host": "h"}"""), "Strom.NoProperty"), (w => w.Set(Id("ra"), "Cctv.Colour", "1"), "Strom.NoProperty"),
            (w => w.Set(Id("ra"), "Cctv.Port", "\"8000\""), "Strom.NoValue"), (w => w.Set(Id("ra"), new Property<string>("Cctv.Port"), "8000"), "Strom.NoValue"), (w => w.Set(Id("ra"), new Property<int>("Cctv.Colour"), 1), "Strom.NoProperty"),
        })
            Assert.AreEqual(problem, (await Fails(Why.Invalid, () => tom.WriteAsync(writes))).Name);
        Assert.AreEqual("Strom.NoAction", (await Fails(Why.Invalid, () => tom.InvokeAsync(Id("ra"), "Cctv.Explode", null))).Name);
        Assert.AreEqual("Strom.NoAction", (await Fails(Why.Invalid, () => tom.ActionFormAsync(Id("ra"), new NodeAction("Cctv.Explode", Cctv.Ptz)))).Name);
        Assert.IsNull(tom.Copy.Get(Id("ra")).Get(new Property<string>("Cctv.Port")), "what the application's type cannot hold");
        Assert.IsNull(tom.Copy.Get(Id("ra")).Get(new Property<string>("Cctv.Colour")), "what the server does not declare");
        Assert.IsEmpty(tom.Copy.OfType(new NodeType("Cctv.Doorbell") { Under = () => [], Manage = Cctv.Ptz }));
    }

    [TestMethod]
    public async Task What_is_not_one_JSON_value_is_never_sent()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var tom = await StromClient.ConnectAsync(host.Server(), await test.Token("tom"));
        var before = test.Engine.Sequence;
        foreach (var json in new[] { "", "h", "'h'", "\"h\"}, {\"do\": \"delete\", \"node\": \"" + Id("ra") + "\"", "\"h\", \"node\": \"" + Id("rb") + "\"", "1 2", "// 1", "[1,]" })
        {
            foreach (var write in new Action<Writes>[]
            {
                w => w.Set(Id("ra"), "Cctv.Host", json), w => w.Put(Id("ra"), "Strom.Tags", "a", json), w => w.Expect(Id("ra"), "Cctv.Host", null, json), w => w.Create("Cctv.Channel", Id("ra"), json),
            })
            {
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => tom.WriteAsync(write), json);
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => tom.FormAsync(write), json);
            }
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => tom.InvokeAsync(Id("ra"), "Cctv.Identify", json), json);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => tom.ActionFormAsync(Id("ra"), "Cctv.Identify", json), json);
        }
        Assert.AreEqual(before, test.Engine.Sequence);
        await tom.WriteAsync(w => w.Set(Id("ra"), "Cctv.Host", "\"still connected\""));
    }

    // ---- a server that changes ----

    [TestMethod]
    public async Task A_client_follows_a_server_that_is_restarted_with_another_module()
    {
        var test = await TestServer.StartAsync(signIn: Quick with { TokenKey = new byte[32] });   // the tokens outlive the restart
        await using var before = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(before.Port);
        await using var boss = await StromClient.ConnectAsync(before.Server(proxy.Port), await test.Token("boss"));
        var old = boss.Copy;
        Assert.IsNull(old.Schema.FindType("X.Thing"));
        Assert.AreEqual(test.Engine.Schema.ToJson(), old.Schema.ToJson());

        await ConnectAgain();   // to the same server
        Assert.AreSame(old.Schema, boss.Copy.Schema, "built again from the same description");

        var level = new Property<int>("X.Level");
        var (act, sent) = (new NodeAction("X.Act", Core.ManageAmbits) { Results = [level] }, new Signal("X.Sent", Core.ManageAmbits) { Payload = [level] });
        var thing = new NodeType("X.Thing") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = [level], Actions = [act], Signals = [sent] };
        var again = await test.RestartAsync(s => Cctv.LoadInto(s).Load(new Module("X") { Types = [thing] }).Handle(act, c =>
        {
            c.Results.Set(level, c.Node.Get(level) + 1);
            return Task.CompletedTask;
        }));
        await again.Do(null, s => s.Create(thing, Id("A"), v => v.Set(level, 7), Id("x")));
        await using var after = await GatewayHost.StartAsync(again.Engine);
        proxy.Target = after.Port;
        await ConnectAgain();

        var node = boss.Copy.Get(Id("x"));
        Assert.AreEqual((true, 7), (node.Type == thing, node.Get(level)), "with the module's declarations");
        Assert.AreEqual(7, node.Get((Property<int>)boss.Copy.Schema.FindProperty("X.Level")!), "with those of the description");
        Assert.AreEqual((1, 1), (boss.Copy.OfType("X.Thing").Count(), boss.Copy.Where("X.Level", "7").Count()));
        Assert.AreEqual(8, (await boss.InvokeAsync(Id("x"), act)).Results.Get(level));
        await boss.WriteAsync(w => w.Set(Id("x"), "X.Level", "8"));
        Assert.AreEqual(8, boss.Copy.Get(Id("x")).Get(level));
        Assert.IsNull(old.Find(Id("x")), "what was read before");

        var signals = new ConcurrentQueue<SentSignal>();
        boss.Changed += (_, change) => change.Signals.ToList().ForEach(signals.Enqueue);
        await again.Do(null, s => s.Send(Id("x"), sent, v => v.Set(level, 9)));
        await ProtocolTests.WaitAsync(() => !signals.IsEmpty);
        Assert.AreEqual((true, 9), (signals.Single().Signal == sent, signals.Single().Values.Get(level)));

        async Task ConnectAgain()
        {
            var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            boss.Lost += (_, _) => lost.TrySetResult();
            Assert.IsTrue(proxy.DropOne(new Random(1)));
            await lost.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await boss.FormAsync(_ => { }).WaitAsync(TimeSpan.FromSeconds(10));   // waits for the new connection and its copy
        }
    }

    // ---- what a server may do that a Gateway never does ----

    private static readonly string Described = Schema.Of(Cctv.Module).ToJson();

    private static string Change(long sequence, string name) => $$"""
        {"op": "change", "sequence": {{sequence}}, "gone": [], "facts": [["{{Core.RootId}}", "Strom.Type", null, "Strom.Root"], ["{{Core.RootId}}", "Strom.Name", null, "{{name}}"]], "signals": [], "signals_lost": false}
        """;

    private static string Answer(long id, string description) => $$"""{"id": {{id}}, "description": {{description}}}""";

    [TestMethod]
    public async Task Change_messages_that_arrive_before_the_description_wait_for_it()
    {
        await using var other = await StandIn.StartAsync((_, id) => [Change(5, "first"), Change(6, "second"), Answer(id, Described), Change(7, "third")]);
        await using var client = await StromClient.ConnectAsync(other.Server, "a token").WaitAsync(TimeSpan.FromSeconds(10));
        await ProtocolTests.WaitAsync(() => client.Sequence == 7);
        Assert.AreEqual("third", client.Copy.Get(Core.RootId).Get(Core.Name));
        Assert.IsNotNull(client.Copy.Schema.FindType("Cctv.Recorder"));
    }

    [TestMethod]
    public async Task Connecting_fails_if_the_description_cannot_be_read()
    {
        foreach (var (answer, reason) in new (Func<long, string>, string)[]
        {
            (id => $$"""{"id": {{id}}, "refused": [{"why": "malformed", "name": "Strom.Malformed", "text": "There is no such operation."}]}""", "There is no such operation."),
            (id => $$"""{"id": {{id}}, "refused": [{"why": "forbidden", "name": "Strom.Forbidden", "text": "Not for you."}]}""", "Not for you."),
            (id => $$"""{"id": {{id}}}""", ""), (id => Answer(id, "{}"), "not the description"), (id => Answer(id, Described.Replace("\"under\"", "\"above\"")), "not the description"),
        })
        {
            await using var other = await StandIn.StartAsync((_, id) => [Change(5, "first"), answer(id)]);
            var failed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => StromClient.ConnectAsync(other.Server, "a token").WaitAsync(TimeSpan.FromSeconds(10)));
            StringAssert.StartsWith(failed.Message, "The server's description of its modules could not be read");
            StringAssert.Contains(failed.Message, reason);
            await ProtocolTests.WaitAsync(() => other.Open == 0);
            Assert.AreEqual(1, other.Connections);
        }

        await using var ended = await StandIn.StartAsync((_, _) => ["4401"]);   // the token expires in the meantime
        Assert.AreEqual("Strom.NotSignedIn", (await Fails(Why.Forbidden, () => StromClient.ConnectAsync(ended.Server, "a token").WaitAsync(TimeSpan.FromSeconds(10)))).Name);
        await using var stopping = await StandIn.StartAsync((_, _) => ["1001"]);
        Assert.AreEqual(WebSocketCloseStatus.EndpointUnavailable, (await Assert.ThrowsExactlyAsync<ConnectionLost>(() => StromClient.ConnectAsync(stopping.Server, "a token").WaitAsync(TimeSpan.FromSeconds(10)))).CloseStatus);
    }

    [TestMethod]
    public async Task A_connection_that_connects_again_stops_if_the_description_cannot_be_read()
    {
        await using var other = await StandIn.StartAsync((connection, id) => [Answer(id, connection == 1 ? Described : "{}"), Change(5, "first")]);
        await using var client = await StromClient.ConnectAsync(other.Server, "a token").WaitAsync(TimeSpan.FromSeconds(10));
        var signInAgain = 0;
        client.SignInAgain += (_, _) => signInAgain++;
        other.DropAll();
        await ProtocolTests.WaitAsync(() => other.Connections == 2);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.FormAsync(_ => { }).WaitAsync(TimeSpan.FromSeconds(10)));
        await Task.Delay(200);
        Assert.AreEqual((2, 0, 0), (other.Connections, other.Open, signInAgain), "it connected once more");
        Assert.AreEqual("first", client.Copy.Get(Core.RootId).Get(Core.Name), "the old copy is retained");
    }

    /// <summary>A server that answers <c>hello</c> as a Gateway does, and <c>describe</c> as a test says.</summary>
    private sealed class StandIn : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<HttpContext, bool> _open = [];
        private WebApplication _app = null!;
        private int _connections;

        public StromServer Server { get; private set; } = null!;
        public int Connections => Volatile.Read(ref _connections);
        public int Open => _open.Count;

        /// <param name="describe">The messages that it sends when connection number n, from 1, requests the description with this id. Digits are a close code.</param>
        public static async Task<StandIn> StartAsync(Func<int, long, string[]> describe)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0));
            builder.Logging.ClearProviders();
            builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMilliseconds(100));
            var standIn = new StandIn { _app = builder.Build() };
            standIn._app.UseWebSockets();
            standIn._app.Run(context => standIn.ServeAsync(context, describe));
            await standIn._app.StartAsync();
            var address = standIn._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            standIn.Server = new StromServer(new Uri(address + "/")) { ReconnectDelay = TimeSpan.FromMilliseconds(20), Compression = false };
            return standIn;
        }

        public void DropAll()
        {
            foreach (var context in _open.Keys)
                context.Abort();
        }

        private async Task ServeAsync(HttpContext context, Func<int, long, string[]> describe)
        {
            var connection = Interlocked.Increment(ref _connections);
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            _open[context] = true;
            try
            {
                var buffer = new byte[64 * 1024];
                while (await socket.ReceiveAsync(buffer, CancellationToken.None) is { MessageType: WebSocketMessageType.Text } received)
                {
                    using var request = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
                    var id = request.RootElement.GetProperty("id").GetInt64();
                    foreach (var message in request.RootElement.GetProperty("op").GetString() switch
                    {
                        "hello" => [$$"""{"id": {{id}}, "account": "{{Id("olga")}}", "expires_in": 28800}"""],
                        "describe" => describe(connection, id),
                        _ => [$$"""{"id": {{id}}}"""],
                    })
                    {
                        if (int.TryParse(message, out var code))
                            await socket.CloseOutputAsync((WebSocketCloseStatus)code, null, CancellationToken.None);
                        else
                            await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
                    }
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
            {
            }
            finally
            {
                _open.TryRemove(context, out _);
            }
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
