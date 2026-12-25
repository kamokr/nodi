using System.Globalization;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nodi.GuiConsole;

/// <summary>Where a session is.</summary>
public enum SessionState
{
    /// <summary>No account is signed in.</summary>
    SignedOut,

    /// <summary>Signing in, and connecting until the copy holds the account's whole view.</summary>
    SigningIn,

    /// <summary>Connected: the copy follows the account's view.</summary>
    Connected,

    /// <summary>The connection was lost. The copy is kept until the library has connected again.</summary>
    Reconnecting,
}

/// <summary>A change message that the copy has applied.</summary>
/// <param name="Change">The change message.</param>
/// <param name="NewCopy">Whether it was the first on a new connection, which replaced the copy (G11). It then holds the account's whole view, and says nothing about what is gone.</param>
public sealed record CopyChangedEventArgs(Change Change, bool NewCopy);

/// <summary>
/// One account's session with one server: signing in, the connection with its copy, and the way back to signing in when the token
/// is no longer valid. The views show the session that they are given, so an application can share one session among its views.
/// </summary>
/// <remarks>
/// It raises its events and changes its properties on the synchronization context of the thread that created it, which for an
/// application is its UI thread. Without one, it does so on the thread where they happen.
/// </remarks>
public sealed class ConsoleSession : ObservableObject, IAsyncDisposable
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private SessionState _state;
    private NodiConnection? _connection;
    private Uri? _address;
    private string? _login;
    private string? _message;
    private DateTimeOffset? _retryAt;

    /// <summary>Where the session is.</summary>
    public SessionState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    /// <summary>The connection while the session is connected or reconnecting, and null otherwise.</summary>
    public NodiConnection? Connection
    {
        get => _connection;
        private set => SetProperty(ref _connection, value);
    }

    /// <summary>The address of the server that the session signed in to last, or tried to. An application can set it, such as from its settings, so that the sign-in view shows it.</summary>
    public Uri? Address
    {
        get => _address;
        set => SetProperty(ref _address, value);
    }

    /// <summary>The login with which the session signed in last, or tried to. An application can set it, as <see cref="Address"/>.</summary>
    public string? Login
    {
        get => _login;
        set => SetProperty(ref _login, value);
    }

    /// <summary>Why the last attempt to sign in failed, or why the session was signed out. Null: there is nothing to say.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>When the server accepts another attempt, after it refused attempts for a while (<c>Nodi.Throttled</c>, <c>Nodi.Busy</c>). Null: at any time.</summary>
    public DateTimeOffset? RetryAt
    {
        get => _retryAt;
        private set => SetProperty(ref _retryAt, value);
    }

    /// <summary>The clock of <see cref="RetryAt"/>.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Raised after the copy has applied a change message, including the first one on a new connection, which replaces the copy.</summary>
    public event EventHandler<CopyChangedEventArgs>? Changed;

    /// <summary>Signs in with a login and a password, and connects. The session must be signed out.</summary>
    /// <returns>Whether it is connected. If not, <see cref="Message"/> says why.</returns>
    /// <exception cref="InvalidOperationException">The session is not signed out.</exception>
    public async Task<bool> SignInAsync(NodiServer server, string login, string password, CancellationToken cancelled = default)
    {
        if (State != SessionState.SignedOut)
            throw new InvalidOperationException("The session is not signed out.");
        (Address, Login, Message, RetryAt) = (server.Address, login, null, null);
        State = SessionState.SigningIn;
        NodiConnection connection;
        try
        {
            var signedIn = await NodiClient.SignInAsync(server, login, password, cancelled);
            connection = await NodiClient.ConnectAsync(server, signedIn.Token, cancelled);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            State = SessionState.SignedOut;
            throw;
        }
        catch (Exception e)
        {
            if (e is Refused { RetryAfter: { } after })
                RetryAt = Time.GetUtcNow() + after;
            Message = MessageOf(e);
            State = SessionState.SignedOut;
            return false;
        }
        connection.Lost += OnLost;
        connection.Changed += OnChanged;
        connection.Stopped += OnStopped;
        Connection = connection;
        State = SessionState.Connected;
        return true;
    }

    /// <summary>Closes the connection. The session keeps <see cref="Address"/> and <see cref="Login"/>.</summary>
    public async Task SignOutAsync()
    {
        await CloseAsync();
        (Message, RetryAt) = (null, null);
        State = SessionState.SignedOut;
    }

    /// <summary>Signs out.</summary>
    public async ValueTask DisposeAsync() => await SignOutAsync();

    /// <summary>The address of a server from the host and the port that a user typed: <c>https://</c>, the host and the port, and a slash, below which the Gateway's endpoints are. The Gateway serves clients only over HTTPS (G1).</summary>
    /// <param name="host">A host name or an IP address. An IPv6 address can be typed with or without brackets.</param>
    /// <param name="port">A number from 1 to 65535.</param>
    /// <returns>Null: the host is no host name or IP address, or the port is no such number.</returns>
    public static Uri? AddressOf(string? host, string? port)
        => HostOf(host) is { } name && PortOf(port) is { } number ? new UriBuilder(Uri.UriSchemeHttps, name, number, "/").Uri : null;

    /// <summary>The server to sign in to at an address: the one that the application provides, or, if it provides none for any address, one whose certificate the operating system validates.</summary>
    /// <param name="serverFor">What <see cref="SignInView.ServerFor"/> holds.</param>
    /// <returns>No server: nothing is sent to the address. The problem then says why, or is null if the user needs no reason.</returns>
    internal static async Task<(NodiServer? Server, string? Problem)> ServerAtAsync(Uri address, Func<Uri, Task<(NodiServer? Server, string? Problem)>>? serverFor)
    {
        if (serverFor is null)
            return (new NodiServer(address), null);
        try
        {
            var (server, problem) = await serverFor(address);
            return (server, server is null ? problem : null);
        }
        catch (Exception e)
        {
            return (null, MessageOf(e));
        }
    }

    /// <summary>The host name or IP address that a user typed, without spaces around it and without the brackets of an IPv6 address.</summary>
    /// <returns>Null: it is neither.</returns>
    internal static string? HostOf(string? typed)
    {
        var host = typed?.Trim() ?? "";
        if (host.Length > 2 && host[0] == '[' && host[^1] == ']')
            host = host[1..^1];
        return Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6 ? host : null;
    }

    /// <summary>The port that a user typed: digits only, from 1 to 65535.</summary>
    /// <returns>Null: it is no such number.</returns>
    internal static int? PortOf(string? typed)
        => int.TryParse(typed?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    /// <summary>The host and the port of a server's address, as the sign-in view shows them.</summary>
    internal static (string Host, string Port) FieldsOf(Uri address)
        => (address.HostNameType == UriHostNameType.IPv6 ? address.Host.Trim('[', ']') : address.Host, address.Port.ToString(CultureInfo.InvariantCulture));

    /// <summary>What to tell the user about a failed attempt.</summary>
    private static string MessageOf(Exception e) => e switch
    {
        Refused refused => refused.Message,   // the server's own texts, in English
        HttpRequestException { InnerException: AuthenticationException certificate } => string.Format(Strings.CertificateNotTrusted, certificate.Message),
        HttpRequestException http => string.Format(Strings.ServerUnreachable, http.Message),
        ConnectionLost or InvalidOperationException => e.Message,
        JsonException or KeyNotFoundException => Strings.NotAServer,
        _ => string.Format(Strings.SignInFailed, e.Message),
    };

    private async Task CloseAsync()
    {
        var connection = Connection;
        if (connection is null)
            return;
        connection.Lost -= OnLost;
        connection.Changed -= OnChanged;
        connection.Stopped -= OnStopped;
        Connection = null;
        await connection.DisposeAsync();
    }

    private void OnLost(object? sender, WebSocketCloseStatus? status) => OnContext(() =>
    {
        if (sender == Connection && State == SessionState.Connected)
            State = SessionState.Reconnecting;
    });

    private void OnChanged(object? sender, Change change) => OnContext(() =>
    {
        if (sender != Connection)
            return;
        var newCopy = State == SessionState.Reconnecting;
        if (newCopy)
            State = SessionState.Connected;   // the first change message on the new connection has replaced the copy
        Changed?.Invoke(this, new CopyChangedEventArgs(change, newCopy));
    });

    /// <summary>
    /// The connection has stopped for good: because the token is no longer valid, and only the user has the password; or for a reason
    /// that connecting again would not mend. The session is signed out, and says why.
    /// </summary>
    private void OnStopped(object? sender, Exception why) => OnContext(async () =>
    {
        if (sender != Connection)
            return;
        await CloseAsync();
        (Message, RetryAt) = (why is ConnectionLost { CloseStatus: (WebSocketCloseStatus)4401 } ? Strings.SessionEnded : string.Format(Strings.ConnectionStopped, why.Message), null);
        State = SessionState.SignedOut;
    });

    /// <summary>Runs on the session's synchronization context, or at once if it has none.</summary>
    private void OnContext(Action action)
    {
        if (_context is null || SynchronizationContext.Current == _context)
            action();
        else
            _context.Post(_ => action(), null);
    }
}
