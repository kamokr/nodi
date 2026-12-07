using System.Net;

namespace Strom;

/// <summary>Sign-in's settings. A server need not change them.</summary>
public sealed record SignInSettings
{
    /// <summary>The token key, 256 bits, which the program that starts the server takes from the store (L4).
    /// Null: the server makes one at its start, so that its tokens do not outlive it.</summary>
    public byte[]? TokenKey
    {
        get;
        init => field = value is null or { Length: 32 } ? value : throw new ArgumentException("A token key has 256 bits.", nameof(value));
    }

    /// <summary>How long a token is valid after it is made, within its session (L3).</summary>
    public TimeSpan TokenLifetime { get; init; } = TimeSpan.FromHours(8);

    /// <summary>How long after its sign-in a session ends (L3). Null: never, as long as its tokens are renewed.</summary>
    public TimeSpan? SessionLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>How many passwords are hashed at a time (L6).</summary>
    public int Hashing { get; init; } = 2;

    /// <summary>Given each record of an attempt to sign in (L7), until Audit says where records are kept.</summary>
    public Action<SignInRecord>? Recorded { get; init; }

    /// <summary>For tests, whose servers hash many passwords: the iterations of each new hash (L1).</summary>
    internal int Iterations { get; init; } = Passwords.Iterations;
}

/// <summary>A token (L3), and when it expires.</summary>
public sealed record SignedIn(string Token, DateTimeOffset Expires);

/// <summary>How an attempt to sign in ended (L7).</summary>
public enum SignInOutcome
{
    SignedIn,
    NoSuchLogin,
    NoPassword,
    Disabled,
    WrongPassword,

    /// <summary>A count refused it (L5).</summary>
    Throttled,
}

/// <summary>What failures to sign in are counted for (L5).</summary>
public enum SignInCount
{
    LoginAndAddress,

    /// <summary>Over the logins that the address is not known for.</summary>
    Address,

    /// <summary>Over the addresses not known for the login.</summary>
    Login,
}

/// <summary>An attempt to sign in, for the audit log (L7). It never holds a password, nor a login that no account has.</summary>
/// <param name="Account">Null: no account has the login.</param>
/// <param name="Login">The account's, where an account has the login.</param>
/// <param name="RefusedBy">For <see cref="SignInOutcome.Throttled"/>: the count that began to refuse.</param>
public sealed record SignInRecord(DateTimeOffset Time, IPAddress Address, Uuid? Account, string? Login, SignInOutcome Outcome, SignInCount? RefusedBy = null);
