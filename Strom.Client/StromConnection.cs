using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;

namespace Strom;

/// <summary>
/// One connection to a server, with a copy of what it follows that reads like a view. It connects again by itself after it is
/// lost, with the same token and the same parts, and renews its token when half of the token's lifetime has passed.
/// </summary>
public sealed class StromConnection : IAsyncDisposable
{
    private readonly StromServer _server;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _disposed = new();
    private string _token;
    private DateTimeOffset _expires = DateTimeOffset.MinValue;
    private volatile Copy _copy;
    private long _answered;                // the last commit that an answer named: the copy has reached it (G8)
    private IReadOnlyList<Part>? _parts;   // those of the last follow that the Gateway accepted, followed again after a lost connection; null: none
    private long _follows, _partsOf;      // the follows sent so far, numbered in the order in which they were sent, and the one that gave _parts
    private long _lastId = -1;
    private Link? _link;                  // null while the connection is made again
    private TaskCompletionSource<Link> _ready = NewReady();
    private Exception? _stopped;          // why it takes no more requests
    private ITimer? _renewal, _pings;

    private StromConnection(StromServer server, string token) => (_server, _token, _copy) = (server, token, new Copy(server.Schema));

    /// <summary>The account for which the server acts on this connection.</summary>
    public Uuid Account { get; private set; }

    /// <summary>The token that the connection uses now: renewed, it changes.</summary>
    public string Token
    {
        get { lock (_lock) return _token; }
    }

    /// <summary>The copy as it is now. A later change message does not change what is read here.</summary>
    public Reader Copy => _copy.Read();

    /// <summary>The commit that the copy has reached: that of the last change message, or a later one that an answer named, where the commits in between made no difference to the copy (G8).</summary>
    public long Sequence => Math.Max(_copy.Sequence, Interlocked.Read(ref _answered));

    /// <summary>After each change message, once the copy has applied it.</summary>
    public event EventHandler<Change>? Changed;

    /// <summary>After the server has closed the connection because the token is no longer valid (4401). The connection stops: only the application has the password.</summary>
    public event EventHandler? SignInAgain;

    /// <summary>After the connection was lost, before it is made again. For tests and status displays.</summary>
    public event EventHandler<WebSocketCloseStatus?>? Lost;

    internal static async Task<StromConnection> OpenAsync(StromServer server, string token, CancellationToken cancelled)
    {
        var connection = new StromConnection(server, token);
        var link = await connection.LinkAsync(cancelled).ConfigureAwait(false);
        lock (connection._lock)
            connection._expires = link.Expires;
        connection.Begin(link);
        connection._ready.TrySetResult(link);
        connection.RenewIn((link.Expires - server.Time.GetUtcNow()) / 2);
        connection._pings = server.Time.CreateTimer(_ => _ = connection.PingAsync(), null, server.PingInterval, server.PingInterval);
        return connection;
    }

    // ---- requests ----

    /// <summary>Sets what the connection follows (G5). The parts replace those followed so far.</summary>
    /// <returns>The commit that the copy has reached, or a later one, with these parts.</returns>
    public async Task<long> FollowAsync(IReadOnlyList<Part> parts, CancellationToken cancelled = default)
    {
        long mine = 0;
        var answer = await RequestAsync("follow", w => Wire.WriteParts(w, parts), cancelled, () => { lock (_lock) mine = ++_follows; }).ConfigureAwait(false);   // refused, it changes nothing
        lock (_lock)
        {
            if (mine > _partsOf)   // of follows that run at once, the Gateway takes the one that arrived last (G5): the last one sent
                (_parts, _partsOf) = (parts, mine);
        }
        return answer.GetProperty("sequence").GetInt64();
    }

    public Task<Found> SearchAsync(NodeType type, CancellationToken cancelled = default)
        => SearchAsync(type.Name, null, w => { }, cancelled);

    public Task<Found> SearchAsync<T>(Property<T> property, T value, NodeType? type = null, CancellationToken cancelled = default)
        => SearchAsync(type?.Name, property, w => { w.WritePropertyName("value"); w.WriteRawValue(Wire.Json(value), skipInputValidation: true); }, cancelled);

    public Task<Found> SearchAsync<T>(Map<T> map, string key, NodeType? type = null, CancellationToken cancelled = default)
        => SearchAsync(type?.Name, map, w => w.WriteString("key", key), cancelled);

    public Task<Found> SearchAsync(Ref reference, Uuid node, NodeType? type = null, CancellationToken cancelled = default)
        => SearchAsync(type?.Name, reference, w => w.WriteString("node", node.ToString()), cancelled);

    public Task<Found> SearchAsync(Refs list, Uuid node, NodeType? type = null, CancellationToken cancelled = default)
        => SearchAsync(type?.Name, list, w => w.WriteString("node", node.ToString()), cancelled);

    public Task<Found> SearchAsync<T>(Refs<T> list, Uuid node, NodeType? type = null, CancellationToken cancelled = default)
        => SearchAsync(type?.Name, list, w => w.WriteString("node", node.ToString()), cancelled);

    private async Task<Found> SearchAsync(string? type, Property? property, Action<Utf8JsonWriter> condition, CancellationToken cancelled)
    {
        var answer = await RequestAsync("search", w =>
        {
            if (type is not null)
                w.WriteString("type", type);
            if (property is not null)
                w.WriteString("property", property.Name);
            condition(w);
        }, cancelled).ConfigureAwait(false);
        return new Found(answer.GetProperty("sequence").GetInt64(), [.. answer.GetProperty("nodes").EnumerateArray().Select(n => Uuid.Parse(n.GetString()!))], answer.GetProperty("more").GetBoolean());
    }

    /// <summary>Performs writes in one scope for the account, and commits them (S1 to S5).</summary>
    /// <returns>The number of the commit. When the task completes, the copy holds the writes, as far as the parts reach (G8).</returns>
    /// <exception cref="Refused">Nothing was written.</exception>
    /// <exception cref="ConnectionLost">The answer never came: the writes may have been committed.</exception>
    public async Task<long> WriteAsync(Action<Writes> writes, CancellationToken cancelled = default)
    {
        var given = new Writes();
        writes(given);
        var answer = await RequestAsync("write", given.WriteTo, cancelled).ConfigureAwait(false);
        return answer.GetProperty("sequence").GetInt64();
    }

    /// <summary>Performs writes in a scope that never commits.</summary>
    public async Task<WriteForm> FormAsync(Action<Writes> writes, CancellationToken cancelled = default)
    {
        var given = new Writes();
        writes(given);
        var answer = await RequestAsync("form", given.WriteTo, cancelled).ConfigureAwait(false);
        return new WriteForm(Wire.FactsOf(answer.GetProperty("facts")), Wire.ProblemsOf(answer.GetProperty("problems")));
    }

    /// <summary>Does an action on a node for the account (C1 to C3).</summary>
    public async Task<Answer> InvokeAsync(Uuid node, NodeAction action, Action<Values>? arguments = null, CancellationToken cancelled = default)
    {
        var json = ArgumentsOf(arguments);
        var answer = await RequestAsync("invoke", w => WriteInvocation(w, node, action, json), cancelled).ConfigureAwait(false);
        return new Answer(answer.GetProperty("sequence").GetInt64(), Values.FromJson(answer.GetProperty("results").GetRawText(), action.Results, Copy.Find));
    }

    /// <summary>What a form for an action shows, and the problems of its arguments. Nothing is done.</summary>
    public async Task<Form> ActionFormAsync(Uuid node, NodeAction action, Action<Values>? arguments = null, CancellationToken cancelled = default)
    {
        var json = ArgumentsOf(arguments);
        var answer = await RequestAsync("action_form", w => WriteInvocation(w, node, action, json), cancelled).ConfigureAwait(false);
        return new Form(Values.FromJson(answer.GetProperty("arguments").GetRawText(), action.Arguments, Copy.Find), Wire.ProblemsOf(answer.GetProperty("problems")));
    }

    private static string? ArgumentsOf(Action<Values>? arguments)
    {
        if (arguments is null)
            return null;
        var given = new Values();
        arguments(given);
        return given.ToJson(withNothing: true);
    }

    private static void WriteInvocation(Utf8JsonWriter w, Uuid node, NodeAction action, string? arguments)
    {
        w.WriteString("node", node.ToString());
        w.WriteString("action", action.Name);
        if (arguments is not null)
        {
            w.WritePropertyName("arguments");
            w.WriteRawValue(arguments, skipInputValidation: true);
        }
    }

    /// <summary>Renews the token within its session (G4).</summary>
    public async Task RenewAsync(CancellationToken cancelled = default)
    {
        var answer = await RequestAsync("renew", null, cancelled).ConfigureAwait(false);
        var (token, expires) = (answer.GetProperty("token").GetString()!, _server.Time.GetUtcNow() + TimeSpan.FromSeconds(answer.GetProperty("expires_in").GetInt64()));
        bool longer;
        lock (_lock)
        {
            longer = expires > _expires + TimeSpan.FromSeconds(1);   // a session that cannot be renewed any further ends with its last token
            (_token, _expires) = (token, expires);
        }
        if (longer && !_disposed.IsCancellationRequested)
            RenewIn((expires - _server.Time.GetUtcNow()) / 2);
    }

    private void RenewIn(TimeSpan due)
    {
        var timer = _server.Time.CreateTimer(_ => _ = RenewLaterAsync(), null, due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        lock (_lock)
            (_renewal, timer) = (timer, _renewal);
        timer?.Dispose();
    }

    private async Task RenewLaterAsync()
    {
        try
        {
            await RenewAsync(_disposed.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!_disposed.IsCancellationRequested && _stopped is null)
        {
            RenewIn(_server.ReconnectDelay);   // lost on the way: again on the next connection
        }
        catch (Exception)
        {
        }
    }

    private async Task PingAsync()
    {
        Link? link;
        lock (_lock)
            link = _link;
        if (link is null)
            return;
        try
        {
            await SendOnAsync(link, "ping", null, CancellationToken.None).WaitAsync(_server.PingTimeout, _server.Time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            link.Socket.Abort();   // taken for lost; it is made again
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Waits while the connection is made again, and then sends the request on it.</summary>
    /// <param name="sending">Called just before the request is sent: requests that are sent later call it later.</param>
    private async Task<JsonElement> RequestAsync(string op, Action<Utf8JsonWriter>? fields, CancellationToken cancelled, Action? sending = null)
    {
        Task<Link> ready;
        lock (_lock)
            ready = _stopped is { } stopped ? Task.FromException<Link>(stopped) : _ready.Task;
        var link = await ready.WaitAsync(cancelled).ConfigureAwait(false);
        return await SendOnAsync(link, op, fields, cancelled, sending).ConfigureAwait(false);
    }

    /// <exception cref="ConnectionLost">The link ended before the answer came.</exception>
    private async Task<JsonElement> SendOnAsync(Link link, string op, Action<Utf8JsonWriter>? fields, CancellationToken cancelled, Action? sending = null)
    {
        cancelled.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (link.Lock)
        {
            if (link.Ended is { } ended)
                throw ended;
            link.Pending[id] = answer;
        }
        try
        {
            await link.SendAsync(Wire.Request(id, op, fields), compress: true, sending).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            link.Socket.Abort();   // the link ends, and its requests fail
        }
        JsonElement element;
        using (cancelled.Register(() => _ = CancelAsync(link, id)))
            element = await answer.Task.ConfigureAwait(false);
        return element.TryGetProperty("refused", out _) ? throw Wire.Refusal(element, cancelled) : element;
    }

    private async Task CancelAsync(Link link, long request)
    {
        try
        {
            await link.SendAsync(Wire.Request(Interlocked.Increment(ref _lastId), "cancel", w => w.WriteNumber("request", request)), compress: true).ConfigureAwait(false);
        }
        catch (Exception)   // the link ends, and the request fails with it
        {
        }
    }

    // ---- links: one for each WebSocket ----

    /// <summary>Opens a WebSocket, and authenticates it with <c>hello</c> (G3).</summary>
    /// <exception cref="Refused"><c>Strom.NotSignedIn</c>: the token is not valid.</exception>
    /// <exception cref="ConnectionLost">The server could not be reached, or closed the connection.</exception>
    private async Task<Link> LinkAsync(CancellationToken cancelled)
    {
        var socket = _server.NewSocket();
        try
        {
            await socket.ConnectAsync(_server.ConnectAddress, cancelled).ConfigureAwait(false);
            string token;
            lock (_lock)
                token = _token;
            var hello = Wire.Request(0, "hello", w =>
            {
                w.WriteNumber("protocol", 1);
                w.WriteString("token", token);
            });
            await socket.SendAsync(hello, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage | WebSocketMessageFlags.DisableCompression, cancelled).ConfigureAwait(false);
            var message = await ReceiveAsync(socket, cancelled).ConfigureAwait(false);
            if (message is null)
            {
                if (socket.CloseStatus == (WebSocketCloseStatus)4401)
                    throw new Refused([new Problem(Why.Forbidden, "Strom.NotSignedIn", "The token is not valid.")]);
                throw new ConnectionLost(socket.CloseStatus, $"The server closed the connection ({(int?)socket.CloseStatus}).");
            }
            using var document = JsonDocument.Parse(message);
            var answer = document.RootElement;
            if (answer.TryGetProperty("refused", out _))
                throw Wire.Refusal(answer, cancelled);
            Account = Uuid.Parse(answer.GetProperty("account").GetString()!);
            var expires = _server.Time.GetUtcNow() + TimeSpan.FromSeconds(answer.GetProperty("expires_in").GetInt64());
            _lastId = Math.Max(_lastId, 0);
            return new Link(socket) { Expires = expires };
        }
        catch (Exception e)
        {
            socket.Abort();
            socket.Dispose();
            if (e is WebSocketException or IOException or HttpRequestException)
                throw new ConnectionLost(null, $"The server could not be reached: {e.Message}");
            throw;
        }
    }

    private void Begin(Link link)
    {
        lock (_lock)
            _link = link;
        link.Receiving = Task.Run(() => ReceiveAllAsync(link));
    }

    private async Task ReceiveAllAsync(Link link)
    {
        try
        {
            while (await ReceiveAsync(link.Socket, CancellationToken.None).ConfigureAwait(false) is { } message)
                Handle(link, message);
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException or JsonException)
        {
        }
        await EndAsync(link).ConfigureAwait(false);
    }

    /// <summary>A change message is applied to the copy before the answers that come after it complete their tasks (G8).</summary>
    private void Handle(Link link, byte[] message)
    {
        using var document = JsonDocument.Parse(message);
        var root = document.RootElement;
        if (root.TryGetProperty("op", out var op) && op.ValueEquals("change"))
        {
            var copy = link.Fresh ?? _copy;
            var change = Wire.ChangeOf(root, _server.Schema, id => copy.Read().Find(id));
            copy.Apply(change);
            if (link.Fresh is not null)
            {
                (_copy, link.Fresh) = (copy, null);   // the old copy is kept until now (G11)
                Interlocked.Exchange(ref _answered, 0);   // the numbers of commits that another connection named need not mean the same
            }
            try
            {
                Changed?.Invoke(this, change);
            }
            catch (Exception)   // the application's own concern
            {
            }
        }
        else if (root.TryGetProperty("id", out var id) && id.TryGetInt64(out var number))
        {
            TaskCompletionSource<JsonElement>? answer;
            lock (link.Lock)
                link.Pending.Remove(number, out answer);
            if (link.Fresh is null && root.TryGetProperty("sequence", out var named) && named.TryGetInt64(out var sequence) && sequence > Interlocked.Read(ref _answered))
                Interlocked.Exchange(ref _answered, sequence);   // only the receiving thread writes it
            answer?.TrySetResult(root.Clone());
        }
    }

    /// <returns>Null: the server closed the WebSocket.</returns>
    private static async Task<byte[]?> ReceiveAsync(WebSocket socket, CancellationToken cancelled)
    {
        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        ValueWebSocketReceiveResult received;
        do
        {
            received = await socket.ReceiveAsync(buffer.GetMemory(16 * 1024), cancelled).ConfigureAwait(false);
            if (received.MessageType == WebSocketMessageType.Close)
                return null;
            buffer.Advance(received.Count);
        }
        while (!received.EndOfMessage);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The requests that the link carried fail, and the connection is made again, unless the token is no longer valid or the connection is disposed.</summary>
    private async Task EndAsync(Link link)
    {
        var status = link.Socket.CloseStatus;
        if (link.Socket.State == WebSocketState.CloseReceived)
        {
            try
            {
                await link.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }
        link.Socket.Abort();
        link.Socket.Dispose();

        var signInAgain = status == (WebSocketCloseStatus)4401;
        var lost = signInAgain ? new ConnectionLost(status, "The token is no longer valid: sign in again.") : new ConnectionLost(status);
        List<TaskCompletionSource<JsonElement>> pending;
        lock (link.Lock)
        {
            link.Ended = lost;
            pending = [.. link.Pending.Values];
            link.Pending.Clear();
        }
        foreach (var answer in pending)
            answer.TrySetException(lost);

        bool again;
        Exception? stopped;
        lock (_lock)
        {
            if (_link != link)
                return;
            _link = null;
            if (_ready.Task.IsCompleted)
                _ready = NewReady();
            if (signInAgain || status == (WebSocketCloseStatus)4400)
                _stopped ??= signInAgain ? lost : new ConnectionLost(status, "The server closed the connection for a message that it could not answer (4400).");
            again = _stopped is null && !_disposed.IsCancellationRequested;
            stopped = _stopped;
        }
        if (!again)
        {
            Stop(stopped ?? new ObjectDisposedException(nameof(StromConnection)));
            if (signInAgain)
                SignInAgain?.Invoke(this, EventArgs.Empty);
            return;
        }
        Lost?.Invoke(this, status);
        _ = ConnectAgainAsync();
    }

    /// <summary>With the same token and parts (G11). The copy is replaced when the first change message arrives.</summary>
    private async Task ConnectAgainAsync()
    {
        while (!_disposed.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_server.ReconnectDelay, _server.Time, _disposed.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            Link link;
            try
            {
                link = await LinkAsync(_disposed.Token).ConfigureAwait(false);
            }
            catch (Refused)   // the token is no longer valid
            {
                Stop(new ConnectionLost((WebSocketCloseStatus)4401, "The token is no longer valid: sign in again."));
                SignInAgain?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (InvalidOperationException e)
            {
                Stop(e);
                return;
            }
            catch (Exception) when (!_disposed.IsCancellationRequested)
            {
                continue;
            }
            catch (Exception)
            {
                return;
            }
            IReadOnlyList<Part>? parts;
            lock (_lock)
                parts = _parts;
            if (parts is not null)
                link.Fresh = new Copy(_server.Schema);
            Begin(link);
            if (parts is not null)
            {
                try
                {
                    await SendOnAsync(link, "follow", w => Wire.WriteParts(w, parts), CancellationToken.None).ConfigureAwait(false);   // answered after the first change message (G8)
                }
                catch (Exception e) when (e is not (ConnectionLost or OperationCanceledException))   // refused: after an upgrade, for example, the Gateway no longer takes these parts, and only the application can choose others
                {
                    Stop(e);
                    try
                    {
                        await link.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        link.Socket.Abort();
                    }
                    return;
                }
                catch (Exception)   // lost again, or cancelled as the Gateway closes the connection: its end makes it again
                {
                    return;
                }
            }
            lock (_lock)
            {
                if (_link == link)
                    _ready.TrySetResult(link);
            }
            return;
        }
    }

    private void Stop(Exception why)
    {
        TaskCompletionSource<Link> ready;
        ITimer? renewal, pings;
        lock (_lock)
        {
            _stopped ??= why;
            (ready, renewal, pings) = (_ready, _renewal, _pings);
        }
        ready.TrySetException(_stopped);
        renewal?.Dispose();
        pings?.Dispose();
    }

    /// <summary>Closes the connection. Requests that have no answer yet fail with <see cref="ConnectionLost"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        Link? link;
        lock (_lock)
        {
            if (_disposed.IsCancellationRequested)
                return;
            link = _link;
        }
        await _disposed.CancelAsync().ConfigureAwait(false);
        Stop(new ObjectDisposedException(nameof(StromConnection)));
        if (link is null)
            return;
        try
        {
            await link.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await link.Receiving.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            link.Socket.Abort();
        }
    }

    private static TaskCompletionSource<Link> NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>One WebSocket of the connection.</summary>
    private sealed class Link(ClientWebSocket socket)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public ClientWebSocket Socket => socket;
        public Lock Lock { get; } = new();
        public Dictionary<long, TaskCompletionSource<JsonElement>> Pending { get; } = [];   // under Lock
        public ConnectionLost? Ended { get; set; }                                         // under Lock
        public Copy? Fresh { get; set; }   // the copy that replaces the old one with the first change message
        public DateTimeOffset Expires { get; init; }   // when the token expires, as the answer to hello gave it
        public Task Receiving { get; set; } = Task.CompletedTask;

        /// <param name="sending">Called once the message is the next to be sent.</param>
        public async Task SendAsync(byte[] message, bool compress, Action? sending = null)
        {
            await _sending.WaitAsync().ConfigureAwait(false);
            try
            {
                sending?.Invoke();
                await socket.SendAsync(message, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage | (compress ? 0 : WebSocketMessageFlags.DisableCompression), CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
