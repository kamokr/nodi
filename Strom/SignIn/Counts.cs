using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Strom;

/// <summary>
/// L5: failures counted for a login and an address, for an address, for a login, and for an account's current password, with the
/// addresses known for each login. Of each kind there are at most <see cref="Most"/>, those unused for longest being forgotten first.
/// </summary>
internal sealed class Counts
{
    public const int Most = 100_000, KnownForALogin = 20;

    private static readonly TimeSpan Day = TimeSpan.FromHours(24), Window = TimeSpan.FromMinutes(15), Longest = TimeSpan.FromMinutes(15), Known = TimeSpan.FromDays(30);

    private readonly Lock _lock = new();
    private readonly Recent<(UInt128 Login, string Address), InARow> _loginsAtAddresses = new(Most);
    private readonly Recent<string, InAWindow> _addresses = new(Most);
    private readonly Recent<UInt128, InAWindow> _logins = new(Most);
    private readonly Recent<Uuid, InARow> _changes = new(Most);
    private readonly Dictionary<UInt128, Recent<string, DateTimeOffset>> _known = [];   // as many as logins that signed in

    /// <summary>What an attempt is counted for. A login is kept as a hash of it, so that long logins take no more room.</summary>
    public readonly record struct Attempt(UInt128 Login, string Address, bool Known);

    public Attempt Of(string login, IPAddress address, DateTimeOffset now)
    {
        var (key, at) = (KeyOf(login), KeyOf(address));
        lock (_lock)
            return new(key, at, _known.TryGetValue(key, out var known) && known.TryGet(at, out var last) && now - last < Known);
    }

    /// <summary>The counts that refuse the attempt now, each with when it stops, and whether this is the first attempt it refuses in that period.</summary>
    public List<(SignInCount Count, DateTimeOffset Until, bool First)> Refusing(Attempt attempt, DateTimeOffset now)
    {
        List<(SignInCount, DateTimeOffset, bool)> refusing = [];
        lock (_lock)
        {
            if (_loginsAtAddresses.TryGet((attempt.Login, attempt.Address), out var inARow) && inARow.Until(now) is { } until)
                refusing.Add((SignInCount.LoginAndAddress, until, inARow.IsFirst(until)));
            if (attempt.Known)
                return refusing;
            if (_addresses.TryGet(attempt.Address, out var ofAddress) && now < ofAddress.Until)
                refusing.Add((SignInCount.Address, ofAddress.Until, ofAddress.IsFirst(ofAddress.Until)));
            if (_logins.TryGet(attempt.Login, out var ofLogin) && now < ofLogin.Until)
                refusing.Add((SignInCount.Login, ofLogin.Until, ofLogin.IsFirst(ofLogin.Until)));
        }
        return refusing;
    }

    public void Failed(Attempt attempt, DateTimeOffset now)
    {
        lock (_lock)
        {
            _loginsAtAddresses.GetOrAdd((attempt.Login, attempt.Address), () => new()).Fail(now);
            if (attempt.Known)
                return;
            _addresses.GetOrAdd(attempt.Address, () => new()).Fail(now, 20, Doubled);
            _logins.GetOrAdd(attempt.Login, () => new()).Fail(now, 50, _ => TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>The count of the login and the address begins anew, and the address is known for the login. The other counts stay as they are.</summary>
    public void Succeeded(Attempt attempt, DateTimeOffset now)
    {
        lock (_lock)
        {
            _loginsAtAddresses.Remove((attempt.Login, attempt.Address));
            if (!_known.TryGetValue(attempt.Login, out var known))
                _known.Add(attempt.Login, known = new(KnownForALogin));
            known.Set(attempt.Address, now);
        }
    }

    // ---- the current password, in Strom.ChangePassword ----

    /// <returns>Null: the account's count does not refuse.</returns>
    public DateTimeOffset? RefusingChange(Uuid account, DateTimeOffset now)
    {
        lock (_lock)
            return _changes.TryGet(account, out var inARow) ? inARow.Until(now) : null;
    }

    public void ChangeFailed(Uuid account, DateTimeOffset now)
    {
        lock (_lock)
            _changes.GetOrAdd(account, () => new()).Fail(now);
    }

    public void ChangeSucceeded(Uuid account)
    {
        lock (_lock)
            _changes.Remove(account);
    }

    // ----

    /// <summary>1 second after so many more failures than enough to refuse, and twice as long with each further one, up to 15 minutes.</summary>
    private static TimeSpan Doubled(int further) => further < 10 ? TimeSpan.FromSeconds(1 << further) : Longest;

    /// <summary>An IPv6 address counts by its first 64 bits, and an IPv4 address mapped to IPv6 as IPv4.</summary>
    internal static string KeyOf(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexStringLower(address.GetAddressBytes(), 0, 8) + "/64" : address.ToString();
    }

    private static UInt128 KeyOf(string login) => BinaryPrimitives.ReadUInt128BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(login)));

    /// <summary>A count, which remembers the end of the period of refusal in which it refused last, so that each period gets one record.</summary>
    private abstract class Count
    {
        private DateTimeOffset _recorded;

        /// <summary>Whether no attempt was refused before in the period that ends then.</summary>
        public bool IsFirst(DateTimeOffset until)
        {
            var first = _recorded != until;
            _recorded = until;
            return first;
        }
    }

    /// <summary>Failures in a row: 5 refuse for a second after the last, and each further one twice as long, up to 15 minutes. 24 hours without one begin anew.</summary>
    private sealed class InARow : Count
    {
        private int _failures;
        private DateTimeOffset _last;

        public DateTimeOffset? Until(DateTimeOffset now)
        {
            if (_failures < 5)
                return null;
            var until = _last + Doubled(_failures - 5);
            return now < until ? until : null;
        }

        public void Fail(DateTimeOffset now)
        {
            if (now - _last >= Day)
                _failures = 0;
            (_failures, _last) = (_failures + 1, now);
        }
    }

    /// <summary>Failures within the last 15 minutes: with enough of them, each refuses for a while.</summary>
    private sealed class InAWindow : Count
    {
        private readonly Queue<DateTimeOffset> _failures = new();

        public DateTimeOffset Until { get; private set; }

        /// <param name="refusing">How long, after so many more failures than <paramref name="enough"/>.</param>
        public void Fail(DateTimeOffset now, int enough, Func<int, TimeSpan> refusing)
        {
            while (_failures.TryPeek(out var oldest) && now - oldest >= Window)
                _failures.Dequeue();
            _failures.Enqueue(now);
            if (_failures.Count >= enough)
                Until = now + refusing(_failures.Count - enough);
        }
    }
}

/// <summary>At most so many, those unused for longest being forgotten first. Not safe for threads.</summary>
internal sealed class Recent<TKey, TValue>(int most) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _found = [];
    private readonly LinkedList<(TKey Key, TValue Value)> _used = [];   // the last used first

    public int Count => _found.Count;

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!_found.TryGetValue(key, out var node))
        {
            value = default;
            return false;
        }
        _used.Remove(node);
        _used.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    public TValue GetOrAdd(TKey key, Func<TValue> make)
    {
        if (TryGet(key, out var value))
            return value;
        Add(key, value = make());
        return value;
    }

    public void Set(TKey key, TValue value)
    {
        Remove(key);
        Add(key, value);
    }

    public void Remove(TKey key)
    {
        if (_found.Remove(key, out var node))
            _used.Remove(node);
    }

    private void Add(TKey key, TValue value)
    {
        _found.Add(key, _used.AddFirst((key, value)));
        if (_found.Count > most)
        {
            _found.Remove(_used.Last!.Value.Key);
            _used.RemoveLast();
        }
    }
}
