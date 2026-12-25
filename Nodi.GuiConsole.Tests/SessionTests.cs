using System.Net.WebSockets;
using Nodi.GuiConsole;

namespace Nodi.Tests;

/// <summary>Signing a session in and out, and what it does when its connection is lost or its token is no longer valid.</summary>
[TestClass]
public sealed class SessionTests
{
    [TestMethod]
    public void A_new_session_is_signed_out()
    {
        var session = new ConsoleSession();

        Assert.AreEqual(SessionState.SignedOut, session.State);
        Assert.IsNull(session.Connection);
    }

    [TestMethod]
    public async Task Signing_in_connects_with_the_account_s_whole_view()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();
        var states = StatesOf(session);

        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase));

        Assert.AreEqual(SessionState.Connected, session.State);
        Assert.AreEqual("SigningIn Connected", Joined(states));
        Assert.IsNotNull(session.Connection!.Copy.Find(TestServer.Id("ra")), "olga sees the recorder of her site");
        Assert.IsNull(session.Connection.Copy.Find(TestServer.Id("rb")), "but not that of the other site");
        Assert.AreEqual(host.Address, session.Address);
        Assert.AreEqual("olga", session.Login);
        Assert.IsNull(session.Message);
    }

    [TestMethod]
    public async Task A_refused_sign_in_says_why_and_leaves_the_session_signed_out()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();

        Assert.IsFalse(await session.SignInAsync(host.Server(), "olga", "wrong"));

        Assert.AreEqual(SessionState.SignedOut, session.State);
        Assert.AreEqual("Signing in with this login and password failed.", session.Message, "the server's own text");
        Assert.IsNull(session.RetryAt);
        Assert.IsNull(session.Connection);
        Assert.AreEqual("olga", session.Login, "for the next attempt");
    }

    [TestMethod]
    public async Task A_throttled_sign_in_says_when_to_try_again()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();
        for (var i = 0; i < 5; i++)
            Assert.IsFalse(await session.SignInAsync(host.Server(), "olga", "wrong"));

        var before = DateTimeOffset.UtcNow;
        Assert.IsFalse(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase), "5 consecutive failures throttle (L5)");

        Assert.AreEqual("Too many attempts have failed: try again later.", session.Message);
        Assert.IsNotNull(session.RetryAt);
        Assert.IsTrue(session.RetryAt >= before + TimeSpan.FromSeconds(1), "after the second that the server gave");
        Assert.IsTrue(session.RetryAt <= DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task A_server_that_cannot_be_reached_is_named_as_such()
    {
        await using var session = new ConsoleSession();

        Assert.IsFalse(await session.SignInAsync(new NodiServer(new Uri("http://127.0.0.1:1/")), "olga", TestServer.Passphrase));

        Assert.AreEqual(SessionState.SignedOut, session.State);
        StringAssert.StartsWith(session.Message, string.Format(Strings.ServerUnreachable, ""));
    }

    [TestMethod]
    public async Task An_address_that_is_not_a_Nodi_server_is_named_as_such()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();

        Assert.IsFalse(await session.SignInAsync(new NodiServer(new Uri(host.Address, "elsewhere/")), "olga", TestServer.Passphrase));

        Assert.AreEqual(Strings.NotAServer, session.Message);
    }

    [TestMethod]
    public async Task A_lost_connection_is_reconnecting_until_the_new_copy_arrives()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var proxy = new Proxy(host.Port);
        await using var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(host.Server(proxy.Port), "olga", TestServer.Passphrase));
        var states = StatesOf(session);
        var copies = 0;
        session.Changed += (_, _) => Interlocked.Increment(ref copies);

        Assert.IsTrue(proxy.DropOne(new Random(1)));

        await Until(() => session.State == SessionState.Connected && Volatile.Read(ref copies) > 0, "connected again");
        Assert.AreEqual("Reconnecting Connected", Joined(states));
        Assert.IsNotNull(session.Connection!.Copy.Find(TestServer.Id("ra")), "the new copy holds the account's view");
    }

    [TestMethod]
    public async Task A_connection_that_stops_for_another_reason_signs_the_session_out_and_says_why()
    {
        await using var other = await StandIn.StartAsync((_, id) => [StandIn.Answer(id, StandIn.CctvDescription), StandIn.Change(5, "first")]);
        await using var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(other.Server, "olga", TestServer.Passphrase), session.Message);

        await other.CloseAllAsync((WebSocketCloseStatus)4400);

        await Until(() => session.State == SessionState.SignedOut, "signed out");
        StringAssert.StartsWith(session.Message, string.Format(Strings.ConnectionStopped, ""));
        StringAssert.Contains(session.Message, "4400");
        Assert.IsNull(session.Connection);
    }

    [TestMethod]
    public async Task A_token_that_is_no_longer_valid_signs_the_session_out_and_says_so()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase));

        await test.SetPassword("boss", "olga");   // a new password ends her sessions

        await Until(() => session.State == SessionState.SignedOut, "signed out");
        Assert.AreEqual(Strings.SessionEnded, session.Message);
        Assert.IsNull(session.Connection);
        Assert.AreEqual("olga", session.Login, "for signing in again");
        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", "a new horse battery staple"));
    }

    [TestMethod]
    public async Task Signing_out_closes_the_connection()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase));
        var connection = session.Connection!;

        await session.SignOutAsync();

        Assert.AreEqual(SessionState.SignedOut, session.State);
        Assert.IsNull(session.Connection);
        Assert.IsNull(session.Message);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => connection.WriteAsync(w => w.Delete(TestServer.Id("a1"))));
        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase), "and it can sign in again");
    }

    [TestMethod]
    public async Task A_session_that_is_not_signed_out_does_not_sign_in()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(host.Server(), "olga", TestServer.Passphrase));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.SignInAsync(host.Server(), "max", TestServer.Passphrase));
        Assert.AreEqual("olga", session.Login);
    }

    [TestMethod]
    [DataRow("nodi.example.com", "443", "https://nodi.example.com/")]
    [DataRow("nodi.example.com", "5001", "https://nodi.example.com:5001/")]
    [DataRow("  localhost ", " 1 ", "https://localhost:1/")]
    [DataRow("192.168.1.10", "65535", "https://192.168.1.10:65535/")]
    [DataRow("::1", "5001", "https://[::1]:5001/")]
    [DataRow("[fe80::1]", "8443", "https://[fe80::1]:8443/")]
    [DataRow("", "443", null)]
    [DataRow("   ", "443", null)]
    [DataRow(null, "443", null)]
    [DataRow("[]", "443", null)]
    [DataRow("https://nodi.example.com", "443", null)]
    [DataRow("nodi.example.com:5001", "443", null)]
    [DataRow("nodi.example.com/console", "443", null)]
    [DataRow("nodi example.com", "443", null)]
    [DataRow("nodi.example.com", "", null)]
    [DataRow("nodi.example.com", null, null)]
    [DataRow("nodi.example.com", "0", null)]
    [DataRow("nodi.example.com", "65536", null)]
    [DataRow("nodi.example.com", "-1", null)]
    [DataRow("nodi.example.com", "+443", null)]
    [DataRow("nodi.example.com", "4 43", null)]
    [DataRow("nodi.example.com", "https", null)]
    public void A_typed_host_and_port_become_the_address_of_a_server(string? host, string? port, string? address)
        => Assert.AreEqual(address, ConsoleSession.AddressOf(host, port)?.ToString());

    [TestMethod]
    [DataRow("https://nodi.example.com/", "nodi.example.com", "443")]
    [DataRow("https://nodi.example.com:5001/", "nodi.example.com", "5001")]
    [DataRow("https://192.168.1.10:8443/", "192.168.1.10", "8443")]
    [DataRow("https://[::1]:5001/", "::1", "5001")]
    public void The_sign_in_view_shows_an_address_as_the_host_and_port_that_make_it(string address, string host, string port)
    {
        Assert.AreEqual((host, port), ConsoleSession.FieldsOf(new Uri(address)));
        Assert.AreEqual(address, ConsoleSession.AddressOf(host, port)?.ToString());
    }

    [TestMethod]
    public async Task Without_an_application_s_choice_the_server_is_the_address_alone()
    {
        var address = new Uri("https://nodi.example.com:5001/");

        Assert.AreEqual((new NodiServer(address), null), await ConsoleSession.ServerAtAsync(address, null));
    }

    [TestMethod]
    public async Task A_self_signed_certificate_is_trusted_only_through_the_server_that_the_application_provides()
    {
        var test = await TestServer.StartAsync();
        using var certificate = GatewayHost.SelfSigned();
        await using var host = await GatewayHost.StartAsync(test.Engine, certificate: certificate);
        await using var session = new ConsoleSession();

        var (plain, _) = await ConsoleSession.ServerAtAsync(host.Address, null);
        Assert.IsFalse(await session.SignInAsync(plain!, "olga", TestServer.Passphrase));
        StringAssert.StartsWith(session.Message, string.Format(Strings.CertificateNotTrusted, ""));

        Uri? asked = null;
        var (server, problem) = await ConsoleSession.ServerAtAsync(host.Address, address =>
        {
            asked = address;
            return Task.FromResult<(NodiServer?, string?)>((host.Server(), null));
        });
        Assert.AreEqual(host.Address, asked);
        Assert.IsNull(problem);
        Assert.IsTrue(await session.SignInAsync(server!, "olga", TestServer.Passphrase), session.Message);
        Assert.AreEqual(SessionState.Connected, session.State);
    }

    [TestMethod]
    [DataRow("The certificate has changed.")]
    [DataRow(null)]   // the user declined, and knows why
    public async Task Without_a_server_from_the_application_there_is_none_to_sign_in_to(string? why)
        => Assert.AreEqual((null, why), await ConsoleSession.ServerAtAsync(new Uri("https://nodi.example.com/"), _ => Task.FromResult<(NodiServer?, string?)>((null, why))));

    [TestMethod]
    public async Task An_application_that_fails_to_provide_a_server_does_not_fail_the_view()
    {
        var address = new Uri("https://nodi.example.com/");

        Assert.AreEqual((null, string.Format(Strings.SignInFailed, "at once")), await ConsoleSession.ServerAtAsync(address, _ => throw new IOException("at once")));
        Assert.AreEqual((null, string.Format(Strings.SignInFailed, "later")), await ConsoleSession.ServerAtAsync(address, async _ =>
        {
            await Task.Yield();
            throw new IOException("later");
        }));
    }

    /// <summary>The states that a session goes through from now on.</summary>
    private static List<SessionState> StatesOf(ConsoleSession session)
    {
        List<SessionState> states = [];
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConsoleSession.State))
                lock (states)
                    states.Add(session.State);
        };
        return states;
    }

    private static string Joined(List<SessionState> states)
    {
        lock (states)
            return string.Join(" ", states);
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var limit = Machine.More(TimeSpan.FromSeconds(10));
        var deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Not {what} within {limit.TotalSeconds:F0} seconds.");
            await Task.Delay(10);
        }
    }
}
