using System.Buffers;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Nodi;

/// <summary>
/// One connection to a server, with a copy of the account's whole view that reads like a view (G5). It reconnects automatically
/// after the connection is lost, with the same token, and renews its token when half of the token's lifetime has passed. The
/// copy's schema comes from the server's description (T5), so an application needs no declarations of its own.
/// </summary>
public sealed partial class NodiConnection : IAsyncDisposable
{
    private readonly NodiServer _server;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _disposed = new();
    private string _token;
    private DateTimeOffset _expires = DateTimeOffset.MinValue;
    private volatile Copy _copy = null!;  // until the first change message, which OpenAsync waits for
    private long _answered;                // the last commit that an answer named: the copy has reached it (G8)
    private long _lastId = -1;
    private Link? _link;                  // null while reconnecting
    private TaskCompletionSource<Link> _ready = NewReady();
    private Exception? _stopped;          // why it accepts no more requests
    private int _ended;                   // 1 once Stopped has been raised
    private ITimer? _renewal, _pings;

    private NodiConnection(NodiServer server, string token)
    {
        (_server, _token, _http) = (server, token, server.NewHttpClient());
        _http.Timeout = Timeout.InfiniteTimeSpan;   // a large file takes as long as it takes
    }

    /// <summary>The account for which the server acts on this connection.</summary>
    public Uuid Account { get; private set; }

    /// <summary>The token that the connection currently uses. It changes when the token is renewed.</summary>
    public string Token
    {
        get { lock (_lock) return _token; }
    }

    /// <summary>The copy as it is now. A later change message does not change what is read here. Its schema is what the server's modules declare.</summary>
    public Reader Copy => _copy.Read();

    /// <summary>The commit that the copy has reached: that of the last change message, or a later one that an answer named, where the commits in between made no difference to the copy (G8).</summary>
    public long Sequence => Math.Max(_copy.Sequence, Interlocked.Read(ref _answered));

    /// <summary>Raised after each change message, once the copy has applied it.</summary>
    public event EventHandler<Change>? Changed;

    /// <summary>Raised after the server has closed the connection because the token is no longer valid (4401). The connection stops: only the application has the password.</summary>
    public event EventHandler? SignInAgain;

    /// <summary>
    /// Raised once when the connection stops for a reason other than <see cref="DisposeAsync"/>: close code 4401, after <see cref="SignInAgain"/>;
    /// close code 4400, because the library itself sent what the Gateway refused; or a description that cannot be read when it connects again.
    /// Every later request fails with the exception that it gives.
    /// </summary>
    public event EventHandler<Exception>? Stopped;

    /// <summary>Raised after the connection is lost, before it reconnects. For tests and status displays.</summary>
    public event EventHandler<WebSocketCloseStatus?>? Lost;

    internal static async Task<NodiConnection> OpenAsync(NodiServer server, string token, CancellationToken cancelled)
    {
        var connection = new NodiConnection(server, token);
        var link = await connection.LinkAsync(cancelled).ConfigureAwait(false);
        lock (connection._lock)
            connection._expires = link.Expires;
        connection.Begin(link);
        try
        {
            await link.First.Task.WaitAsync(cancelled).ConfigureAwait(false);   // the copy holds the whole view (G5)
        }
        catch (Exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        connection._ready.TrySetResult(link);
        connection.RenewIn((link.Expires - server.Time.GetUtcNow()) / 2);
        connection._pings = server.Time.CreateTimer(_ => _ = connection.PingAsync(), null, server.PingInterval, server.PingInterval);
        return connection;
    }

    // ---- requests ----

    /// <summary>Performs writes in one scope for the account, and commits them (S1 to S5).</summary>
    /// <returns>The number of the commit. When the task completes, the copy holds the writes (G8).</returns>
    /// <exception cref="Refused">Nothing was written.</exception>
    /// <exception cref="ConnectionLost">The answer never arrived: the writes may have been committed.</exception>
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

    /// <summary>Invokes an action on a node for the account (C1 to C3).</summary>
    public async Task<Answer> InvokeAsync(Uuid node, NodeAction action, Action<Values>? arguments = null, CancellationToken cancelled = default)
        => await InvokeAsync(node, action.Name, ArgumentsOf(arguments), cancelled).ConfigureAwait(false);

    /// <summary>The same with names and JSON (W9).</summary>
    /// <param name="action">The name of an action of the node's type.</param>
    /// <param name="arguments">A values object: a member for each argument, by its name. An argument that it leaves out gets its initial value.</param>
    public async Task<Answer> InvokeAsync(Uuid node, string action, string? arguments, CancellationToken cancelled = default)
    {
        var answer = await RequestAsync("invoke", InvocationOf(node, action, arguments), cancelled).ConfigureAwait(false);
        var copy = Copy;
        return new Answer(answer.GetProperty("sequence").GetInt64(), Values.FromJson(answer.GetProperty("results").GetRawText(), copy.Schema.FindAction(action)?.Results ?? [], copy.Find));
    }

    /// <summary>What a form for an action shows, and the problems of its arguments. Nothing is changed.</summary>
    public async Task<Form> ActionFormAsync(Uuid node, NodeAction action, Action<Values>? arguments = null, CancellationToken cancelled = default)
        => await ActionFormAsync(node, action.Name, ArgumentsOf(arguments), cancelled).ConfigureAwait(false);

    /// <summary>The same with names and JSON (W9).</summary>
    /// <inheritdoc cref="InvokeAsync(Uuid, string, string?, CancellationToken)"/>
    public async Task<Form> ActionFormAsync(Uuid node, string action, string? arguments, CancellationToken cancelled = default)
    {
        var answer = await RequestAsync("action_form", InvocationOf(node, action, arguments), cancelled).ConfigureAwait(false);
        var copy = Copy;
        return new Form(Values.FromJson(answer.GetProperty("arguments").GetRawText(), copy.Schema.FindAction(action)?.Arguments ?? [], copy.Find), Wire.ProblemsOf(answer.GetProperty("problems")));
    }

    private static string? ArgumentsOf(Action<Values>? arguments)
    {
        if (arguments is null)
            return null;
        var given = new Values();
        arguments(given);
        return given.ToJson(withNothing: true);
    }

    private static Action<Utf8JsonWriter> InvocationOf(Uuid node, string action, string? arguments)
    {
        var json = arguments is null ? null : Wire.Checked(arguments);
        return w =>
        {
            w.WriteString("node", node.ToString());
            w.WriteString("action", action);
            if (json is not null)
            {
                w.WritePropertyName("arguments");
                w.WriteRawValue(json, skipInputValidation: true);
            }
        };
    }

    /// <summary>Reads the audit log about the nodes on which the account holds <c>Nodi.Audit</c>, newest entries first (Audit's E9). Each page is requested when it is needed, and can hold fewer entries than the search asks for, or none, although more follow.</summary>
    /// <exception cref="Refused">The account holds the permission on no node, or the search ended with an earlier connection or was forgotten for newer ones (<c>Nodi.NoSearch</c>).</exception>
    public async IAsyncEnumerable<LogPage> ReadLogAsync(LogSearch search, [EnumeratorCancellation] CancellationToken cancelled = default)
    {
        string? id = null;
        do
        {
            var answer = await RequestAsync("log", w => Wire.WriteSearch(w, id, search), cancelled).ConfigureAwait(false);
            yield return new LogPage([.. answer.GetProperty("entries").EnumerateArray().Select(e => LogEntry.FromJson(e.GetRawText()))], Wire.FactsOf(answer.GetProperty("removed")));
            id = answer.GetProperty("search").GetString();
        }
        while (id is not null);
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
            RenewIn(_server.ReconnectDelay);   // lost in transit: renewed again on the next connection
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
            link.Socket.Abort();   // treated as lost; it reconnects
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Waits while the connection reconnects, and then sends the request on it.</summary>
    private async Task<JsonElement> RequestAsync(string op, Action<Utf8JsonWriter>? fields, CancellationToken cancelled)
    {
        Task<Link> ready;
        lock (_lock)
            ready = _stopped is { } stopped ? Task.FromException<Link>(stopped) : _ready.Task;
        var link = await ready.WaitAsync(cancelled).ConfigureAwait(false);
        return await SendOnAsync(link, op, fields, cancelled).ConfigureAwait(false);
    }

    /// <exception cref="ConnectionLost">The link ended before the answer arrived.</exception>
    private async Task<JsonElement> SendOnAsync(Link link, string op, Action<Utf8JsonWriter>? fields, CancellationToken cancelled)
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
            await link.SendAsync(Wire.Request(id, op, fields), compress: true).ConfigureAwait(false);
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

    /// <summary>Opens a WebSocket, authenticates it with <c>hello</c> (G3), and requests the server's description (T5), from which the new copy gets its schema.</summary>
    /// <exception cref="Refused"><c>Nodi.NotSignedIn</c>: the token is not valid.</exception>
    /// <exception cref="ConnectionLost">The server could not be reached, or closed the connection.</exception>
    /// <exception cref="InvalidOperationException">The description could not be read.</exception>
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
            using var document = await NextAsync().ConfigureAwait(false);
            var answer = document.RootElement;
            if (answer.TryGetProperty("refused", out _))
                throw Wire.Refusal(answer, cancelled);
            Account = Uuid.Parse(answer.GetProperty("account").GetString()!);
            var expires = _server.Time.GetUtcNow() + TimeSpan.FromSeconds(answer.GetProperty("expires_in").GetInt64());
            _lastId = Math.Max(_lastId, 0);

            var describe = Interlocked.Increment(ref _lastId);
            await socket.SendAsync(Wire.Request(describe, "describe", null), WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, cancelled).ConfigureAwait(false);
            List<JsonDocument> before = [];   // change messages, which wait for the copy
            while (true)
            {
                var message = await NextAsync().ConfigureAwait(false);
                if (message.RootElement.TryGetProperty("id", out var id) && id.TryGetInt64(out var number) && number == describe)
                {
                    using (message)
                        return new Link(socket, SchemaOf(message.RootElement, cancelled), before) { Expires = expires };
                }
                before.Add(message);
            }
        }
        catch (Exception e)
        {
            socket.Abort();
            socket.Dispose();
            if (e is WebSocketException or IOException or HttpRequestException)
                throw new ConnectionLost(null, $"The server could not be reached: {e.Message}");
            throw;
        }

        async Task<JsonDocument> NextAsync()
            => await ReceiveAsync(socket, cancelled).ConfigureAwait(false) is { } message ? Wire.Parse(message)
                : socket.CloseStatus == (WebSocketCloseStatus)4401 ? throw new Refused([new Problem(Why.Forbidden, "Nodi.NotSignedIn", "The token is not valid.")])
                : throw new ConnectionLost(socket.CloseStatus, $"The server closed the connection ({(int?)socket.CloseStatus}).");
    }

    /// <summary>The schema that the answer to <c>describe</c> describes: that of the copy so far, if the server still has the same modules.</summary>
    private Schema SchemaOf(JsonElement answer, CancellationToken cancelled)
    {
        try
        {
            if (answer.TryGetProperty("refused", out _))
                throw Wire.Refusal(answer, cancelled);
            var description = answer.GetProperty("description").GetRawText();
            return _copy?.Read().Schema is { } known && known.ToJson() == description ? known : Schema.FromJson(description);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"The server's description of its modules could not be read: {e.Message}", e);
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
            foreach (var message in link.Before)
                Handle(link, message);
            while (await ReceiveAsync(link.Socket, CancellationToken.None).ConfigureAwait(false) is { } message)
                Handle(link, Wire.Parse(message));
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException or JsonException)
        {
        }
        await EndAsync(link).ConfigureAwait(false);
    }

    /// <summary>A change message is applied to the copy before the answers that come after it complete their tasks (G8).</summary>
    private void Handle(Link link, JsonDocument message)
    {
        using var document = message;
        var root = document.RootElement;
        if (root.TryGetProperty("op", out var op) && op.ValueEquals("change"))
        {
            var copy = link.Fresh ?? _copy;
            var change = Wire.ChangeOf(root, copy);
            copy.Apply(change);
            if (link.Fresh is not null)
            {
                (_copy, link.Fresh) = (copy, null);   // the old copy is retained until now (G11)
                Interlocked.Exchange(ref _answered, 0);   // the numbers of commits that another connection named do not necessarily mean the same
            }
            link.First.TrySetResult();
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

    /// <summary>The requests that the link carried fail, and the connection reconnects, unless the token is no longer valid or the connection is disposed.</summary>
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
        link.First.TrySetException(lost);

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
                _stopped ??= signInAgain ? lost : new ConnectionLost(status, "The server closed the connection because of a message that it could not answer (4400).");
            again = _stopped is null && !_disposed.IsCancellationRequested;
            stopped = _stopped;
        }
        if (!again)
        {
            End(stopped ?? new ObjectDisposedException(nameof(NodiConnection)), signInAgain);
            return;
        }
        Lost?.Invoke(this, status);
        _ = ConnectAgainAsync();
    }

    /// <summary>With the same token (G11). The copy is replaced when the first change message arrives.</summary>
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
                End(new ConnectionLost((WebSocketCloseStatus)4401, "The token is no longer valid: sign in again."), signInAgain: true);
                return;
            }
            catch (InvalidOperationException e)   // the description cannot be read
            {
                End(e, signInAgain: false);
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
            Begin(link);
            try
            {
                await link.First.Task.ConfigureAwait(false);   // requests wait for the new copy, as they did on the first connection
            }
            catch (Exception)   // lost again: when the link ends, it reconnects again
            {
                return;
            }
            lock (_lock)
            {
                if (_link == link)
                    _ready.TrySetResult(link);
            }
            return;
        }
    }

    /// <summary>Stops, and says so once, unless the application has closed the connection meanwhile.</summary>
    private void End(Exception why, bool signInAgain)
    {
        Stop(why);
        Exception stopped;
        lock (_lock)
            stopped = _stopped!;
        if (stopped is ObjectDisposedException || Interlocked.Exchange(ref _ended, 1) == 1)
            return;
        if (signInAgain)
            SignInAgain?.Invoke(this, EventArgs.Empty);
        Stopped?.Invoke(this, stopped);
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

    /// <summary>Closes the connection. Requests that have no answer yet fail with <see cref="ConnectionLost"/>, and uploads and downloads that have none with <see cref="ObjectDisposedException"/>.</summary>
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
        Stop(new ObjectDisposedException(nameof(NodiConnection)));
        _http.Dispose();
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
    /// <param name="schema">What the server at its other end declares.</param>
    /// <param name="before">The change messages that arrived before the description.</param>
    private sealed class Link(ClientWebSocket socket, Schema schema, IReadOnlyList<JsonDocument> before)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public ClientWebSocket Socket => socket;
        public IReadOnlyList<JsonDocument> Before => before;
        public Lock Lock { get; } = new();
        public Dictionary<long, TaskCompletionSource<JsonElement>> Pending { get; } = [];   // under Lock
        public ConnectionLost? Ended { get; set; }                                         // under Lock
        public Copy? Fresh { get; set; } = new(schema);   // the copy that replaces the old one with the first change message
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);   // completed once it has replaced it
        public DateTimeOffset Expires { get; init; }   // when the token expires, as the answer to hello gave it
        public Task Receiving { get; set; } = Task.CompletedTask;

        public async Task SendAsync(byte[] message, bool compress)
        {
            await _sending.WaitAsync().ConfigureAwait(false);
            try
            {
                await socket.SendAsync(message, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage | (compress ? 0 : WebSocketMessageFlags.DisableCompression), CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
