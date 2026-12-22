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

/// <summary>A server that answers <c>POST /sign-in</c> and <c>hello</c> as a Gateway does, and <c>describe</c> as a test says.</summary>
internal sealed class StandIn : IAsyncDisposable
{
    /// <summary>The description of the core's Cctv module, as a Gateway sends it.</summary>
    public static readonly string CctvDescription = Schema.Of(Cctv.Module).ToJson();

    /// <summary>A change message that sets the root's name.</summary>
    public static string Change(long sequence, string name) => $$"""
        {"op": "change", "sequence": {{sequence}}, "gone": [], "facts": [["{{Core.RootId}}", "Strom.Type", null, "Strom.Root"], ["{{Core.RootId}}", "Strom.Name", null, "{{name}}"]], "signals": [], "signals_lost": false}
        """;

    /// <summary>The answer to <c>describe</c>.</summary>
    public static string Answer(long id, string description) => $$"""{"id": {{id}}, "description": {{description}}}""";

    private readonly ConcurrentDictionary<HttpContext, WebSocket> _open = [];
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

    /// <summary>Closes every open connection with the code, as a Gateway does.</summary>
    public async Task CloseAllAsync(WebSocketCloseStatus code)
    {
        foreach (var socket in _open.Values)
            await socket.CloseOutputAsync(code, null, CancellationToken.None);
    }

    private async Task ServeAsync(HttpContext context, Func<int, long, string[]> describe)
    {
        if (!context.WebSockets.IsWebSocketRequest)   // POST /sign-in, with any login and password
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($$"""{"token": "a token", "expires_in": 28800, "account": "{{Id("olga")}}"}""");
            return;
        }
        var connection = Interlocked.Increment(ref _connections);
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        _open[context] = socket;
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
