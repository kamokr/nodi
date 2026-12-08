using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;

namespace Strom;

/// <summary>A server that clients connect to, and how they connect to it.</summary>
/// <param name="Address">The address of its Gateway, such as <c>https://strom.example.com/</c>.</param>
/// <param name="Schema">Made from the same modules as the server's, so that the copy reads as the server's views do.</param>
public sealed record StromServer(Uri Address, Schema Schema)
{
    /// <summary>Checks the server's certificate instead of the system. Null: the system checks it.</summary>
    public Func<X509Certificate?, X509Chain?, SslPolicyErrors, bool>? CertificateValidation { get; init; }

    /// <summary>Between the <c>ping</c> requests by which a connection notices that it is lost (G11).</summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long the answer to a <c>ping</c> may take before the connection is taken for lost.</summary>
    public TimeSpan PingTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Before each attempt to connect again.</summary>
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Whether messages may be compressed (permessage-deflate). <c>hello</c> never is (G3).</summary>
    public bool Compression { get; init; } = true;

    /// <summary>The client's clock, by which tokens are renewed, pings are sent and connections are made again.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    internal Uri SignInAddress => new(Address, "sign-in");

    internal Uri ConnectAddress => new UriBuilder(new Uri(Address, "connect")) { Scheme = Address.Scheme == Uri.UriSchemeHttp ? "ws" : "wss" }.Uri;

    internal ClientWebSocket NewSocket()
    {
        var socket = new ClientWebSocket();
        if (Compression)
            socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
        if (CertificateValidation is { } validate)
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, chain, errors) => validate(certificate, chain, errors);
        return socket;
    }

    internal HttpClient NewHttpClient()
    {
        var handler = new SocketsHttpHandler();
        if (CertificateValidation is { } validate)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) => validate(certificate, chain, errors);
        return new HttpClient(handler);
    }
}

/// <summary>Signs in to a server, and connects to it.</summary>
public static class StromClient
{
    /// <summary><c>POST /sign-in</c> (G1): a token for the account whose login and password these are.</summary>
    /// <exception cref="Refused"><c>Strom.NotSignedIn</c>, whatever is wrong; or <c>Strom.Throttled</c> or <c>Strom.Busy</c>, with when to try again.</exception>
    public static async Task<SignedIn> SignInAsync(StromServer server, string login, string password, CancellationToken cancelled = default)
    {
        using var http = server.NewHttpClient();
        var body = Wire.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("login", login);
            w.WriteString("password", password);
            w.WriteEndObject();
        });
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");
        using var response = await http.PostAsync(server.SignInAddress, content, cancelled).ConfigureAwait(false);
        var json = await response.Content.ReadAsByteArrayAsync(cancelled).ConfigureAwait(false);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var answer = document.RootElement;
        if (!response.IsSuccessStatusCode)
            throw Wire.Refusal(answer, cancelled);
        var expiresIn = TimeSpan.FromSeconds(answer.GetProperty("expires_in").GetInt64());
        return new SignedIn(answer.GetProperty("token").GetString()!, server.Time.GetUtcNow() + expiresIn);
    }

    /// <summary><c>GET /connect</c>, and then <c>hello</c> with the token (G3).</summary>
    /// <exception cref="Refused"><c>Strom.NotSignedIn</c>: the token is not valid.</exception>
    /// <exception cref="ConnectionLost">The server could not be reached, or closed the connection.</exception>
    public static Task<StromConnection> ConnectAsync(StromServer server, string token, CancellationToken cancelled = default)
        => StromConnection.OpenAsync(server, token, cancelled);
}

/// <summary>Thrown for a request whose answer never came, because the connection was lost or closed first (G11). It may or may not have been done.</summary>
public sealed class ConnectionLost(WebSocketCloseStatus? closeStatus = null, string? message = null)
    : Exception(message ?? "The connection was lost before the answer came: the request may have been done.")
{
    /// <summary>With which the server closed the connection. Null: it was lost without a close frame.</summary>
    public WebSocketCloseStatus? CloseStatus => closeStatus;
}

/// <summary>The answer to a search: the first nodes found, in the order of their ids.</summary>
/// <param name="Sequence">The commit at which they were found.</param>
/// <param name="More">Whether more were found than the answer lists.</param>
public sealed record Found(long Sequence, IReadOnlyList<Uuid> Nodes, bool More);

/// <summary>The answer to a form of writes: what the nodes that they create would hold, and the problems for which a commit would be refused now.</summary>
public sealed record WriteForm(IReadOnlyList<Fact> Facts, IReadOnlyList<Problem> Problems);
