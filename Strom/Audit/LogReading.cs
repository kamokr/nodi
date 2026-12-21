using System.Text;

namespace Strom;

/// <summary>Reads one page of the audit log, for an account or for the server (Audit's E6 to E9).</summary>
internal sealed class LogReading
{
    /// <summary>A page ends once this many records have been examined, where each change of a commit counts as one.</summary>
    public const int MostExamined = 10_000;

    /// <summary>The largest size of the entries on a page. A commit with one change always fits, because a value has at most 64 KiB (<see cref="Bounds.ValueBytes"/>), and so has a recorded request (G12).</summary>
    public const int MostBytes = 1 << 20;

    /// <summary>A search for a node looks up what concerns it and the nodes under it, if they are not more than this.</summary>
    public const int MostNodes = 1_000;

    private readonly Schema _schema;
    private readonly World _world;
    private readonly Access? _access;
    private readonly ILogReader _log;
    private readonly LogSearch _search;
    private readonly Uuid? _node;
    private readonly bool _readsAll;

    private readonly Dictionary<Uuid, IReadOnlyList<(long Commit, string? Before, string? After)>> _lives = [];
    private readonly Dictionary<Uuid, long> _removed = [];   // the nodes in the entries that are no longer there, and the last commits that deleted them
    private int _examined;

    /// <param name="world">The world from before the log was opened, so that the log has every commit that is in it.</param>
    /// <param name="access">Null: for the server.</param>
    public LogReading(Schema schema, World world, Access? access, ILogReader log, LogSearch search)
    {
        (_schema, _world, _access, _log, _search) = (schema, world, access, log, search);
        _node = search.Node == Core.RootId ? null : search.Node;   // everything concerns the root or a node under it
        _readsAll = access?.On(world, Core.RootId).Holds(Core.Audit.Name) ?? true;
    }

    /// <param name="oldest">Older records are not there (E10).</param>
    /// <returns>The page, and where the next one starts, or null if there is nothing more.</returns>
    public (LogPage Page, LogPosition? Next) Page(LogPosition? after, DateTimeOffset? oldest, CancellationToken cancelled)
    {
        var from = _search.From > oldest || oldest is null ? _search.From : oldest;
        var query = new LogQuery(from, _search.To, _search.Refused, _search.Account, _node is { } node ? Under(node) : null, after);
        var (entries, bytes, last) = (new List<LogEntry>(), 0, after);
        foreach (var record in _log.Records(query))
        {
            cancelled.ThrowIfCancellationRequested();
            if (record.Last > _world.Sequence)
                continue;   // for everyone, its commit has not happened yet
            if (entries.Count == _search.Limit || _examined >= MostExamined)
                return (Finished(), last);
            _examined++;

            var (entry, size, position) = ((LogEntry?)null, 0, record.Position);
            if (record.Commit is { } commit)
            {
                var skipped = last is { Changes: > 0, IsCommit: true } && last.Id == commit.Number ? last.Changes : 0;
                (entry, size, position) = OfCommit(record, commit, skipped, bytes);
            }
            else if ((entry = Other(record)) is not null)
                size = SizeOf(entry);
            if (position is null || (bytes > 0 && bytes + size > MostBytes))
                return (Finished(), last);   // it starts the next page
            if (entry is not null)
            {
                entries.Add(entry);
                bytes += size;
            }
            last = position;
            if (position.Changes > 0)
                return (Finished(), last);
        }
        return (Finished(), null);

        LogPage Finished() => new(entries, [.. _removed.SelectMany(r => FactsOf(r.Key, r.Value))]);
    }

    // ---- entries (E5, E6, E8) ----

    /// <param name="skipped">How many of its changes were read for earlier pages.</param>
    /// <param name="taken">How much of the page is taken. If nothing is, a commit that does not fit is divided.</param>
    /// <returns>Its entry, unless it is not there for the reader or does not match; the size of the entry; and the position after it, or null if it does not fit on the page.</returns>
    private (LogEntry? Entry, int Size, LogPosition? Position) OfCommit(LogRecord record, LoggedCommit commit, int skipped, int taken)
    {
        var judged = new Judged(this, record.Last);
        judged.Concerns(commit.Account);
        if (!IsOfAccount(commit.Account, judged))
            return (null, 0, record.Position);

        var action = commit.Action is { } made && judged.ReadsPart(made.Node) ? made : null;
        var entry = new CommitEntry(commit.Time, false, commit.Number, commit.Account, commit.AsServer, action, [], record.Request is { } by ? RequestOf(by, judged) : null);
        var (changes, size, read, position) = (new List<LoggedChange>(), SizeOf(entry), 0, record.Position);
        foreach (var change in _log.Changes(commit.Number))
        {
            _examined++;
            read++;
            if (!judged.Reads(change.Node) || read <= skipped || position.Changes > 0)
                continue;
            var shown = Shown(change);
            var bytes = SizeOf(shown);
            if (taken + size + bytes > MostBytes)
            {
                if (taken > 0)
                    return (null, 0, null);
                position = position with { Changes = read - 1 };   // the rest is read only to know whether something is left out
                continue;
            }
            changes.Add(shown);
            size += bytes;
        }
        if (!judged.IsThere)
            return (null, 0, record.Position);
        judged.NoteRemoved(changes.Select(c => c.Node));
        return (entry with { More = judged.More, Changes = changes }, size, position);
    }

    /// <summary>The entry of a request that stored no commit, of a sign-in or of a gap, unless it is not there for the reader or does not match.</summary>
    private LogEntry? Other(LogRecord record)
    {
        var (judged, account) = (new Judged(this, record.Last), record.Request?.Account ?? record.SignIn?.Account);
        judged.Concerns(account ?? Core.RootId);
        LogEntry entry = record switch
        {
            { Request: { } made } => new RequestEntry(made.Ended, false, made.Account, RequestOf(made, judged), made.Why is null ? null : new(made.Why, made.Name!)),
            { SignIn: { } made } => new SignInEntry(made.Time, false, made.Account, made.Address, made.Login, made.Outcome, made.RefusedBy),
            _ => new GapEntry(record.Gap!.From, false, record.Gap.Until, record.Gap.Lost),
        };
        if (!judged.IsThere || !IsOfAccount(account, judged))
            return null;
        judged.NoteRemoved([]);
        return entry with { More = judged.More };
    }

    /// <summary>A search for an account about which the reader may not read finds nothing.</summary>
    private bool IsOfAccount(Uuid? account, Judged judged) => _search.Account is null || (account == _search.Account && judged.ReadsAccount);

    private LoggedRequest RequestOf(RequestRecord record, Judged judged)
    {
        using var request = RecordedRequest.Of(record.Request);
        return new(record.Arrived, record.Address, request?.Shown(_schema, judged.ReadsPart), record.Size);
    }

    private LoggedChange Shown(LoggedChange change) => _schema.InLog(change.Property) switch
    {
        LoggedAs.Value => change,
        LoggedAs.WhetherSet => change with { Before = change.Before is null ? null : "true", After = change.After is null ? null : "true" },
        _ => change with { Before = null, After = null, IsWithheld = true },
    };

    /// <summary>With a comma.</summary>
    private static int SizeOf(LogEntry entry) => Encoding.UTF8.GetByteCount(entry.ToJson()) + 1;

    private static readonly CommitEntry Empty = new(default, false, 0, null, false, null, [], null);
    private static readonly int SizeOfEmpty = SizeOf(Empty);

    /// <summary>With a comma.</summary>
    private static int SizeOf(LoggedChange change) => SizeOf(Empty with { Changes = [change] }) - SizeOfEmpty + 1;

    /// <summary>What the reader reads of one record.</summary>
    private sealed class Judged(LogReading reading, long moment)
    {
        private readonly HashSet<Uuid> _parts = [];   // the nodes of the parts that they read, besides changes
        private bool _reads, _matches;

        /// <summary>A part of it was left out.</summary>
        public bool More { get; private set; }

        /// <summary>They read about the account that it was made for.</summary>
        public bool ReadsAccount { get; private set; }

        /// <summary>It concerns a node about which they read, and which the search looks for.</summary>
        public bool IsThere => _reads && (_matches || reading._node is null);

        /// <summary>That it concerns the account that it was made for, or the root.</summary>
        public void Concerns(Uuid? node)
        {
            if (node is not { } id || !MayRead(id))
                return;
            ReadsAccount = true;
            _parts.Add(id);
        }

        /// <summary>Whether they read a part of it that belongs to a node, other than a change.</summary>
        public bool ReadsPart(Uuid node)
        {
            var reads = Reads(node);
            if (reads)
                _parts.Add(node);
            return reads;
        }

        /// <summary>Whether they read a change of a node.</summary>
        public bool Reads(Uuid node)
        {
            var reads = MayRead(node);
            More |= !reads;
            return reads;
        }

        private bool MayRead(Uuid node)
        {
            if (reading._readsAll && reading._node is null)
                return _reads = true;
            var (gone, there) = reading.PlaceOf(node, moment);
            if (!reading._readsAll && !reading._access!.On(reading._world, there).Holds(Core.Audit.Name))
                return false;
            if (reading._node is { } wanted)
                _matches |= node == wanted || gone.Any(g => g.Node == wanted) || reading._world.IsUnder(there, wanted);
            return _reads = true;
        }

        /// <summary>That these nodes are in the entry, for those that are no longer there.</summary>
        public void NoteRemoved(IEnumerable<Uuid> changed)
        {
            foreach (var (node, deleted) in _parts.Concat(changed).Distinct().SelectMany(n => reading.PlaceOf(n, moment).Gone))
                reading._removed[node] = Math.Max(deleted, reading._removed.GetValueOrDefault(node));
        }
    }

    // ---- where a node was (E7) ----

    /// <summary>The node as it was at a commit: the nodes from it upwards that are no longer there, each with the commit that deleted it, and the nearest one that still is.</summary>
    private (IReadOnlyList<(Uuid Node, long Deleted)> Gone, Uuid There) PlaceOf(Uuid node, long moment)
    {
        List<(Uuid, long)> gone = [];
        while (node != Core.RootId)
        {
            var lives = LivesOf(node);
            var next = 0;   // the first time after the moment that it was created or deleted
            while (next < lives.Count && lives[next].Commit <= moment)
                next++;
            var was = next > 0 && lives[next - 1].After is not null;
            var ended = next < lives.Count && lives[next].After is null ? next : next > 0 && !was ? next - 1 : -1;
            if (ended < 0)
                return (gone, was || (lives.Count == 0 && !IsMemory(node)) ? node : Core.RootId);   // on a node that never existed, no one holds anything but on the root
            gone.Add((node, lives[ended].Commit));
            (node, moment) = (Uuid.Parse(lives[ended].Before!.Trim('"')), Math.Min(moment, lives[ended].Commit));   // the node above it was there for as long
        }
        return (gone, node);
    }

    private bool IsMemory(Uuid node) => _schema.Find(_world.Find(node))?.Type.Memory ?? false;

    private IReadOnlyList<(long Commit, string? Before, string? After)> LivesOf(Uuid node)
    {
        if (!_lives.TryGetValue(node, out var lives))
            _lives.Add(node, lives = [.. _log.Lives(node).Where(l => l.Commit <= _world.Sequence)]);
        return lives;
    }

    /// <summary>The node, and all nodes that are or were under it. Null: they are too many to look up.</summary>
    private HashSet<Uuid>? Under(Uuid node)
    {
        var (found, next) = (new HashSet<Uuid> { node }, new Queue<Uuid>([node]));
        while (next.TryDequeue(out var above))
        {
            foreach (var id in _world.Having(EveryNode.Parent, above).Concat(_log.DeletedUnder(above)).Where(found.Add))
                next.Enqueue(id);
            if (found.Count > MostNodes)
                return null;
        }
        return found;
    }

    /// <summary>What clients show of a node that is no longer there.</summary>
    private IEnumerable<Fact> FactsOf(Uuid node, long deleted) => _log.Changes(deleted, node)
        .Where(c => c.Property is EveryNode.Type or EveryNode.Parent || c.Property == Core.Name.Name)
        .Select(c => new Fact(node, c.Property, null, c.Before));
}
