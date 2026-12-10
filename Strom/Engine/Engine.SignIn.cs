using System.Net;

namespace Strom;

public sealed partial class Engine
{
    internal SignIns SignIns { get; }

    /// <summary>L2: a token for the account whose login and password these are, and when it expires.</summary>
    /// <param name="address">The client's IP address, for the counts (L5) and the records (L7).</param>
    /// <exception cref="Refused"><c>Strom.NotSignedIn</c>, whatever is wrong; or <c>Strom.Throttled</c> or <c>Strom.Busy</c>, with when to try again (L5, L6).</exception>
    public Task<SignedIn> SignInAsync(string login, string password, IPAddress address) => SignIns.SignInAsync(login, password, address);

    /// <summary>L3: the account for which the token is valid now. Null: it is not valid.</summary>
    public Uuid? AccountOf(string token) => SignIns.AccountOf(token, out _);

    /// <inheritdoc cref="AccountOf(string)"/>
    /// <param name="expires">When the token expires, if it is valid.</param>
    public Uuid? AccountOf(string token, out DateTimeOffset expires) => SignIns.AccountOf(token, out expires);

    /// <summary>L3: a token of the same session, and when it expires. Null: the token is not valid.</summary>
    public SignedIn? Renew(string token) => SignIns.Renew(token);
}
