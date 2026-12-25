using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebSockets;

namespace Nodi;

/// <summary>
/// The component of the server that clients connect to: it serves the endpoints (G1), maintains the connections (G3 to G12),
/// and closes those whose tokens are no longer valid. It authorizes nothing itself: the kernel does all the work for the
/// connection's account.
/// </summary>
public sealed partial class Gateway : IAsyncDisposable
{
    /// <summary>The version of the protocol that this Gateway speaks (G3).</summary>
    public const int Protocol = 1;

    /// <summary>The maximum size of the body of <c>POST /sign-in</c>, in bytes.</summary>
    public const int MaxSignInBytes = 16 * 1024;

    private readonly Lock _lock = new();
    private readonly HashSet<Connection> _all = [];
    private readonly Dictionary<Uuid, HashSet<Connection>> _byAccount = [];
    private bool _admits, _stopped;

    // the follower that watches the accounts with connections (G3)
    private readonly CancellationTokenSource _stopping = new();
    private TaskCompletionSource _admitting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private HashSet<Uuid> _admitted = [];   // accounts with connections admitted since the watcher last looked
    private Task _watching = Task.CompletedTask;

    /// <summary>A Gateway for the engine. It admits clients from <see cref="Start"/>.</summary>
    public Gateway(Engine engine, GatewaySettings? settings = null) => (Engine, Settings) = (engine, settings ?? new());

    /// <summary>The engine whose clients it serves.</summary>
    public Engine Engine { get; }
    /// <summary>Its settings.</summary>
    public GatewaySettings Settings { get; }

    /// <summary>Whether the Gateway admits clients: from <see cref="Start"/> until <see cref="StopAsync"/>.</summary>
    public bool Admits
    {
        get { lock (_lock) return _admits; }
    }

    /// <summary>The number of open connections, with and without <c>hello</c>.</summary>
    public int Connections
    {
        get { lock (_lock) return _all.Count; }
    }

    /// <summary>The codes with which the open connections are closing, null for those that are not: for tests.</summary>
    internal List<WebSocketCloseStatus?> Closing
    {
        get
        {
            List<Connection> all;
            lock (_lock)
                all = [.. _all];
            return [.. all.Select(c => c.ClosingWith)];
        }
    }

    /// <summary>Starts admitting clients.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_admits || _stopped)
                return;
            _admits = true;
        }
        _watching = Task.Run(WatchAsync);
    }

    /// <summary>Stops admitting clients, and closes every connection with 1001 after the answers to its requests, cancelling those whose commits have not started (G11). It also cancels the uploads and downloads that are running (H8).</summary>
    public async Task StopAsync()
    {
        List<Connection> all;
        lock (_lock)
        {
            (_admits, _stopped) = (false, true);
            all = [.. _all];
            if (_transfers == 0)
                _noTransfers.TrySetResult();
        }
        foreach (var connection in all)
            connection.Close(Codes.Stopping);
        await _stoppingFiles.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll([_noTransfers.Task, .. all.Select(c => c.Ended)]).ConfigureAwait(false);
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _watching.ConfigureAwait(false);
    }

    /// <summary>Stops it, as <see cref="StopAsync"/> does.</summary>
    public ValueTask DisposeAsync() => new(StopAsync());

    // ---- the connections of accounts (G3, G10) ----

    /// <summary>After a successful <c>hello</c>.</summary>
    /// <returns>Whether the account has room for another connection.</returns>
    internal bool Admit(Connection connection)
    {
        lock (_lock)
        {
            if (!_byAccount.TryGetValue(connection.Account, out var connections))
                _byAccount[connection.Account] = connections = [];
            if (connections.Count >= Settings.MaxConnections)
                return false;
            connections.Add(connection);
            _admitted.Add(connection.Account);
        }
        Interlocked.Exchange(ref _admitting, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        return true;
    }

    internal void Forget(Connection connection)
    {
        lock (_lock)
        {
            _all.Remove(connection);
            if (_byAccount.TryGetValue(connection.Account, out var connections) && connections.Remove(connection) && connections.Count == 0)
                _byAccount.Remove(connection.Account);
        }
    }

    /// <summary>
    /// Follows the whole world as the server, and checks the tokens of an account's connections when a commit changes its
    /// <c>Nodi.Password</c> or <c>Nodi.Enabled</c>, or may have deleted it (G3). It also checks the token of each connection
    /// that is admitted, in case a commit invalidated it between <c>hello</c> and the admission.
    /// </summary>
    private async Task WatchAsync()
    {
        var watcher = Engine.Follow(null);
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                var (different, admitting) = (watcher.Different, Volatile.Read(ref _admitting).Task);   // before looking, so that nothing is missed
                HashSet<Uuid> accounts;
                lock (_lock)
                    (accounts, _admitted) = (_admitted, []);
                if (watcher.Next() is { } change)
                {
                    if (change.Gone.Count > 0)   // a node that is no longer there takes the accounts under it, which the change does not list
                    {
                        lock (_lock)
                            accounts.UnionWith(_byAccount.Keys);
                    }
                    accounts.UnionWith(change.Facts.Where(f => f.Property == Core.Password.Name || f.Property == Core.Enabled.Name).Select(f => f.Node));
                }
                else if (accounts.Count == 0)
                {
                    await Task.WhenAny(different, admitting).WaitAsync(_stopping.Token).ConfigureAwait(false);
                    continue;
                }
                Check(accounts);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Settings.OnFault?.Invoke("the follower of accounts", e);
        }
    }

    private void Check(IReadOnlySet<Uuid> accounts)
    {
        List<Connection> touched;
        lock (_lock)
            touched = [.. accounts.SelectMany(a => _byAccount.TryGetValue(a, out var connections) ? connections : [])];
        foreach (var connection in touched)
            connection.CheckToken();
    }

    // ---- the endpoints (G1, G2) ----

    /// <summary><c>POST /sign-in</c>.</summary>
    public async Task SignInAsync(HttpContext context)
    {
        if (!IsSecure(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        var address = ClientAddress(context);
        var body = await ReadBodyAsync(context.Request, MaxSignInBytes).ConfigureAwait(false);
        if (body is null)
        {
            await RespondAsync(context, StatusCodes.Status413PayloadTooLarge, Messages.Refusal(null, Trouble.Malformed($"The body is at most {MaxSignInBytes / 1024} KiB."))).ConfigureAwait(false);
            return;
        }
        if (!TryReadSignIn(body, out var login, out var password))
        {
            await RespondAsync(context, StatusCodes.Status400BadRequest, Messages.Refusal(null, Trouble.Malformed("The body is a JSON object with exactly two string members, login and password."))).ConfigureAwait(false);
            return;
        }
        try
        {
            var signedIn = await Engine.SignInAsync(login, password, address).ConfigureAwait(false);
            var seconds = Messages.ExpiresIn(signedIn.Expires, Engine.Time.GetUtcNow());
            await RespondAsync(context, StatusCodes.Status200OK, Messages.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("token", signedIn.Token);
                w.WriteNumber("expires_in", seconds);
                w.WriteEndObject();
            })).ConfigureAwait(false);
        }
        catch (Refused refused)
        {
            var status = refused.Problems[0].Name switch
            {
                "Nodi.Throttled" => StatusCodes.Status429TooManyRequests,
                "Nodi.Busy" => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status401Unauthorized,
            };
            if (refused.RetryAfter is { } after)
                context.Response.Headers.RetryAfter = Messages.Seconds(after).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await RespondAsync(context, status, Messages.Refusal(null, refused)).ConfigureAwait(false);
        }
    }

    /// <summary><c>GET /health</c>.</summary>
    public Task HealthAsync(HttpContext context)
    {
        context.Response.StatusCode = !IsSecure(context) ? StatusCodes.Status403Forbidden : Admits ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
        return Task.CompletedTask;
    }

    /// <summary><c>GET /connect</c>: accepts every upgrade; <c>hello</c> authenticates the connection (G3).</summary>
    public async Task ConnectAsync(HttpContext context)
    {
        if (!IsSecure(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!Admits)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        var address = ClientAddress(context);
        using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            DangerousEnableCompression = true,
            KeepAliveInterval = Settings.PingInterval,
            KeepAliveTimeout = Settings.SilenceTimeout - Settings.PingInterval,
        }).ConfigureAwait(false);
        var connection = new Connection(this, socket, address);
        bool admits;
        lock (_lock)
        {
            _all.Add(connection);
            admits = _admits;
        }
        if (!admits)
            connection.Close(Codes.Stopping);
        await connection.RunAsync().ConfigureAwait(false);
    }

    private bool IsTrusted(IPAddress address) => Settings.TrustedProxies.Any(p => p.Contains(address));

    /// <summary>G1: over TLS, or from a trusted proxy that terminates it.</summary>
    private bool IsSecure(HttpContext context) => context.Request.IsHttps || IsTrusted(Normalized(context.Connection.RemoteIpAddress));

    /// <summary>G2.</summary>
    internal IPAddress ClientAddress(HttpContext context)
    {
        var address = Normalized(context.Connection.RemoteIpAddress);
        if (!IsTrusted(address))
            return address;
        var forwarded = context.Request.Headers["X-Forwarded-For"].SelectMany(v => (v ?? "").Split(',')).Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        for (var i = forwarded.Count - 1; i >= 0; i--)
        {
            if (!TryParse(forwarded[i], out var entry))
                break;   // not an IP address: the last one reached applies
            address = entry;
            if (!IsTrusted(entry))
                break;
        }
        return address;
    }

    private static bool TryParse(string entry, out IPAddress address)
    {
        if (IPAddress.TryParse(entry, out var parsed) || IPEndPoint.TryParse(entry, out var endPoint) && (parsed = endPoint.Address) is not null)
        {
            address = Normalized(parsed);
            return true;
        }
        address = IPAddress.None;
        return false;
    }

    private static IPAddress Normalized(IPAddress? address) => address is null ? IPAddress.None : address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <returns>Null: the body is larger than <paramref name="most"/> bytes.</returns>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int most)
    {
        if (request.ContentLength > most)
            return null;
        var body = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > most)
                return null;
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    private static bool TryReadSignIn(byte[] body, out string login, out string password)
    {
        (login, password) = ("", "");
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var (hasLogin, hasPassword) = (false, false);
            foreach (var member in document.RootElement.EnumerateObject())
            {
                if (member.Value.ValueKind != JsonValueKind.String)
                    return false;
                if (member.Name == "login" && !hasLogin)
                    (login, hasLogin) = (member.Value.GetString()!, true);
                else if (member.Name == "password" && !hasPassword)
                    (password, hasPassword) = (member.Value.GetString()!, true);
                else
                    return false;
            }
            return hasLogin && hasPassword;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task RespondAsync(HttpContext context, int status, byte[] json)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength = json.Length;
        await context.Response.Body.WriteAsync(json).ConfigureAwait(false);
    }
}

/// <summary>Serves a Gateway in an ASP.NET Core application that does not use <c>Nodi.Hosting</c>.</summary>
public static class GatewayExtensions
{
    /// <summary>
    /// Serves the Gateway's endpoints in the app (G1). The Gateway admits clients once the app has started, and closes its
    /// connections when the app stops.
    /// </summary>
    public static Gateway MapGateway(this WebApplication app, Engine engine, GatewaySettings? settings = null)
    {
        var gateway = new Gateway(engine, settings);
        app.UseWebSockets();
        app.MapPost("/sign-in", (RequestDelegate)gateway.SignInAsync);
        app.MapGet("/health", (RequestDelegate)gateway.HealthAsync);
        app.MapPost(Gateway.FilesRoute, (RequestDelegate)gateway.UploadAsync);
        app.MapGet(Gateway.FilesRoute, (RequestDelegate)gateway.DownloadAsync);
        app.Map("/connect", (RequestDelegate)gateway.ConnectAsync);   // any method: over HTTP/2, an upgrade is a CONNECT
        app.Lifetime.ApplicationStarted.Register(gateway.Start);
        app.Lifetime.ApplicationStopping.Register(() => _ = gateway.StopAsync());
        return gateway;
    }
}
