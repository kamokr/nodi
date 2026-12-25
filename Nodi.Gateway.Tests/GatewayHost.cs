using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[assembly: DoNotParallelize]

namespace Nodi.Tests;

/// <summary>
/// A Gateway for tests, served by Kestrel on a loopback port: over plain HTTP, from which it trusts loopback as a proxy that
/// terminates TLS (G1), or over HTTPS with a certificate of its own.
/// </summary>
internal sealed class GatewayHost : IAsyncDisposable
{
    public static readonly IReadOnlyList<IPNetwork> Loopback = [IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("::1/128")];

    private readonly WebApplication _app;
    private readonly X509Certificate2? _certificate;
    private readonly Errors _errors;

    private GatewayHost(WebApplication app, Gateway gateway, Uri address, X509Certificate2? certificate, Errors errors)
        => (_app, Gateway, Address, _certificate, _errors) = (app, gateway, address, certificate, errors);

    public Gateway Gateway { get; }

    /// <summary>What Kestrel logs as an error, such as an exception that a handler has thrown, or an answer that is shorter than it says.</summary>
    public IReadOnlyList<string> KestrelErrors => [.. _errors.Lines];

    /// <summary>Such as <c>http://127.0.0.1:50123/</c>.</summary>
    public Uri Address { get; }

    public int Port => Address.Port;

    /// <param name="settings">Null: the defaults, with loopback trusted.</param>
    /// <param name="certificate">If given, it serves HTTPS with it.</param>
    public static async Task<GatewayHost> StartAsync(Engine engine, GatewaySettings? settings = null, X509Certificate2? certificate = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (certificate is not null)
            builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (certificate is not null)
                listen.UseHttps(certificate);
        }));
        var errors = new Errors();
        builder.Logging.ClearProviders().AddProvider(errors).SetMinimumLevel(LogLevel.Error);
        builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));
        var app = builder.Build();
        var gateway = app.MapGateway(engine, settings ?? new GatewaySettings { TrustedProxies = Loopback });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new GatewayHost(app, gateway, new Uri(address.EndsWith('/') ? address : address + "/"), certificate, errors);
    }

    /// <summary>For <c>localhost</c> and 127.0.0.1, valid for a day.</summary>
    public static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);   // so that TLS on Windows can use its key
    }

    /// <summary>Whether a certificate is the host's own: what a client of the host trusts.</summary>
    public bool IsOwn(X509Certificate? certificate) => _certificate is not null && certificate?.GetCertHashString() == _certificate.GetCertHashString();

    public NodiServer Server(int? port = null) => new(new UriBuilder(Address) { Port = port ?? Port }.Uri)
    {
        ReconnectDelay = TimeSpan.FromMilliseconds(20),
        CertificateValidation = _certificate is null ? null : (certificate, _, _) => IsOwn(certificate),
    };

    public HttpClient Http()
    {
        var handler = new SocketsHttpHandler();
        if (_certificate is not null)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => IsOwn(certificate);
        return new HttpClient(handler) { BaseAddress = Address };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class Errors : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Lines.Enqueue($"{formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Forwards TCP connections to a port, and drops them when a test says so, as a network does.</summary>
internal sealed class Proxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _target;
    private readonly bool _slow;
    private readonly Lock _lock = new();
    private readonly List<Pipe> _pipes = [];
    private readonly Task _accepting;
    private int _drops;
    private long _fromServer;

    /// <param name="slow">Whether it forwards in small pieces, each after a random delay, as a slow network does.</param>
    public Proxy(int target, bool slow = false)
    {
        (_target, _slow) = (target, slow);
        _listener.Start();
        _accepting = AcceptAllAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The port to which it forwards new connections. When it changes, it forwards them to another server, as a load balancer does after an upgrade.</summary>
    public int Target
    {
        get => Volatile.Read(ref _target);
        set => Volatile.Write(ref _target, value);
    }

    /// <summary>How many bytes it has forwarded from the server to clients.</summary>
    public long FromServer => Interlocked.Read(ref _fromServer);

    /// <summary>How many connections it has dropped.</summary>
    public int Drops => Volatile.Read(ref _drops);

    /// <summary>The connections that it forwards now.</summary>
    public int Open
    {
        get { lock (_lock) return _pipes.Count; }
    }

    /// <summary>Stops forwarding on the connections that it has now, in both directions, as a network that fails silently. New connections are forwarded.</summary>
    public void StallAll()
    {
        lock (_lock)
            foreach (var pipe in _pipes)
                pipe.Stall();
    }

    /// <summary>Drops one connection, without a close frame or a FIN.</summary>
    /// <returns>Whether there was one.</returns>
    public bool DropOne(Random random)
    {
        Pipe? pipe;
        lock (_lock)
            pipe = _pipes.Count == 0 ? null : _pipes[random.Next(_pipes.Count)];
        if (pipe is null)
            return false;
        pipe.Drop();
        Interlocked.Increment(ref _drops);
        return true;
    }

    private async Task AcceptAllAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = ForwardAsync(client);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ForwardAsync(TcpClient client)
    {
        var server = new TcpClient();
        try
        {
            await server.ConnectAsync(IPAddress.Loopback, Target);
        }
        catch (SocketException)
        {
            client.Dispose();
            server.Dispose();
            return;
        }
        var pipe = new Pipe(client, server, _slow, count => Interlocked.Add(ref _fromServer, count));
        lock (_lock)
            _pipes.Add(pipe);
        await pipe.RunAsync();
        lock (_lock)
            _pipes.Remove(pipe);
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _accepting;
        List<Pipe> pipes;
        lock (_lock)
            pipes = [.. _pipes];
        foreach (var pipe in pipes)
            pipe.Drop();
    }

    private sealed class Pipe(TcpClient client, TcpClient server, bool slow, Action<int> fromServer)
    {
        private readonly TaskCompletionSource _dropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stalled;

        /// <summary>What it reads from now on, it holds until it is dropped.</summary>
        public void Stall() => _stalled = true;

        public async Task RunAsync()
        {
            await Task.WhenAll(CopyAsync(client, server), CopyAsync(server, client));
            client.Dispose();
            server.Dispose();
        }

        /// <summary>Until one side closes its half, which is then closed towards the other side; or until one side fails, which drops both.</summary>
        private async Task CopyAsync(TcpClient from, TcpClient to)
        {
            try
            {
                var (source, target, buffer) = (from.GetStream(), to.GetStream(), new byte[slow ? 2048 : 64 * 1024]);
                int read;
                while ((read = await source.ReadAsync(buffer)) > 0)
                {
                    if (_stalled)
                        await _dropped.Task;
                    if (slow && Random.Shared.Next(4) == 0)
                        await Task.Delay(Random.Shared.Next(1, 20));
                    await target.WriteAsync(buffer.AsMemory(0, read));
                    if (from == server)
                        fromServer(read);
                }
                to.Client.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                Drop();
            }
        }

        public void Drop()
        {
            _dropped.TrySetResult();
            foreach (var socket in new[] { client, server })
            {
                try
                {
                    if (socket.Client is { } open)
                    {
                        open.LingerState = new LingerOption(true, 0);   // a reset, as when the network fails
                        open.Close();
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                }
                socket.Dispose();
            }
        }
    }
}
