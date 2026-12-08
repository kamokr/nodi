using System.Runtime.CompilerServices;

namespace Strom;

/// <summary>
/// Tells a client, or a service, what is different for it, whatever has made the difference: commits, its account's access, or
/// what it follows (D1). There is no queue: whoever asks less often is told more at once. It is for one thread at a time, but
/// <see cref="What"/> can be set from any.
/// </summary>
public sealed class Follower
{
    private readonly Engine _engine;
    private readonly Uuid? _account;
    private volatile Parts _what;
    private TaskCompletionSource _otherWhat = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _hasBegun;
    private Seen? _sent;   // null: nothing, as the account is disabled

    internal Follower(Engine engine, Uuid? account, IReadOnlyList<Part> what) => (_engine, _account, _what) = (engine, account, new(what));

    /// <summary>The parts that it follows. The next message has the difference that others make.</summary>
    public IReadOnlyList<Part> What
    {
        get => _what.List;
        set
        {
            _what = new(value);
            Interlocked.Exchange(ref _otherWhat, new(TaskCreationOptions.RunContinuationsAsynchronously)).SetResult();
        }
    }

    /// <summary>The commit that the copy has reached with what was sent, also if the last commits made no difference to it.</summary>
    public long Sequence { get; private set; }

    /// <summary>The messages, each as soon as there is one. The first one is all there is to see. Whoever wants fewer waits before asking for the next.</summary>
    public async IAsyncEnumerable<Change> ReadAllAsync([EnumeratorCancellation] CancellationToken cancelled = default)
    {
        while (true)
        {
            cancelled.ThrowIfCancellationRequested();
            var different = Different;   // before looking, so that nothing is missed
            if (Next() is { } change)
                yield return change;
            else
                await different.WaitAsync(cancelled).ConfigureAwait(false);
        }
    }

    /// <summary>Completed when there may be another message: by the next commit, or when <see cref="What"/> is set. Whoever waits for it takes it before asking for <see cref="Next"/>, so that nothing is missed in between.</summary>
    public Task Different => Task.WhenAny(_engine.NextCommit, Volatile.Read(ref _otherWhat).Task);

    /// <summary>The message for now. Null: nothing is different, and it is not the first one.</summary>
    public Change? Next()
    {
        var (before, isFirst) = (_sent, !_hasBegun);
        var now = Look(out var sequence);
        var (gone, facts) = Difference(before, now);
        var signals = before is null || now is null ? [] : SignalsBetween(before, now);
        (_sent, _hasBegun, Sequence) = (now, true, sequence);
        var change = new Change(sequence, gone, facts, signals ?? [], signals is null);
        return isFirst || !change.IsEmpty ? change : null;
    }

    /// <summary>What a copy is made from.</summary>
    private sealed record Seen(Reader Reader, Parts What)
    {
        public World World => Reader.World;
        public bool Has(Uuid id) => What.Covers(World, id, out _) && Reader.Contains(id);

        /// <summary>Of a node in it, the properties that it has. Null: all of them.</summary>
        public IReadOnlySet<string>? PropertiesOf(Uuid id) => What.Covers(World, id, out var properties) ? properties : throw new InvalidOperationException();

        /// <summary>All nodes in it, each once.</summary>
        public IEnumerable<Uuid> All()
        {
            var reached = new Dictionary<Uuid, int>();   // the most levels that were left under each node when it was reached
            var next = new Stack<(Uuid Id, int Left)>(What.List.Where(p => Reader.Contains(p.Node)).Select(p => (p.Node, p.Depth)));
            while (next.TryPop(out var at))
            {
                var isNew = !reached.TryGetValue(at.Id, out var left);
                if (!isNew && left >= at.Left)
                    continue;
                reached[at.Id] = at.Left;
                if (isNew)
                    yield return at.Id;
                foreach (var child in at.Left > 0 ? World.Having(EveryNode.Parent, at.Id).Where(Reader.Contains) : [])
                    next.Push((child, at.Left - 1));
            }
        }
    }

    private Seen? Look(out long sequence)
    {
        var (what, world, access) = (_what, (World?)null, (Access?)null);
        var sees = true;
        if (_account is { } account)
            sees = _engine.TryLook(account, out world, out access);
        else
            (world, _) = _engine.Look(null);
        sequence = world.Sequence;
        return sees ? new Seen(new WorldReader(_engine.Schema, world, access), what) : null;
    }

    // ---- nodes ----

    private (List<Uuid> Gone, List<Fact> Facts) Difference(Seen? before, Seen? now)
    {
        // with the same access, only the nodes that commits have touched can be different, and what may be done on them is the same
        var sameWhat = ReferenceEquals(before?.What, now?.What);
        var same = sameWhat && before is not null && now is not null && Equals(before.Reader.Access, now.Reader.Access);
        var asked = same ? _engine.LogBetween(before!.World, now!.World)?.SelectMany(l => l.Touched) : null;

        var (gone, facts) = (new HashSet<Uuid>(), new List<Fact>());
        foreach (var id in (asked ?? (before?.All() ?? []).Concat(now?.All() ?? [])).Distinct())
        {
            var (was, isThere) = (before?.Has(id) ?? false, now?.Has(id) ?? false);
            if (was && !isThere)
                gone.Add(id);
            else if (isThere)
                facts.AddRange(Difference(was && (sameWhat || !IsUnderWhatGoes(id)) ? FactsOf(before!, id, !same) : null, FactsOf(now!, id, !same || !was)).Select(w => w.ToFact()));
        }
        return ([.. gone.Where(id => !gone.Contains(before!.World.Find(id)!.Parent))], facts);

        // what goes takes all that is under it out of the copy, so what is still followed there comes anew
        bool IsUnderWhatGoes(Uuid id)
        {
            for (var above = before!.World.Find(id)!.Parent; before.Has(above); above = before.World.Find(above)!.Parent)
            {
                if (!now!.Has(above))
                    return true;
            }
            return false;
        }
    }

    /// <param name="was">Null: the copy does not have the node.</param>
    private static IEnumerable<Write> Difference(IEnumerable<Write>? was, IEnumerable<Write> current)
    {
        var left = was?.ToDictionary(w => w.Cell, w => w.Held) ?? [];
        foreach (var write in current)
        {
            if (!left.Remove(write.Cell, out var held) || !Held.AreSame(held, write.Held))
                yield return write;
        }
        foreach (var gone in left.Keys)
            yield return new(gone, null);
    }

    /// <summary>All that a copy has of a node.</summary>
    private static IEnumerable<Write> FactsOf(Seen seen, Uuid id, bool withMay) => seen.Reader.Find(id)!.Writes(withMay, seen.PropertiesOf(id));

    // ---- signals (D2) ----

    /// <returns>Null: it is too far behind to tell.</returns>
    private List<SentSignal>? SignalsBetween(Seen before, Seen now)
        => _engine.LogBetween(before.World, now.World)?.SelectMany(l => l.Signals)
            .Where(s => now.Has(s.Node) && now.Reader.Holds(s.Node, s.Signal.Permission))
            .Select(s => s with { Values = Engine.Shown(s.Signal.Payload, s.Values, now.Reader) }).ToList();
}
