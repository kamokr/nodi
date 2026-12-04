using System.Text.Json;

namespace Strom;

/// <summary>A running server's world, and all that can be done with it. Everything here can be called from any thread.</summary>
public sealed partial class Engine
{
    private readonly Lock _lock = new();                       // for what is below, and never held for long
    private readonly Dictionary<Uuid, Access> _access = [];    // of the accounts that were asked about, as long as it is what the facts say
    private readonly Dependents<Uuid> _accessReads = new();
    private readonly Dependents<(Uuid Node, Rule Rule)> _ruleReads = new();
    private readonly Logged?[] _log;
    private volatile World _world;

    private readonly IStore? _store;
    private readonly IReadOnlyDictionary<string, Func<ActionContext, Task>> _handlers;
    private readonly TimeSpan _keepDeleted;
    private readonly Action<string, Exception> _onFault;
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Engine(Server server, Schema schema, IStore? store, IReadOnlyDictionary<string, Func<ActionContext, Task>> handlers, World world)
    {
        (Schema, Time, _store, _handlers, _world) = (schema, server.Time, store, handlers, world);
        (_keepDeleted, _onFault, _log) = (server.KeepDeleted, server.OnFault, new Logged?[server.LogLength]);
    }

    /// <summary>What the loaded modules declare.</summary>
    public Schema Schema { get; }

    /// <summary>The number of the last commit.</summary>
    public long Sequence => _world.Sequence;

    internal TimeProvider Time { get; }

    // ---- reading ----

    /// <summary>The world as it is now, or an account's view of it.</summary>
    public Reader Read(Uuid? account = null)
    {
        var (world, access) = Look(account);
        return new WorldReader(Schema, world, access);
    }

    /// <summary>The world as it is now, and what the account may do in it. No access: for the server.</summary>
    internal (World World, Access? Access) Look(Uuid? account)
    {
        if (account is not { } id)
            return (_world, null);
        return TryLook(id, out var world, out var access) ? (world, access) : throw new Refused(Refusals.Disabled());
    }

    /// <returns>False: it is no account, or disabled or deleted, and sees nothing.</returns>
    internal bool TryLook(Uuid account, out World world, out Access access)
    {
        lock (_lock)
        {
            world = _world;
            if (_access.TryGetValue(account, out access!))
                return true;
            var reads = new HashSet<Cell>();
            var server = new WorldReader(Schema, world, reads: reads);
            if (server.Find(account) is not { } node || node.Type != Core.Account || !node.Get(Core.Enabled))
                return false;
            _access.Add(account, access = new Access(server, account));
            _accessReads.Set(account, reads);
            return true;
        }
    }

    // ---- writing ----

    /// <param name="account">Null: for the server itself.</param>
    /// <param name="asServer">For the account, but seeing everything and without needing permissions. Still no one writes what can do more than they can (A3).</param>
    public Scope Begin(Uuid? account = null, bool asServer = false) => new(this, account, asServer);

    /// <summary>Does the work in a scope and commits it. If something it was based on has changed meanwhile, it does the work again, up to four times. For work that only reads and writes nodes.</summary>
    /// <returns>The number of the commit.</returns>
    public async Task<long> DoAsync(Action<Scope> work, Uuid? account = null, CancellationToken cancelled = default)
    {
        for (var again = 4; ; again--)
        {
            try
            {
                var scope = Begin(account);
                work(scope);
                return await scope.CommitAsync(cancelled).ConfigureAwait(false);
            }
            catch (Refused refused) when (refused.Why == Why.Conflict && again > 0)
            {
            }
        }
    }

    /// <summary>What was deleted under a node, and the account would see and may manage if it were back: as it would be, and when it was deleted.</summary>
    public IReadOnlyList<(Node Node, DateTimeOffset Deleted)> Restorable(Uuid account, Uuid parent)
    {
        var (world, access) = Look(account);
        List<(Node, DateTimeOffset)> all = [];
        foreach (var id in world.Having(EveryNode.Parent, parent).Where(id => world.Find(id)!.IsDeleted))
        {
            var scope = new Scope(this, account, asServer: false);
            scope.Restore(id);
            if (Authorize(scope, new Transition(Schema, world, [.. scope.Writes.Select(w => new Write(w.Key, w.Value))]), access).Count == 0 && scope.Find(id) is { } node)
                all.Add((node, world[Cell.Fact(id, EveryNode.Deleted)]!.TryRead<DateTimeOffset>(out var at) ? at : default));
        }
        return all;
    }

    // ---- following ----

    /// <param name="account">Null: for the server, which is sent everything, secrets included.</param>
    public Follower Follow(Uuid? account, Following what) => new(this, account, what);

    /// <summary>Completed by the next commit.</summary>
    internal Task NextCommit => Volatile.Read(ref _next).Task;

    /// <summary>What the commits after one have done. Null: it is too long ago to tell.</summary>
    internal IReadOnlyList<Logged>? LogBetween(World before, World after)
    {
        lock (_lock)
        {
            if (_world.Sequence - before.Sequence > _log.Length)
                return null;
            var commits = new Logged[after.Sequence - before.Sequence];
            for (var i = 0; i < commits.Length; i++)
                commits[i] = _log[(before.Sequence + 1 + i) % _log.Length]!;
            return commits;
        }
    }

    /// <summary>What followers need to know of a commit.</summary>
    internal sealed record Logged(IReadOnlyCollection<Uuid> Touched, IReadOnlyList<SentSignal> Signals);

    // ---- faults of modules: they are logged, and stop nothing else ----

    internal Held? InitialOf(Property property, Node node)
    {
        try
        {
            return property.InitialOf(node);
        }
        catch (Exception e)
        {
            _onFault($"the initial value of {property}", e);
            return null;
        }
    }

    private int BrokenOn(Node node, Rule rule)
    {
        try
        {
            return Math.Max(0, rule.Broken(node));
        }
        catch (Exception e)
        {
            _onFault($"the rule {rule}", e);
            return int.MaxValue;
        }
    }
}
