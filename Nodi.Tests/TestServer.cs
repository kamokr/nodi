using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Nodi.Tests;

/// <summary>A server for tests, with the sample module and this tree:
/// <code>
/// root: super, boss (*)
///   north: guard, gus (LiveView on a1); technician, tom (Management and ManageAmbits on north)
///     A: operator, olga (LiveView); manager, max (LiveView, ManageAccess); admin, ada (*); each on A
///       ra: a1, a2
///       ga: refers to a2 and a1
///     B
///       rb: b1, b2
/// </code>
/// </summary>
internal sealed class TestServer
{
    private static readonly ConcurrentDictionary<Uuid, string> KnownNames = new() { [Core.RootId] = "root" };

    private readonly Action<Server> _setup;

    private TestServer(Action<Server> setup, MemoryStore store, SignInSettings signIn) => (_setup, Store, SignIn) = (setup, store, signIn);

    /// <summary>The password of every account that <see cref="Fill"/> creates.</summary>
    public const string Passphrase = "correct horse battery staple";

    /// <summary>Of <see cref="Passphrase"/>, the same in every test, so that two trees are alike.</summary>
    public static readonly Secret Hashed = Passwords.Hash(Passphrase, 1);

    /// <summary>Hashes of one iteration, as tests set many passwords and sign in many times.</summary>
    public static SignInSettings Quick => new() { Iterations = 1 };

    public MemoryStore Store { get; }
    public SignInSettings SignIn { get; }
    public TestTime Time { get; private init; } = new();
    public int LogLength { get; private init; } = 100_000;
    public FileSettings Files { get; private init; } = new();
    public Engine Engine { get; private set; } = null!;

    /// <summary>The faults of modules, by where they occurred.</summary>
    public ConcurrentQueue<string> Faults { get; } = [];

    /// <summary>The records of sign-in attempts, in their order.</summary>
    public ConcurrentQueue<SignInRecord> Records { get; } = [];

    /// <param name="setup">What to load in addition.</param>
    /// <param name="signIn">Null: <see cref="Quick"/>.</param>
    public static async Task<TestServer> StartAsync(Action<Server>? setup = null, int logLength = 100_000, SignInSettings? signIn = null, FileSettings? files = null)
    {
        var test = await StartEmptyAsync(s => { Cctv.LoadInto(s); setup?.Invoke(s); }, logLength: logLength, signIn: signIn, files: files);
        await test.Do(null, Fill);
        return test;
    }

    /// <summary>Only with what the store holds and <paramref name="setup"/> loads.</summary>
    public static Task<TestServer> StartEmptyAsync(Action<Server>? setup = null, MemoryStore? store = null, int logLength = 100_000, SignInSettings? signIn = null, FileSettings? files = null)
        => new TestServer(setup ?? (_ => { }), store ?? new(), signIn ?? Quick) { LogLength = logLength, Files = files ?? new() }.StartEngineAsync();

    /// <summary>Another one, with the same facts and time.</summary>
    /// <param name="setup">What it loads. Null: the same.</param>
    /// <param name="signIn">Null: the same, and so the same token key only where one was given.</param>
    public Task<TestServer> RestartAsync(Action<Server>? setup = null, int? logLength = null, SignInSettings? signIn = null)
        => new TestServer(setup ?? _setup, Store.Copy(), signIn ?? SignIn) { Time = Time, LogLength = logLength ?? LogLength, Files = Files }.StartEngineAsync();

    private async Task<TestServer> StartEngineAsync()
    {
        var server = new Server(Store) { Time = Time, LogLength = LogLength, Files = Files, OnFault = (where, _) => Faults.Enqueue(where), SignIn = SignIn with { Recorded = Records.Enqueue } };
        _setup(server);
        Assert.IsEmpty(server.NotLoaded, string.Join("\n", server.NotLoaded.SelectMany(n => n.Problems)));
        Engine = await server.StartAsync();
        return this;
    }

    /// <summary>An empty copy as a client has it, with a schema that comes from the server's description.</summary>
    public Copy NewCopy() => new(Schema.FromJson(Engine.Schema.ToJson()));

    // ---- names instead of ids ----

    /// <summary>Always the same one for a name.</summary>
    public static Uuid Id(string name)
    {
        if (name == "root")
            return Core.RootId;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(name))[..16];
        (bytes[6], bytes[8]) = ((byte)(0x40 | (bytes[6] & 0xF)), (byte)(0x80 | (bytes[8] & 0x3F)));
        var id = new Uuid(bytes);
        KnownNames.TryAdd(id, name);
        return id;
    }

    public static string NameOf(Uuid id) => KnownNames.GetValueOrDefault(id) ?? id.ToString();

    /// <summary>In their order.</summary>
    public static string Names(IEnumerable<Uuid> ids) => string.Join(" ", ids.Select(NameOf));

    /// <summary>In the order of the names.</summary>
    public static string Names(IEnumerable<Node> nodes) => Sorted(nodes.Select(n => n.Id));

    /// <summary>In the order of the names.</summary>
    public static string Sorted(IEnumerable<Uuid> ids) => string.Join(" ", ids.Select(NameOf).Order(StringComparer.Ordinal));

    // ---- reading and writing ----

    public Reader Read(string? account = null) => Engine.Read(IdOf(account));
    public bool Sees(string account, string node) => Read(account).Find(Id(node)) is not null;
    public bool Exists(string node) => Read().Find(Id(node)) is not null;
    public Scope Begin(string? account = null) => Engine.Begin(IdOf(account));
    public Follower Follow(string? account) => Engine.Follow(IdOf(account));

    /// <summary>In one scope, which is committed once.</summary>
    public async Task<long> Do(string? account, Action<Scope> work)
    {
        var scope = Begin(account);
        work(scope);
        return await scope.CommitAsync();
    }

    public Task<Refused> Fails(Why why, string? account, Action<Scope> work) => Fails(why, () => Do(account, work));

    public Task<Answer> Invoke(string account, string node, NodeAction action, Action<Values>? arguments = null) => Engine.InvokeAsync(Id(account), Id(node), action, arguments);

    public Task<SignedIn> SignInAsync(string login, string password = Passphrase, string address = "192.0.2.1") => Engine.SignInAsync(login, password, IPAddress.Parse(address));

    public Task<Answer> SetPassword(string account, string of, string password = "a new horse battery staple")
        => Invoke(account, of, Core.SetPassword, v => v.Set(Core.NewPassword, new Secret(password)));

    public Task<Answer> ChangePassword(string account, string of, string current, string next)
        => Invoke(account, of, Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret(current)).Set(Core.NewPassword, new Secret(next)));

    /// <summary>Whether the account's hash matches the password.</summary>
    public bool HasPassword(string account, string password) => Passwords.Matches(Read().Get(Id(account)).Get(Core.Password)!.Value, password);

    public static async Task<Refused> Fails(Why why, Func<Task> work)
    {
        var refused = await Assert.ThrowsExactlyAsync<Refused>(work);
        Assert.AreEqual(why, refused.Why, refused.Message);
        return refused;
    }

    private static Uuid? IdOf(string? account) => account is null ? null : Id(account);

    // ---- the tree ----

    internal static void Fill(Scope s)
    {
        AddAccount(s, "root", "super", "boss", ["root"], "*");
        s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Region North"), Id("north"));
        foreach (var (site, recorder) in new[] { ("A", "ra"), ("B", "rb") })
        {
            s.Create(Core.Ambit, Id("north"), v => v.Set(Core.Name, $"Site {site}"), Id(site));
            s.Create(Cctv.Recorder, Id(site), v => v.Set(Cctv.Host, $"10.0.0.{site}").Set(Cctv.Password, new Secret("device")).Set(Cctv.Username, "admin"), Id(recorder));
            foreach (var channel in new[] { "1", "2" })
                s.Create(Cctv.Channel, Id(recorder), v => v.Set(Core.Name, $"Channel {channel}"), Id(site.ToLowerInvariant() + channel));
        }
        s.Create(Cctv.Group, Id("A"), v => v.Set(Core.Name, "Entrances").Put(Cctv.Channels, Id("a2")).Put(Cctv.Channels, Id("a1")), Id("ga"));
        AddAccount(s, "A", "operator", "olga", ["A"], Cctv.LiveView.Name);
        AddAccount(s, "A", "manager", "max", ["A"], Cctv.LiveView.Name, Core.ManageAccess.Name);
        AddAccount(s, "A", "admin", "ada", ["A"], "*");
        AddAccount(s, "north", "guard", "gus", ["a1"], Cctv.LiveView.Name);
        AddAccount(s, "north", "technician", "tom", ["north"], Cctv.Management.Name, Core.ManageAmbits.Name);
    }

    /// <summary>An account, and a role for it, with <see cref="Passphrase"/>.</summary>
    public static void AddAccount(Scope s, string place, string role, string account, string[] nodes, params string[] permissions)
    {
        AddRole(s, place, role, nodes, permissions);
        s.Create(Core.Account, Id(place), v => v.Set(Core.Name, account).Set(Core.Login, account).Set(Core.Password, Hashed).Put(Core.Roles, Id(role)), Id(account));
    }

    public static void AddRole(Scope s, string place, string role, string[] nodes, params string[] permissions) => s.Create(Core.Role, Id(place), v =>
    {
        v.Set(Core.Name, role);
        foreach (var node in nodes)
            v.Put(Core.Nodes, Id(node));
        foreach (var permission in permissions)
            v.Put(Core.Permissions, permission, true);
    }, Id(role));
}

/// <summary>Advances only when a test says so, and its timers with it.</summary>
internal sealed class TestTime : TimeProvider
{
    private readonly Lock _lock = new();
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public DateTimeOffset Now
    {
        get { lock (_lock) return _now; }
        set
        {
            List<Timer> due;
            lock (_lock)
            {
                _now = value;
                due = [.. _timers.Where(t => t.Due <= value)];
                foreach (var timer in due)
                    timer.Due = timer.Period is { } period ? value + period : DateTimeOffset.MaxValue;
            }
            foreach (var timer in due)
                timer.Fire();
        }
    }

    public override DateTimeOffset GetUtcNow() => Now;

    /// <summary>Whether something waits until exactly this time.</summary>
    public bool HasTimerAt(DateTimeOffset time)
    {
        lock (_lock)
            return _timers.Any(t => t.Due == time);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    private sealed class Timer(TestTime time, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; set; } = DateTimeOffset.MaxValue;
        public TimeSpan? Period { get; private set; }

        public void Fire() => ThreadPool.QueueUserWorkItem(_ => callback(state));

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            bool now;
            lock (time._lock)
            {
                Period = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero ? null : period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : time._now + dueTime;
                now = dueTime != Timeout.InfiniteTimeSpan && dueTime <= TimeSpan.Zero;
                if (now)
                    Due = Period is { } every ? time._now + every : DateTimeOffset.MaxValue;
                if (!time._timers.Contains(this))
                    time._timers.Add(this);
            }
            if (now)
                Fire();
            return true;
        }

        public void Dispose()
        {
            lock (time._lock)
                time._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
