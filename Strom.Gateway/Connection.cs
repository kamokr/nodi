using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace Strom;

/// <summary>The close codes of G11.</summary>
internal static class Codes
{
    public const WebSocketCloseStatus Stopping = WebSocketCloseStatus.EndpointUnavailable;    // 1001
    public const WebSocketCloseStatus TooMuchUnsent = WebSocketCloseStatus.PolicyViolation;  // 1008
    public const WebSocketCloseStatus TooLarge = WebSocketCloseStatus.MessageTooBig;         // 1009
    public const WebSocketCloseStatus Malformed = (WebSocketCloseStatus)4400;
    public const WebSocketCloseStatus NotSignedIn = (WebSocketCloseStatus)4401;
    public const WebSocketCloseStatus TooManyConnections = (WebSocketCloseStatus)4429;
}

/// <summary>
/// One client's WebSocket (G3 to G12). It reads every message as it arrives, runs requests concurrently within the limits, and
/// sends their answers and the follower's change messages over one ordered stream.
/// </summary>
internal sealed class Connection
{
    private static readonly Task Never = new TaskCompletionSource().Task;
    private static readonly byte[] Discarded = new byte[16 * 1024];

    private readonly Gateway _gateway;
    private readonly WebSocket _socket;
    private readonly Lock _lock = new();   // for the fields below; never held while a request, the kernel or a send runs

    // requests (G7, G10)
    private readonly Dictionary<long, Request> _unanswered = [];   // running and waiting
    private readonly LinkedList<Request> _waiting = new();
    private long _waitingBytes;
    private int _running;
    private long _arrivals;
    private long _followed = -1;   // the arrival of the follow whose parts are followed

    // what is sent (G6, G8)
    private readonly Queue<Outgoing> _answers = new();
    private long _unsentBytes;
    private TaskCompletionSource _more = NewSignal();
    private Follower? _follower;

    // the account (G3, G4)
    private Uuid _account;
    private bool _hasHello;
    private string _token = "";
    private ITimer? _helloTimeout, _expiry;

    // the end (G11)
    private volatile bool _closed;
    private WebSocketCloseStatus _code;
    private bool _dropping;   // closed for 1008: no answer is sent any more
    private bool _lost;       // nothing is sent any more
    private readonly TaskCompletionSource _received = NewSignal();   // the client's close frame came, or reading ended
    private readonly TaskCompletionSource _ended = NewSignal();

    public Connection(Gateway gateway, WebSocket socket, IPAddress address) => (_gateway, _socket, Address) = (gateway, socket, address);

    /// <summary>The client's (G2).</summary>
    public IPAddress Address { get; }

    /// <summary>The account for which the connection acts, from its <c>hello</c> on.</summary>
    public Uuid Account
    {
        get { lock (_lock) return _account; }
    }

    /// <summary>Completed when the connection has ended and its requests are cancelled or completing.</summary>
    public Task Ended => _ended.Task;

    /// <summary>The code with which the Gateway closes the connection, once it has decided to.</summary>
    public WebSocketCloseStatus? ClosingWith
    {
        get { lock (_lock) return _closed ? _code : null; }
    }

    private Engine Engine => _gateway.Engine;
    private GatewaySettings Settings => _gateway.Settings;
    private TimeProvider Time => Engine.Time;

    public async Task RunAsync()
    {
        var helloTimeout = Time.CreateTimer(_ => NoHello(), null, Settings.HelloTimeout, Timeout.InfiniteTimeSpan);
        lock (_lock)
            _helloTimeout = helloTimeout;
        var sending = SendAllAsync();
        try
        {
            await ReceiveAllAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (IsLost(e))
        {
        }
        finally
        {
            _received.TrySetResult();
            Lose();
        }
        await sending.ConfigureAwait(false);
        if (_socket.State == WebSocketState.CloseReceived)   // the client closed first, and is answered in kind
        {
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Settings.CloseTimeout, Time).ConfigureAwait(false);
            }
            catch (Exception e) when (IsLost(e))
            {
            }
        }
        ITimer? expiry;
        lock (_lock)
            expiry = _expiry;
        helloTimeout.Dispose();
        expiry?.Dispose();
        _gateway.Forget(this);
        _ended.TrySetResult();
    }

    private static bool IsLost(Exception e) => e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or TimeoutException;

    // ---- reading: every message, as it arrives (G10) ----

    private async Task ReceiveAllAsync()
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        while (true)
        {
            buffer.ResetWrittenCount();
            var tooLarge = false;
            ValueWebSocketReceiveResult received;
            do
            {
                received = await _socket.ReceiveAsync(tooLarge ? Discarded : buffer.GetMemory(4096), CancellationToken.None).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    if (!_closed)
                        Lose();   // the client went away first: as when the connection is lost
                    return;
                }
                if (tooLarge)
                    continue;
                if (buffer.WrittenCount + received.Count > Settings.MaxMessageBytes)
                {
                    tooLarge = true;
                    Close(Codes.TooLarge);
                }
                else
                    buffer.Advance(received.Count);
            }
            while (!received.EndOfMessage);

            if (_closed)
                continue;   // read, and not handled
            if (received.MessageType != WebSocketMessageType.Text)
                Close(Codes.Malformed);
            else
                Handle(buffer.WrittenMemory, Time.GetUtcNow());
            if (buffer.Capacity > 1 << 20)
                buffer = new ArrayBufferWriter<byte>(4096);   // a large message does not keep its room
        }
    }

    private void Handle(ReadOnlyMemory<byte> message, DateTimeOffset arrived)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message);
        }
        catch (JsonException)
        {
            Close(Codes.Malformed);
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            if (!Requests.TryGetId(root, out var id) || IsUnanswered(id))
            {
                Close(Codes.Malformed);   // its answer could not be told apart from another
                return;
            }
            Op op;
            try
            {
                op = Requests.Read(root, Settings, Engine.Schema);
            }
            catch (Refusing refusing)
            {
                Answer(new(Messages.Refusal(id, refusing.Trouble)));
                return;
            }
            bool hasHello;
            lock (_lock)
                hasHello = _hasHello;
            switch (op)
            {
                case HelloRequest when hasHello:
                    Answer(new(Messages.Refusal(id, Trouble.Malformed("The connection has had its hello."))));
                    break;
                case HelloRequest hello:
                    Hello(id, hello);
                    break;
                case not HelloRequest when !hasHello:
                    Answer(new(Messages.Refusal(id, Trouble.Malformed("The connection needs a hello first."))));
                    break;
                case PingRequest:
                    Answer(new(Messages.Answer(id)));
                    break;
                case CancelRequest cancel:
                    Cancel(cancel.Request);
                    Answer(new(Messages.Answer(id)));
                    break;
                default:
                    var record = Settings.Recorded is not null && op is WriteRequest { Form: false } or InvokeRequest { Form: false } ? Records.Of(root, Engine.Schema) : default((string?, string?)?);
                    Schedule(new Request(id, op, message.Length, arrived, ++_arrivals, record));
                    break;
            }
        }
    }

    private bool IsUnanswered(long id)
    {
        lock (_lock)
            return _unanswered.ContainsKey(id);
    }

    // ---- the account (G3, G4) ----

    /// <summary>Handled before the next message is read, so that a client can send requests right after it.</summary>
    private void Hello(long id, HelloRequest hello)
    {
        if (hello.Protocol != Gateway.Protocol && (hello.Protocol != Gateway.Protocol - 1 || hello.Protocol < 1))
        {
            Answer(new(Messages.Refusal(id, Trouble.Malformed(Gateway.Protocol > 1 ? $"The Gateway speaks protocols {Gateway.Protocol - 1} and {Gateway.Protocol}." : $"The Gateway speaks protocol {Gateway.Protocol}."))));
            Close(Codes.Malformed);
            return;
        }
        if (Engine.AccountOf(hello.Token, out var expires) is not { } account)
        {
            Close(Codes.NotSignedIn);
            return;
        }
        lock (_lock)
            (_account, _token) = (account, hello.Token);   // before the Gateway's follower can check the token
        if (!_gateway.Admit(this))
        {
            Close(Codes.TooManyConnections);
            return;
        }
        ITimer? helloTimeout;
        lock (_lock)
            (_hasHello, helloTimeout) = (true, _helloTimeout);
        helloTimeout?.Dispose();
        Expire(expires);
        var seconds = Messages.ExpiresIn(expires, Time.GetUtcNow());
        Answer(new(Messages.Answer(id, w =>
        {
            w.WriteNumber("protocol", hello.Protocol);
            w.WriteString("account", account.ToString());
            w.WriteNumber("expires_in", seconds);
        })));
    }

    private void NoHello()
    {
        bool hasHello;
        lock (_lock)
            hasHello = _hasHello;
        if (!hasHello)
            Close(Codes.Malformed);
    }

    /// <summary>Closes the connection if its token is no longer valid (G3), and otherwise checks it again when it expires.</summary>
    public void CheckToken()
    {
        string token;
        lock (_lock)
        {
            if (_lost || _closed)
                return;
            token = _token;
        }
        if (Engine.AccountOf(token, out var expires) is null)
            Close(Codes.NotSignedIn);
        else
            Expire(expires);
    }

    private void Expire(DateTimeOffset expires)
    {
        var due = expires - Time.GetUtcNow();
        var timer = Time.CreateTimer(_ => CheckToken(), null, due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        ITimer? old;
        lock (_lock)
        {
            if (_lost)
                old = timer;
            else
                (old, _expiry) = (_expiry, timer);
        }
        old?.Dispose();
    }

    // ---- requests (G7, G10) ----

    private void Schedule(Request request)
    {
        bool start, tooMuch = false;
        lock (_lock)
        {
            if (_closed || _lost)
                return;
            start = _running < Settings.MaxRunning;
            if (start)
            {
                _running++;
                _unanswered.Add(request.Id, request);
            }
            else if (_waiting.Count >= Settings.MaxWaiting || _waitingBytes + request.Size > Settings.MaxWaitingBytes)
                tooMuch = Enqueue(new(Messages.Refusal(request.Id, Trouble.TooManyRequests)));
            else
            {
                _unanswered.Add(request.Id, request);
                request.Waiting = _waiting.AddLast(request);
                _waitingBytes += request.Size;
            }
        }
        Sent(tooMuch);
        if (start)
            _ = Task.Run(() => RunAsync(request));
    }

    private void Cancel(long id)
    {
        Request? request;
        var tooMuch = false;
        lock (_lock)
        {
            if (!_unanswered.TryGetValue(id, out request))
                return;
            if (request.Waiting is { } waiting)
            {
                _waiting.Remove(waiting);
                _waitingBytes -= request.Size;
                (request.Waiting, request) = (null, null);
                _unanswered.Remove(id);
                tooMuch = Enqueue(new(Messages.Refusal(id, Trouble.Cancelled)));
            }
        }
        request?.Cancel();
        Sent(tooMuch);
    }

    /// <summary>Runs the request, and then those that wait, in their order.</summary>
    private async Task RunAsync(Request request)
    {
        while (true)
        {
            Outgoing? answer;
            try
            {
                answer = await AnswerAsync(request).ConfigureAwait(false);
            }
            catch (Exception e)   // the Gateway's own fault: the client learns only that the request failed
            {
                Settings.OnFault?.Invoke($"request {request.Id}", e);
                answer = new(Messages.Refusal(request.Id, Trouble.Failed));
            }
            Request? next = null;
            var tooMuch = false;
            lock (_lock)
            {
                _unanswered.Remove(request.Id);
                if (answer is not null)
                    tooMuch = Enqueue(answer);
                if (!_closed && !_lost && _waiting.First is { } first)
                {
                    (next, first.Value.Waiting) = (first.Value, null);
                    _waiting.RemoveFirst();
                    _waitingBytes -= next.Size;
                }
                else
                    _running--;
            }
            Sent(tooMuch);
            if (next is null)
                return;
            request = next;
        }
    }

    /// <returns>Null: there is no answer, because the connection closes for its token.</returns>
    private async Task<Outgoing?> AnswerAsync(Request request)
    {
        var (id, cancelled) = (request.Id, request.Cancelled);
        if (cancelled.IsCancellationRequested)
            return Refused(Trouble.Cancelled);
        try
        {
            switch (request.Op)
            {
                case FollowRequest follow:
                    lock (_lock)
                    {
                        if (request.Arrival > _followed)   // of follows that run at once, the last to arrive is followed
                        {
                            _followed = request.Arrival;
                            if (_follower is null)
                                _follower = Engine.Follow(_account, follow.Parts);
                            else
                                _follower.What = follow.Parts;
                        }
                    }
                    var followed = Engine.Sequence;
                    return Named(Messages.Answer(id, w => w.WriteNumber("sequence", followed)));

                case SearchRequest search:
                    return Search(id, search);

                case WriteRequest { Form: false } write:
                    var sequence = await Engine.DoAsync(s => Apply(s, write.Writes), Account, cancelled).ConfigureAwait(false);
                    Record(request, sequence);
                    return Named(Messages.Answer(id, w => w.WriteNumber("sequence", sequence)));

                case WriteRequest form:
                    return Form(id, form);

                case InvokeRequest { Form: true } actionForm:
                    var shown = Engine.FormOf(Account, actionForm.Node, actionForm.Action, actionForm.Arguments);
                    return new(Messages.Answer(id, w =>
                    {
                        w.WritePropertyName("arguments");
                        w.WriteRawValue(shown.Arguments.ToJson(), skipInputValidation: true);
                        Messages.WriteProblems(w, "problems", shown.Problems);
                    }));

                case InvokeRequest invoke:
                    var before = Engine.FormOf(Account, invoke.Node, invoke.Action, invoke.Arguments);   // what is refused before the handler runs (C1, C2)
                    if (before.Problems.Count > 0)
                        throw new Refused(before.Problems);
                    request.HandlerRuns = true;
                    var answer = await Engine.InvokeAsync(Account, invoke.Node, invoke.Action, invoke.Arguments, cancelled).ConfigureAwait(false);
                    Record(request, answer.Sequence);
                    return Named(Messages.Answer(id, w =>
                    {
                        w.WriteNumber("sequence", answer.Sequence);
                        w.WritePropertyName("results");
                        w.WriteRawValue(answer.Results.ToJson(), skipInputValidation: true);
                    }));

                case RenewRequest:
                    return Renew(id);

                default:
                    throw new InvalidOperationException($"There is no answer to {request.Op}.");
            }
        }
        catch (Refused refused)
        {
            Record(request, null, Trouble.Of(refused.Problems[0]));
            return new(Messages.Refusal(id, refused));
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            Record(request, null, Trouble.Cancelled);
            return Refused(Trouble.Cancelled);
        }
        catch (Failed failed)
        {
            Settings.OnFault?.Invoke($"request {id}", failed);
            Record(request, null, Trouble.Failed);
            return Refused(Trouble.Failed);
        }
        catch (Exception e) when (request.Record is not null)   // the store did not keep the commit
        {
            Settings.OnFault?.Invoke($"request {id}", e);
            Record(request, null, Trouble.Failed);
            return Refused(Trouble.Failed);
        }

        Outgoing Refused(Trouble trouble) => new(Messages.Refusal(id, trouble));
        static Outgoing Named(byte[] bytes) => new(bytes, NamesCommit: true);
    }

    private static void Apply(Scope scope, IReadOnlyList<Written> writes)
    {
        foreach (var write in writes)
            write.Apply(scope);
    }

    private Outgoing Search(long id, SearchRequest search)
    {
        var view = Engine.Read(Account);
        IEnumerable<Node> found;
        if (search.Property is { } property)
        {
            found = search.HasValue ? view.Where(property, search.Value)
                : search.Key is { } key ? view.WhereKey(property, key)
                : view.WhereNode(property, search.Node!.Value);
            if (search.Type is { } type)
            {
                _ = view.OfType(type);   // refuses a type that no module declares
                found = found.Where(n => n.Type.Name == type);
            }
        }
        else
            found = view.OfType(search.Type!);
        var ids = found.Select(n => n.Id).Distinct().Order().Take(Requests.MaxFound + 1).ToList();
        return new(Messages.Answer(id, w =>
        {
            w.WriteNumber("sequence", view.Sequence);
            w.WriteStartArray("nodes");
            foreach (var node in ids.Take(Requests.MaxFound))
                w.WriteStringValue(node.ToString());
            w.WriteEndArray();
            w.WriteBoolean("more", ids.Count > Requests.MaxFound);
        }), NamesCommit: true);
    }

    private Outgoing Form(long id, WriteRequest form)
    {
        var scope = Engine.Begin(Account);
        Apply(scope, form.Writes);
        var problems = scope.Problems();
        var created = form.Writes.OfType<Creating>().Select(c => c.Node).Distinct();
        var facts = created.SelectMany(node => scope.Find(node)?.Facts() ?? []).ToList();
        return new(Messages.Answer(id, w =>
        {
            Messages.WriteFacts(w, "facts", facts);
            Messages.WriteProblems(w, "problems", problems);
        }));
    }

    private Outgoing? Renew(long id)
    {
        string token;
        lock (_lock)
            token = _token;
        if (Engine.Renew(token) is not { } renewed)
        {
            Close(Codes.NotSignedIn);
            return null;
        }
        lock (_lock)
            _token = renewed.Token;
        Expire(renewed.Expires);
        var seconds = Messages.ExpiresIn(renewed.Expires, Time.GetUtcNow());
        return new(Messages.Answer(id, w =>
        {
            w.WriteString("token", renewed.Token);
            w.WriteNumber("expires_in", seconds);
        }), HasToken: true);
    }

    /// <summary>G12.</summary>
    private void Record(Request request, long? sequence, Trouble? refused = null)
    {
        if (request.Record is not var (most, otherwise) || Settings.Recorded is not { } recorded)
            return;
        var whole = sequence is not null || request.HandlerRuns;
        recorded(new RequestRecord(request.Arrived, Account, Address, whole ? most : otherwise, request.Size, sequence, refused?.Why, refused?.Name));
    }

    // ---- sending: answers, and before each that names a commit, a change message (G6, G8) ----

    private void Answer(Outgoing answer)
    {
        bool tooMuch;
        lock (_lock)
            tooMuch = Enqueue(answer);
        Sent(tooMuch);
    }

    /// <summary>Under the lock.</summary>
    /// <returns>Whether more answers wait to be sent than G10 allows.</returns>
    private bool Enqueue(Outgoing answer)
    {
        if (_lost || _dropping)
            return false;
        _answers.Enqueue(answer);
        _unsentBytes += answer.Bytes.Length;
        return _unsentBytes > Settings.MaxUnsentBytes;
    }

    private void Sent(bool tooMuch)
    {
        if (tooMuch)
            Close(Codes.TooMuchUnsent);
        Interlocked.Exchange(ref _more, NewSignal()).TrySetResult();
    }

    private async Task SendAllAsync()
    {
        try
        {
            while (true)
            {
                var more = Volatile.Read(ref _more).Task;   // before looking, so that nothing is missed
                var different = Volatile.Read(ref _follower)?.Different ?? Never;
                Outgoing? answer;
                Follower? follower;
                bool closed, done;
                lock (_lock)
                {
                    if (_lost)
                        return;
                    answer = _answers.TryDequeue(out var first) ? first : null;
                    (follower, closed) = (_follower, _closed);
                    done = answer is null && closed && _running == 0;
                }
                if (answer is not null)
                {
                    if (answer.NamesCommit && follower?.Next() is { } change)
                        await SendAsync(Messages.Change(change), compress: true).ConfigureAwait(false);
                    await SendAsync(answer.Bytes, compress: !answer.HasToken).ConfigureAwait(false);
                    lock (_lock)
                        _unsentBytes -= answer.Bytes.Length;
                    continue;
                }
                if (done)
                    break;
                if (!closed && follower?.Next() is { } next)
                {
                    await SendAsync(Messages.Change(next), compress: true).ConfigureAwait(false);
                    continue;
                }
                await Task.WhenAny(more, different).ConfigureAwait(false);
            }
            WebSocketCloseStatus code;
            lock (_lock)
                code = _code;
            await _socket.CloseOutputAsync(code, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (IsLost(e))
        {
            _socket.Abort();
        }
    }

    private Task SendAsync(byte[] message, bool compress)
        => _socket.SendAsync(message, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage | (compress ? 0 : WebSocketMessageFlags.DisableCompression), CancellationToken.None).AsTask();

    // ---- the end (G11) ----

    /// <summary>
    /// Closes the connection with a code. The requests that wait are cancelled, and so are those that run, where their commits
    /// have not started. The answers of all are sent before the close frame. A connection that has not closed in time is aborted.
    /// </summary>
    public void Close(WebSocketCloseStatus code)
    {
        List<Request> running;
        lock (_lock)
        {
            if (_closed || _lost)
                return;
            (_closed, _code) = (true, code);
            _ = AbortLateAsync();   // its time runs from now on, as soon as the connection is known to close
            if (code == Codes.TooMuchUnsent)
            {
                _dropping = true;   // the client reads none of them
                _answers.Clear();
            }
            foreach (var request in _waiting)
            {
                request.Waiting = null;
                _unanswered.Remove(request.Id);
                Enqueue(new(Messages.Refusal(request.Id, Trouble.Cancelled)));
            }
            _waiting.Clear();
            _waitingBytes = 0;
            running = [.. _unanswered.Values];
        }
        foreach (var request in running)
            request.Cancel();
        Sent(false);
    }

    private async Task AbortLateAsync()
    {
        await Task.Delay(Settings.CloseTimeout, Time).ConfigureAwait(false);
        if (!_received.Task.IsCompleted)
            _socket.Abort();
    }

    /// <summary>The connection is gone: the requests that wait are dropped, and those that run are cancelled where their commits have not started. Nothing more is sent.</summary>
    private void Lose()
    {
        List<Request> running;
        lock (_lock)
        {
            if (_lost)
                return;
            _lost = true;
            foreach (var request in _waiting)
            {
                request.Waiting = null;
                _unanswered.Remove(request.Id);
            }
            _waiting.Clear();
            _waitingBytes = 0;
            _answers.Clear();
            running = [.. _unanswered.Values];
        }
        foreach (var request in running)
            request.Cancel();
        Interlocked.Exchange(ref _more, NewSignal()).TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A request that runs or waits.</summary>
    /// <param name="arrival">Its place in the order in which requests arrived.</param>
    /// <param name="record">What a record holds of it, if it is a write or an invocation: of one that committed or whose handler ran, and of any other.</param>
    private sealed class Request(long id, Op op, int size, DateTimeOffset arrived, long arrival, (string?, string?)? record)
    {
        private readonly CancellationTokenSource _cancel = new();

        public long Id => id;
        public Op Op => op;
        public int Size => size;
        public DateTimeOffset Arrived => arrived;
        public long Arrival => arrival;
        public (string? Most, string? Otherwise)? Record => record;
        public LinkedListNode<Request>? Waiting { get; set; }
        public bool HandlerRuns { get; set; }
        public CancellationToken Cancelled => _cancel.Token;

        public void Cancel()
        {
            try
            {
                _cancel.Cancel();
            }
            catch (AggregateException)   // what the kernel registered is its own concern
            {
            }
        }
    }

    /// <param name="NamesCommit">Before it, the copy reaches the commit (G8).</param>
    /// <param name="HasToken">It is never compressed (G3).</param>
    private sealed record Outgoing(byte[] Bytes, bool NamesCommit = false, bool HasToken = false);
}
