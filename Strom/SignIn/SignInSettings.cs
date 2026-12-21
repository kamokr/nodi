using System.Net;

namespace Strom;

/// <summary>Sign-in's settings. A server does not need to change them.</summary>
public sealed record SignInSettings
{
    /// <summary>The 256-bit token key, which the program that starts the server reads from the store (L4).
    /// Null: the server generates one at startup, so that its tokens do not outlive it.</summary>
    public byte[]? TokenKey
    {
        get;
        init => field = value is null or { Length: 32 } ? value : throw new ArgumentException("A token key has 256 bits.", nameof(value));
    }

    /// <summary>How long a token is valid after it is issued, within its session (L3).</summary>
    public TimeSpan TokenLifetime { get; init; } = TimeSpan.FromHours(8);

    /// <summary>How long after its sign-in a session ends (L3). Null: never, as long as its tokens are renewed.</summary>
    public TimeSpan? SessionLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>How many passwords are hashed at a time (L6).</summary>
    public int Hashing { get; init; } = 2;

    /// <summary>Called with each record of a sign-in attempt (L7), for the audit log.</summary>
    public Action<SignInRecord>? Recorded { get; init; }

    /// <summary>For tests, whose servers hash many passwords: the iterations of each new hash (L1).</summary>
    internal int Iterations { get; init; } = Passwords.Iterations;
}

/// <summary>A token (L3), and when it expires.</summary>
public sealed record SignedIn(string Token, DateTimeOffset Expires);

/// <summary>How a sign-in attempt ended (L7).</summary>
public enum SignInOutcome
{
    /// <summary>The account signed in.</summary>
    SignedIn,
    /// <summary>No account has the login.</summary>
    NoSuchLogin,
    /// <summary>The account has no password.</summary>
    NoPassword,
    /// <summary>The account is disabled.</summary>
    Disabled,
    /// <summary>The password is wrong.</summary>
    WrongPassword,

    /// <summary>A count throttled it (L5).</summary>
    Throttled,
}

/// <summary>What failed sign-ins are counted for (L5).</summary>
public enum SignInCount
{
    /// <summary>One login from one IP address.</summary>
    LoginAndAddress,

    /// <summary>Across the logins for which the IP address is not known.</summary>
    Address,

    /// <summary>Across the IP addresses that are not known for the login.</summary>
    Login,
}

/// <summary>A sign-in attempt, for the audit log (L7). It never holds a password, nor a login that no account has.</summary>
/// <param name="Account">Null: no account has the login.</param>
/// <param name="Login">The account's login, if an account has it.</param>
/// <param name="RefusedBy">For <see cref="SignInOutcome.Throttled"/>: the count that began to throttle.</param>
public sealed record SignInRecord(DateTimeOffset Time, IPAddress Address, Uuid? Account, string? Login, SignInOutcome Outcome, SignInCount? RefusedBy = null);
