using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Nodi.Tests;

/// <summary>A client that speaks the protocol message by message, as a client in another language does, so that tests see every message and close code.</summary>
internal sealed class RawClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly Queue<JsonElement> _early = new();   // answers read while looking for another

    private RawClient(ClientWebSocket socket) => _socket = socket;

    /// <summary>The change messages received, in their order.</summary>
    public List<JsonElement> Changes { get; } = [];

    /// <summary>The code with which the server closed the connection, once it has.</summary>
    public WebSocketCloseStatus? CloseStatus => _socket.CloseStatus;

    public WebSocketState State => _socket.State;

    /// <summary>The answer to <c>hello</c>, if <see cref="HelloAsync"/> made the connection.</summary>
    public JsonElement Hello { get; private set; }

    public static async Task<RawClient> ConnectAsync(GatewayHost host, int? port = null, bool compression = false)
    {
        var socket = new ClientWebSocket();
        if (compression)
            socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
        var secure = host.Address.Scheme == Uri.UriSchemeHttps;
        if (secure)
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) => host.IsOwn(certificate);
        await socket.ConnectAsync(new UriBuilder(host.Address) { Scheme = secure ? "wss" : "ws", Port = port ?? host.Port, Path = "/connect" }.Uri, CancellationToken.None);
        return new RawClient(socket);
    }

    /// <summary>Connects, authenticates with <c>hello</c>, and reads the first change message, which arrives right after the answer (G5) and is the first of <see cref="Changes"/>.</summary>
    public static async Task<RawClient> HelloAsync(GatewayHost host, string token, int? port = null, bool compression = false)
    {
        var client = await ConnectAsync(host, port, compression);
        var answer = await client.AskAsync($$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{token}}"}""");
        Assert.IsTrue(answer.TryGetProperty("account", out _), answer.ToString());
        client.Hello = answer;
        var first = await client.ReceiveAsync() ?? throw new ClosedException(client.CloseStatus);
        Assert.AreEqual("change", first.GetProperty("op").GetString(), first.ToString());
        client.Changes.Add(first);
        return client;
    }

    public Task SendAsync(string json) => SendAsync(Encoding.UTF8.GetBytes(json));

    /// <summary>Sends the client's close frame; <see cref="ClosedAsync"/> then reads until the server's.</summary>
    public Task CloseOutputAsync() => _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

    public Task SendAsync(byte[] message, WebSocketMessageType type = WebSocketMessageType.Text)
        => _socket.SendAsync(message, type, WebSocketMessageFlags.EndOfMessage | WebSocketMessageFlags.DisableCompression, CancellationToken.None).AsTask();

    /// <summary>Sends a request, and reads until its answer.</summary>
    public async Task<JsonElement> AskAsync(string json)
    {
        using var request = JsonDocument.Parse(json);
        var id = request.RootElement.GetProperty("id").GetInt64();
        await SendAsync(json);
        return await AnswerAsync(id);
    }

    /// <summary>Reads until the answer with this id, and collects the change messages and other answers read along the way.</summary>
    /// <exception cref="ClosedException">The server closed the connection first.</exception>
    public async Task<JsonElement> AnswerAsync(long id, TimeSpan? within = null)
    {
        for (var i = 0; i < _early.Count; i++)
        {
            var early = _early.Dequeue();
            if (early.GetProperty("id").GetInt64() == id)
                return early;
            _early.Enqueue(early);
        }
        while (true)
        {
            var message = await ReceiveAsync(within) ?? throw new ClosedException(CloseStatus);
            if (message.TryGetProperty("op", out var op) && op.GetString() == "change")
                Changes.Add(message);
            else if (message.GetProperty("id").GetInt64() == id)
                return message;
            else
                _early.Enqueue(message);
        }
    }

    /// <summary>Whether the answer with this id arrived while looking for another.</summary>
    public bool Answered(long id) => _early.Any(e => e.GetProperty("id").GetInt64() == id);

    /// <summary>The next message. Null: the server closed the connection, and the close handshake is completed.</summary>
    public async Task<JsonElement?> ReceiveAsync(TimeSpan? within = null)
    {
        using var timeout = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(30));
        var buffer = new ArrayBufferWriter<byte>();
        ValueWebSocketReceiveResult received;
        do
        {
            received = await _socket.ReceiveAsync(buffer.GetMemory(64 * 1024), timeout.Token);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                if (_socket.State == WebSocketState.CloseReceived)
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                return null;
            }
            buffer.Advance(received.Count);
        }
        while (!received.EndOfMessage);
        LastSize = buffer.WrittenCount;
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    /// <summary>The size of the last message received, in bytes, as the server serialized it before any compression.</summary>
    public int LastSize { get; private set; }

    /// <summary>Reads until the server closes the connection, and collects the change messages along the way.</summary>
    /// <returns>The answers that arrived before the close frame.</returns>
    public async Task<List<JsonElement>> ClosedAsync(TimeSpan? within = null)
    {
        var before = new List<JsonElement>(_early);
        _early.Clear();
        while (await ReceiveAsync(within) is { } message)
        {
            if (message.TryGetProperty("op", out var op) && op.GetString() == "change")
                Changes.Add(message);
            else
                before.Add(message);
        }
        return before;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(Machine.More(TimeSpan.FromSeconds(5)));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
        }
        _socket.Dispose();
    }

    public sealed class ClosedException(WebSocketCloseStatus? status) : Exception($"The server closed the connection ({(int?)status}).")
    {
        public WebSocketCloseStatus? Status => status;
    }
}

/// <summary>What tests check in answers.</summary>
internal static class Answers
{
    /// <summary>The first problem of a refusal: its why and name.</summary>
    public static string Refusal(this JsonElement answer)
        => answer.TryGetProperty("refused", out var refused) ? $"{refused[0].GetProperty("why").GetString()} {refused[0].GetProperty("name").GetString()}" : $"no refusal: {answer}";
}
