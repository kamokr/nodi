using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Strom;

/// <summary>Sign-in for one engine: signing in (L2), tokens (L3, L4), counts (L5), the hashing limit (L6) and records (L7), and the handlers of L1's actions.</summary>
internal sealed class SignIns
{
    private const int TokenBytes = 65, SignedBytes = 33;   // the version, the account and the two times are signed; the signature follows

    private readonly Engine _engine;
    private readonly SignInSettings _settings;
    private readonly byte[] _key;
    private readonly string _dummy;     // hashed when there is no hash, so that the attempt takes as long
    private readonly TimeSpan _waited;  // by the last of those who wait

    /// <summary>Generates the dummy hash, so that no attempt has to, and measures how long hashing takes.</summary>
    public SignIns(Engine engine, SignInSettings settings)
    {
        (_engine, _settings, Hashing) = (engine, settings, new Hashing(settings.Hashing));
        _key = settings.TokenKey ?? RandomNumberGenerator.GetBytes(32);
        var watch = Stopwatch.StartNew();
        _dummy = Passwords.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)), settings.Iterations).Value;
        _waited = watch.Elapsed * Hashing.MostWaiting / settings.Hashing;
    }

    internal Counts Counts { get; } = new();
    internal Hashing Hashing { get; }

    // ---- signing in ----

    public async Task<SignedIn> SignInAsync(string login, string password, IPAddress address)
    {
        var now = _engine.Time.GetUtcNow();
        login = login.ToLowerInvariant();
        var (attempt, account) = (Counts.Of(login, address, now), TheAccount(login));
        if (Counts.Refusing(attempt, now) is { Count: > 0 } refusing)
        {
            foreach (var (count, _, _) in refusing.Where(r => r.First))
                Record(SignInOutcome.Throttled, count);
            throw Throttled(refusing.Max(r => r.Until) - now);
        }

        var hash = account?.Get(Core.Password)?.Value is { } text && Passwords.IsHash(text) ? text : null;
        var matches = await (Hashing.TryRun(() => Passwords.Matches(hash ?? _dummy, password), attempt.Known) ?? throw Busy()).ConfigureAwait(false);
        var outcome = account is null ? SignInOutcome.NoSuchLogin : hash is null ? SignInOutcome.NoPassword : !matches ? SignInOutcome.WrongPassword
            : !account.Get(Core.Enabled) ? SignInOutcome.Disabled : SignInOutcome.SignedIn;
        if (outcome != SignInOutcome.SignedIn)
        {
            Counts.Failed(attempt, now);
            Record(outcome);
            throw new Refused(Why.Forbidden, "Strom.NotSignedIn", "Signing in with this login and password failed.");
        }
        Counts.Succeeded(attempt, now);
        Record(outcome);
        return Token(account!.Id, hash!, now.ToUnixTimeSeconds(), now);

        void Record(SignInOutcome outcome, SignInCount? count = null) => _settings.Recorded?.Invoke(new(now, address, account?.Id, account is null ? null : login, outcome, count));
    }

    /// <summary>The one account that has the login.</summary>
    private Node? TheAccount(string login) => _engine.Read().Where(Core.Login, login).Where(n => n.Type == Core.Account).Take(2).ToList() is [var one] ? one : null;

    // ---- tokens ----

    /// <returns>Null: the token is not valid.</returns>
    public Uuid? AccountOf(string token, out DateTimeOffset expires)
    {
        var valid = Valid(token, _engine.Time.GetUtcNow());
        expires = valid is { } v ? DateTimeOffset.FromUnixTimeSeconds(v.Expires) : default;
        return valid?.Account;
    }

    /// <returns>Null: the token is not valid.</returns>
    public SignedIn? Renew(string token)
    {
        var now = _engine.Time.GetUtcNow();
        return Valid(token, now) is { } valid ? Token(valid.Account, valid.Hash, valid.SignedIn, now) : null;
    }

    private SignedIn Token(Uuid account, string hash, long signedIn, DateTimeOffset now)
    {
        var expires = (now + _settings.TokenLifetime).ToUnixTimeSeconds();
        if (_settings.SessionLifetime is { } session)
            expires = Math.Min(expires, signedIn + (long)session.TotalSeconds);
        var bytes = new byte[TokenBytes];
        bytes[0] = 1;
        account.WriteBytes(bytes.AsSpan(1, 16));
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(17), signedIn);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(25), expires);
        Sign(bytes, hash, bytes.AsSpan(SignedBytes));
        return new(Base64Url.EncodeToString(bytes), DateTimeOffset.FromUnixTimeSeconds(expires));
    }

    private (Uuid Account, string Hash, long SignedIn, long Expires)? Valid(string token, DateTimeOffset now)
    {
        Span<byte> bytes = stackalloc byte[TokenBytes], signature = stackalloc byte[32];
        if (Base64Url.DecodeFromChars(token, bytes, out _, out var written) != OperationStatus.Done || written != TokenBytes)
            return null;
        var account = new Uuid(bytes.Slice(1, 16));
        if (_engine.Read().Find(account) is not { } node || !node.Get(Core.Enabled) || node.Get(Core.Password)?.Value is not { } hash)
            return null;
        Sign(bytes, hash, signature);
        var expires = BinaryPrimitives.ReadInt64BigEndian(bytes[25..]);
        return CryptographicOperations.FixedTimeEquals(signature, bytes[SignedBytes..]) && now.ToUnixTimeSeconds() < expires
            ? (account, hash, BinaryPrimitives.ReadInt64BigEndian(bytes[17..]), expires)
            : null;
    }

    /// <summary>The token's first bytes, signed together with the account's hash.</summary>
    private void Sign(ReadOnlySpan<byte> token, string hash, Span<byte> signature)
    {
        var data = new byte[SignedBytes + Encoding.UTF8.GetByteCount(hash)];
        token[..SignedBytes].CopyTo(data);
        Encoding.UTF8.GetBytes(hash, data.AsSpan(SignedBytes));
        HMACSHA256.HashData(_key, data, signature);
    }

    // ---- the handlers of Strom.SetPassword and Strom.ChangePassword ----

    public async Task SetAsync(ActionContext c)
    {
        var password = NewPassword(c);
        c.Scope.Set(c.Node.Id, Core.Password, await HashAsync(password).ConfigureAwait(false));
    }

    public async Task ChangeAsync(ActionContext c)
    {
        var (account, now) = (c.Node.Id, _engine.Time.GetUtcNow());
        if (Counts.RefusingChange(account, now) is { } until)
            throw Throttled(until - now);
        var (password, current, hash) = (NewPassword(c), c.Arguments.Get(Core.CurrentPassword)!.Value, c.Node.Get(Core.Password)?.Value);
        if (!await Hashing.Run(() => Passwords.Matches(hash, current), first: true).ConfigureAwait(false))
        {
            Counts.ChangeFailed(account, now);
            throw new Refused(Why.Forbidden, "Strom.WrongPassword", "This is not the current password.", account, Core.CurrentPassword);
        }
        Counts.ChangeSucceeded(account);
        c.Scope.Set(account, Core.Password, await HashAsync(password).ConfigureAwait(false));
    }

    private static string NewPassword(ActionContext c) => c.Arguments.Get(Core.NewPassword)!.Value is var password && Passwords.Fits(password)
        ? password : throw new Refused(Why.Invalid, "Strom.PasswordLength", Passwords.Lengths, property: Core.NewPassword);

    private Task<Secret> HashAsync(string password) => Hashing.Run(() => Passwords.Hash(password, _settings.Iterations), first: true);

    // ---- refusals for a while ----

    private static Refused Throttled(TimeSpan retryAfter) => new(new Problem(Why.NotNow, "Strom.Throttled", "Too many attempts have failed: try again later."), retryAfter);

    private Refused Busy() => new(new Problem(Why.NotNow, "Strom.Busy", "Too many sign-ins are waiting: try again later."), _waited);
}
