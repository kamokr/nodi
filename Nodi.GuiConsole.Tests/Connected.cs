using Nodi.GuiConsole;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>A test server behind a Gateway, and a console session that is signed in to it.</summary>
internal sealed class Connected : IAsyncDisposable
{
    private Connected(TestServer test, GatewayHost host, ConsoleSession session) => (Test, Host, Session) = (test, host, session);

    public TestServer Test { get; }
    public GatewayHost Host { get; }
    public ConsoleSession Session { get; }
    public NodiConnection Connection => Session.Connection!;

    /// <summary>The account's copy as it is now.</summary>
    public Reader Copy => Connection.Copy;

    public static async Task<Connected> StartAsync(TestServer test, string account)
    {
        var host = await GatewayHost.StartAsync(test.Engine);
        var session = new ConsoleSession();
        Assert.IsTrue(await session.SignInAsync(host.Server(), account, Passphrase), session.Message);
        return new Connected(test, host, session);
    }

    public GuiConsole.TypeInfo TypeOf(string type) => GuiConsole.Description.Of(Copy.Schema).FindType(type)!;

    /// <summary>The JSON that a property of a node holds, as the copy has it. Null: nothing.</summary>
    public string? Held(Uuid node, string property) => Copy.Get(node).Facts().FirstOrDefault(f => f.Property == property && f.Key is null)?.Json;

    /// <summary>Waits until the copy shows what the server has done.</summary>
    public async Task UntilAsync(Func<Reader, bool> holds, string what)
    {
        for (var i = 0; i < Machine.More(500) && !holds(Copy); i++)
            await Task.Delay(10);
        Assert.IsTrue(holds(Copy), what);
    }

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        await Host.DisposeAsync();
    }
}
