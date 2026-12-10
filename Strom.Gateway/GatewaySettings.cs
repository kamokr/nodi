using System.Net;

namespace Strom;

/// <summary>The settings of a <see cref="Gateway"/>: whom it trusts (G1, G2), its limits (G10), its times (G3, G11), and where its records go (G12).</summary>
public sealed record GatewaySettings
{
    /// <summary>The reverse proxies that may connect over plain HTTP, and whose <c>X-Forwarded-For</c> the Gateway reads (G1, G2).</summary>
    public IReadOnlyList<IPNetwork> TrustedProxies { get; init; } = [];

    /// <summary>The maximum size of a message from a client, in bytes. A larger one closes the connection (1009).</summary>
    public int MaxMessageBytes { get; init; } = 16 << 20;

    /// <summary>The maximum number of writes in one <c>write</c> or <c>form</c>.</summary>
    public int MaxWrites { get; init; } = 10_000;

    /// <summary>The maximum number of requests of one connection that run at once. <c>cancel</c> and <c>ping</c> do not count.</summary>
    public int MaxRunning { get; init; } = 64;

    /// <summary>The maximum number of requests of one connection that are waiting to run, and the maximum total size of their messages.</summary>
    public int MaxWaiting { get; init; } = 1_024;

    /// <inheritdoc cref="MaxWaiting"/>
    public long MaxWaitingBytes { get; init; } = 64L << 20;

    /// <summary>The maximum size of the answers that are waiting to be sent on one connection. More closes it (1008).</summary>
    public long MaxUnsentBytes { get; init; } = 64L << 20;

    /// <summary>The maximum number of connections of one account. A further one is closed after its <c>hello</c> (4429).</summary>
    public int MaxConnections { get; init; } = 100;

    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Between the ping frames that the Gateway sends.</summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>After which a connection on which nothing has arrived is aborted.</summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>How long a closing connection may take to send its last answers and its close frame before it is aborted.</summary>
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Receives a record of each write and invocation that the Gateway passes to the kernel (G12).</summary>
    public Action<RequestRecord>? Recorded { get; init; }

    /// <summary>Receives the cause when a request fails. Clients are told only that it failed.</summary>
    public Action<string, Exception>? OnFault { get; init; }
}

/// <summary>G12: a write or an invocation that the Gateway passed to the kernel, for the audit log.</summary>
/// <param name="Arrived">When the request arrived.</param>
/// <param name="Address">The client's IP address (G2).</param>
/// <param name="Request">The request as JSON, with every secret as <c>true</c>, and shortened to fit. Null: it did not fit even so, and only its size is recorded.</param>
/// <param name="Size">The size of the request as it arrived, in bytes.</param>
/// <param name="Sequence">The number of the commit. Null: the request was refused.</param>
/// <param name="Why">Why it was refused, as the Gateway sends it: <c>forbidden</c>, <c>cancelled</c>, ...</param>
/// <param name="Name">The name of the refusal's first problem.</param>
public sealed record RequestRecord(DateTimeOffset Arrived, Uuid Account, IPAddress Address, string? Request, int Size, long? Sequence, string? Why, string? Name);
