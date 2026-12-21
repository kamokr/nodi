using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Strom.Tests.Cctv;
using static Strom.Tests.Folder;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>
/// A server in a file whose requests are recorded as the Gateway records them, and a simple model of its audit log. The model
/// remembers the world after every commit, and concludes from these worlds what each account reads (Audit's E5 to E8).
/// </summary>
internal sealed class LoggedServer : IAsyncDisposable
{
    /// <summary>No one reads it, so no entry holds its values (E8).</summary>
    public static readonly Property<string> Internal = new("X.Internal") { Read = Permission.Nobody, Write = LiveView };

    public static readonly Property<string> Target = new("X.Target") { Required = true };

    /// <summary>An action on a recorder that changes another node, so that someone can read of the change and not of the action.</summary>
    public static readonly NodeAction Touch = new("X.Touch", LiveView) { Arguments = [Target], AsServer = true };

    private static readonly Module Extra = new("X")
    {
        Extensions = [new Extension(Channel) { Read = LiveView, Manage = LiveView, Properties = [Internal] }, new Extension(Recorder) { Read = LiveView, Manage = LiveView, Actions = [Touch] }],
    };

    private static readonly IPAddress Address = IPAddress.Parse("192.0.2.7");

    private readonly Folder _folder = new();
    private readonly byte[] _key = FileServer.NewKey();
    private readonly List<World> _worlds = [];          // after each commit, in their order; a restart takes away the last ones if they stored nothing
    private readonly List<DateTimeOffset> _times = [];  // when each world began
    private readonly List<Made> _made = [];
    private readonly List<StoredCommit> _stored = [];   // since the last look
    private readonly Random _random;
    private FileServer _server = null!;

    private LoggedServer(int seed) => _random = new(seed);

    /// <summary>What the log has a record of.</summary>
    /// <param name="Moment">The world after it.</param>
    private sealed record Made(int Moment, StoredCommit? Commit = null, RequestRecord? Request = null, SignInRecord? SignIn = null)
    {
        public DateTimeOffset Time => Commit?.Time ?? Request?.Ended ?? SignIn!.Time;

        /// <summary>Null: the server, or a login that no account has.</summary>
        public Uuid? Account => Commit is not null ? Commit.Account : Request is not null ? Request.Account : SignIn!.Account;

        public bool IsRefused => Commit is null && (Request is { Why: not null } || SignIn is { Outcome: not SignInOutcome.SignedIn });
    }

    public TestTime Time { get; } = new();
    public string Path => _folder.File("strom.db");
    public Engine Engine => _server.Engine;
    public SqliteStore Store => _server.Store;

    /// <summary>How many records there are, in the order in which they were made.</summary>
    public int Count => _made.Count;

    public Reader Read(Uuid? account = null) => Engine.Read(account);

    /// <param name="setup">More of the tree.</param>
    public static async Task<LoggedServer> StartAsync(int seed = 1, Action<Scope>? setup = null)
    {
        var server = new LoggedServer(seed);
        await server.OpenAsync();
        foreach (var fill in new[] { Fill, setup }.OfType<Action<Scope>>())
            Assert.IsNull(await server.DoAsync(null, fill));
        return server;
    }

    private async Task OpenAsync()
    {
        _server = await FileServer.StartAsync(Path, [_key], setup: s => { Cctv.LoadInto(s); s.Load(Extra).Handle(Touch, TouchAsync); }, time: Time, through: store => new Recording(store, _stored.Add));
        while (_worlds.Count > 0 && _worlds[^1].Sequence > Engine.Sequence)
            _worlds.RemoveAt(_worlds.Count - 1);
        _times.RemoveRange(_worlds.Count, _times.Count - _worlds.Count);
        for (var i = _made.Count - 1; i >= 0 && _made[i].Moment >= _worlds.Count; i--)
            _made[i] = _made[i] with { Moment = Math.Max(_worlds.Count - 1, 0) };
        if (_worlds.Count == 0)
            Add(Engine.Read().World);
        foreach (var commit in _stored)   // the kernel's own, at the first start
            _made.Add(new(0, commit));
        _stored.Clear();
    }

    private static Task TouchAsync(ActionContext c)
    {
        c.Scope.Set(Uuid.Parse(c.Arguments.Get(Target)!), Core.Name, $"touched at {c.Engine.Sequence}");
        return Task.CompletedTask;
    }

    /// <summary>Stops the server and starts it again from its file. What was waiting is then in the log.</summary>
    public async Task RestartAsync()
    {
        await _server.DisposeAsync();
        await OpenAsync();
    }

    // ---- what happens ----

    /// <summary>Writes that no request makes.</summary>
    /// <returns>Null: they are committed.</returns>
    public async Task<Refused?> DoAsync(Uuid? account, Action<Scope> work)
    {
        Refused? refused = null;
        try
        {
            await Engine.DoAsync(work, account);
        }
        catch (Refused e)
        {
            refused = e;
        }
        Remember();
        return refused;
    }

    /// <summary>A request of a client, recorded as the Gateway does.</summary>
    /// <param name="recorded">The request as its record holds it, with secrets as <c>true</c>. Null: it did not fit.</param>
    /// <param name="work">Is given the id of the record.</param>
    /// <returns>Null: it succeeded.</returns>
    public async Task<Refused?> RequestAsync(Uuid account, string? recorded, Func<Uuid, Task> work)
    {
        var (id, arrived, refused) = (Uuid.NewRandom(), Time.Now, (Refused?)null);
        try
        {
            await work(id);
        }
        catch (Refused e)
        {
            refused = e;
        }
        var commit = Remember();
        var record = new RequestRecord(id, arrived, Time.Now, account, Address, recorded, recorded?.Length ?? 100_000, refused is null ? null : JsonNamingPolicy.SnakeCaseLower.ConvertName(refused.Why.ToString()), refused?.Name);
        Store.Add(record);
        if (commit is null)
            _made.Add(new(_worlds.Count - 1, null, record));
        else
        {
            Assert.AreEqual(id, commit.Commit!.Request);
            _made[^1] = commit with { Request = record };
        }
        return refused;
    }

    public Task<Refused?> WriteAsync(Uuid account, string? recorded, Action<Scope> work) => RequestAsync(account, recorded, id => Engine.DoAsync(work, account, request: id));

    public void SignIn(SignInRecord record)
    {
        Store.Add(record);
        _made.Add(new(_worlds.Count - 1, SignIn: record));
    }

    /// <returns>The commit that has been stored since the last look.</returns>
    private Made? Remember()
    {
        var world = Engine.Read().World;
        if (world.Sequence != _worlds[^1].Sequence)
            Add(world);
        Assert.IsLessThanOrEqualTo(1, _stored.Count);
        if (_stored.Count == 0)
            return null;
        _made.Add(new(_worlds.Count - 1, _stored[0]));
        _stored.Clear();
        return _made[^1];
    }

    private void Add(World world)
    {
        _worlds.Add(world);
        _times.Add(Time.Now);
    }

    /// <summary>Deletes the records from before a time (E10), so that the log no longer says where the nodes were that were deleted before it.</summary>
    /// <returns>How many rows were deleted.</returns>
    public async Task<long> DeleteRecordsAsync(DateTimeOffset before)
    {
        _places.Clear();
        _forgotten = before;
        return await Store.DeleteRecordsAsync(before);
    }

    /// <summary>Waits until the store has written every record, which it does each second.</summary>
    public async Task WrittenAsync()
    {
        var expected = _made.Count(m => m.Request is not null || m.SignIn is not null);
        using var db = Open(Path);
        for (var i = 0; (long)Scalar(db, "SELECT count(*) FROM Records")! < expected; i++)
        {
            Assert.IsLessThan(1000, i, "the records are not written");
            await Task.Delay(20);
        }
    }

    // ---- at random ----

    private static readonly string[] Ambits = Several("ambit", 5), Recorders = Several("recorder", 5), Cameras = Several("camera", 6), Groups = Several("group", 3), Lists = Several("list", 3), Sessions = Several("session", 3), Guests = Several("guest", 3);
    private static readonly string[] Places = ["root", "north", "A", "B", .. Ambits];
    private static readonly string[] All = [.. Places, .. Recorders, .. Cameras, .. Groups, .. Lists, .. Sessions, .. Guests, "ra", "rb", "a1", "a2", "b1", "b2", "ga", "olga", "tom", "operator", "nothing"];

    private static string[] Several(string name, int count) => [.. Enumerable.Range(1, count).Select(i => $"{name} {i}")];

    private T Any<T>(IReadOnlyList<T> of) => of[_random.Next(of.Count)];

    /// <summary>One thing that happens: a request of any kind, refused or not, a sign-in, or a commit of the server. The ids of deleted nodes are used again.</summary>
    public async Task HappenAsync(IReadOnlyList<Uuid> accounts)
    {
        if (_random.Next(3) > 0)   // some things happen at the same time
            Time.Now += TimeSpan.FromMilliseconds(_random.Next(1, 4000));
        var guests = Guests.Select(Id).ToList();   // accounts that come and go
        var account = Any([.. accounts, .. guests.Where(g => Read().Find(g) is not null)]);
        switch (_random.Next(20))
        {
            case 0:
                await DoAsync(null, s => s.Create(Session, Id(Any(Places)), v => v.Set(Recorded, Id(Any(Recorders))), Id(Any([.. Sessions, .. Recorders]))));   // also with the id of a recorder that was deleted
                break;
            case 1:
                await DoAsync(null, s => s.Set(Id(Any(Cameras)), State, Any([RecorderState.Online, RecorderState.Offline])));
                break;
            case 2:
                var known = _random.Next(3) > 0;
                var (outcome, by) = Any<(SignInOutcome, SignInCount?)>(known
                    ? [(SignInOutcome.SignedIn, null), (SignInOutcome.WrongPassword, null), (SignInOutcome.Throttled, SignInCount.LoginAndAddress)]
                    : [(SignInOutcome.NoSuchLogin, null), (SignInOutcome.Throttled, SignInCount.Address)]);
                SignIn(new(Time.Now, Address, known ? account : null, known ? "login" : null, outcome, by));
                break;
            case 3:
                var search = new JsonObject { ["id"] = 1, ["op"] = "log" };
                if (_random.Next(2) == 0)
                    search["node"] = Id(Any(All)).ToString();
                if (_random.Next(2) == 0)
                    search["account"] = Any([.. accounts, .. guests]).ToString();
                var allowed = _random.Next(3) > 0;
                await RequestAsync(account, search.ToJsonString(), _ => allowed ? Task.CompletedTask : throw new Refused(Why.Forbidden, "Strom.Forbidden", "No."));
                break;
            case 4 or 5:
                await InvokeAsync(account);
                break;
            case 6 or 7:
                var write = RandomWrite();
                await DoAsync(null, write.Do);
                break;
            default:
                var writes = Enumerable.Range(0, _random.Next(1, 5)).Select(_ => RandomWrite()).ToList();
                var request = new JsonObject { ["id"] = 3, ["op"] = "write", ["writes"] = new JsonArray([.. writes.Select(w => w.Recorded)]) };
                await WriteAsync(account, request.ToJsonString(), s => writes.ForEach(w => w.Do(s)));
                break;
        }
    }

    private async Task InvokeAsync(Uuid account)
    {
        var (action, on) = Any([(Identify, Any(Recorders)), (Identify, "ra"), (GetDeviceInfo, Any(Recorders)), (Export, "rb"), (Core.SetPassword, "olga"), (Touch, Any([.. Recorders, "ra", "rb"]))]);
        var arguments = action == Export ? new JsonObject { [Exported.Name] = new JsonArray(Id("b1").ToString()) }
            : action == Touch ? new JsonObject { [Target.Name] = Id(Any([.. Cameras, .. Ambits, "a1", "b1", "olga"])).ToString() }
            : action == Core.SetPassword ? new JsonObject { [Core.NewPassword.Name] = "a new horse battery staple" } : null;
        var recorded = new JsonObject { ["id"] = 2, ["op"] = "invoke", ["node"] = Id(on).ToString(), ["action"] = action.Name };
        if (arguments is not null)
            recorded["arguments"] = action == Core.SetPassword ? new JsonObject { [Core.NewPassword.Name] = true } : arguments.DeepClone();
        await RequestAsync(account, recorded.ToJsonString(), id => Engine.InvokeAsync(account, Id(on), action.Name, arguments?.ToJsonString(), request: id));
    }

    private sealed record Written(JsonObject Recorded, Action<Scope> Do);

    private Written RandomWrite()
    {
        var name = $"n{_random.Next(10_000)}";
        return _random.Next(14) switch
        {
            0 or 1 => Creates(Core.Ambit, Any(Places), Ambits, new() { [Core.Name.Name] = name }),
            2 or 3 => Creates(Recorder, Any(Places), Recorders, new() { [Host.Name] = name, [Password.Name] = "device" }),
            4 or 5 => Creates(Channel, Any([.. Recorders, "ra", "rb"]), Cameras, new() { [Core.Name.Name] = name, [Internal.Name] = "inside" }),
            6 => Creates(Group, Any([.. Places, .. Groups]), Groups, new() { [Core.Name.Name] = name }),
            7 => Creates(FavouriteList, Any(["olga", "tom", "boss"]), Lists, new() { [Core.Name.Name] = name }),
            8 => Sets(Any(All), Core.Name, name),
            9 when _random.Next(2) == 0 => Sets(Any([.. Recorders, "ra", "rb"]), Password, name),
            9 => Sets(Any([.. Cameras, "a1", "b1"]), Internal, name),
            10 => Creates(Core.Account, Any(Places), Guests, new() { [Core.Name.Name] = name, [Core.Login.Name] = name }),
            11 => Puts(Id(Any([.. Groups, "ga"])), Id(Any([.. Cameras, "a1", "a2"]))),
            _ => Deletes(Id(Any([.. Ambits, .. Recorders, .. Cameras, .. Groups, .. Lists, .. Sessions, .. Guests, "rb"]))),
        };

        Written Creates(NodeType type, string parent, string[] ids, JsonObject values)
        {
            var (under, id, recorded) = (Id(parent), Id(Any(ids)), values.DeepClone().AsObject());
            if (recorded.ContainsKey(Password.Name))
                recorded[Password.Name] = true;
            return new(new() { ["do"] = "create", ["type"] = type.Name, ["parent"] = under.ToString(), ["node"] = id.ToString(), ["values"] = recorded }, s => s.Create(type.Name, under, values.ToJsonString(), id));
        }

        Written Sets(string node, Property property, string value)
            => new(new() { ["do"] = "set", ["node"] = Id(node).ToString(), ["property"] = property.Name, ["value"] = property == Password ? true : value }, s => s.Set(Id(node), property.Name, $"\"{value}\""));

        static Written Puts(Uuid group, Uuid channel)
            => new(new() { ["do"] = "put", ["node"] = group.ToString(), ["property"] = Channels.Name, ["key"] = channel.ToString() }, s => s.Put(group, Channels.Name, channel.ToString(), null));

        static Written Deletes(Uuid node) => new(new() { ["do"] = "delete", ["node"] = node.ToString() }, s => s.Delete(node));
    }

    /// <summary>What a search looks for, at random.</summary>
    public LogSearch RandomSearch(IReadOnlyList<Uuid> accounts)
    {
        return new()
        {
            From = At(), To = At(), Account = _random.Next(4) == 0 ? Any([.. accounts, .. Guests.Select(Id)]) : null, Node = _random.Next(2) == 0 ? Id(Any(All)) : null, Refused = _random.Next(5) == 0,
            Limit = _random.Next(3) == 0 ? _random.Next(1, 8) : _random.Next(1, LogSearch.MostEntries + 1),
        };

        DateTimeOffset? At() => _random.Next(4) == 0 ? _made[_random.Next(_made.Count)].Time : null;
    }

    // ---- the model ----

    /// <summary>What an account finds: the entries, newest first, and what the pages say about the nodes in them that are no longer there.</summary>
    /// <param name="account">Null: the server.</param>
    /// <param name="made">Among this many of the first records.</param>
    public (List<LogEntry> Entries, HashSet<string> Removed) Expected(Uuid? account, LogSearch search, int? made = null)
    {
        var (view, entries, removed) = (Read(account), new List<LogEntry>(), new Dictionary<Uuid, (NodeFacts Was, int At)>());
        var inOrder = _made.Take(made ?? _made.Count).Select((m, i) => (Made: m, Number: m.Commit?.Number ?? i))
            .OrderByDescending(m => m.Made.Time).ThenBy(m => m.Made.Commit is null).ThenByDescending(m => m.Number).Select(m => m.Made);
        foreach (var record in inOrder)
        {
            var (concerns, matches, parts, more) = (false, false, new HashSet<Uuid>(), false);
            var readsMaker = (record.Account ?? (record.Commit is null ? Core.RootId : null)) is { } maker && Reads(maker);
            var request = record.Request is { } r ? new LoggedRequest(r.Arrived, r.Address, r.Request is null ? null : Filtered(r.Request, Shows), r.Size) : null;
            LogEntry entry = record switch
            {
                { Commit: { } c } => new CommitEntry(c.Time, false, c.Number, c.Account, c.AsServer, c.Action is { } action && Shows(action.Node) ? action : null, Sorted(Changes(record.Moment, c).Where(change => Shows(change.Node))), request),
                { Request: { } q } => new RequestEntry(q.Ended, false, q.Account, request!, q.Why is null ? null : new(q.Why, q.Name!)),
                _ => new SignInEntry(record.Time, false, record.Account, record.SignIn!.Address, record.SignIn.Login, record.SignIn.Outcome, record.SignIn.RefusedBy),
            };
            if (!concerns || !matches || record.Time < search.From || record.Time >= search.To || (search.Refused && !record.IsRefused) || (search.Account is { } by && !(readsMaker && record.Account == by)))
                continue;
            entries.Add(entry with { More = more });
            foreach (var (node, was, at) in parts.SelectMany(p => PlaceOf(p, record.Moment).Gone).Where(g => !removed.TryGetValue(g.Node, out var other) || g.At > other.At))
                removed[node] = (was, at);   // of a node that was deleted several times, the last one

            bool Reads(Uuid node)
            {
                var place = PlaceOf(node, record.Moment);
                if (account is not null && !(view.Find(place.There)?.May.Contains(Core.Audit) ?? false))
                    return false;
                parts.Add(node);
                matches |= search.Node is not { } wanted || place.Up.Contains(wanted);
                return concerns = true;
            }

            bool Shows(Uuid node)
            {
                var reads = Reads(node);
                more |= !reads;
                return reads;
            }
        }
        return (entries, [.. removed.SelectMany(r => new[] { EveryNode.Type, EveryNode.Parent, Core.Name.Name }.Where(p => r.Value.Was[p] is not null).Select(p => Randomly.Text(new(r.Key, p, null, r.Value.Was[p]!.ToJson()))))]);
    }

    /// <summary>What each cell that a commit wrote or removed held before and after, from the worlds.</summary>
    private IEnumerable<LoggedChange> Changes(int moment, StoredCommit commit) => commit.Written.Concat(commit.TakenOut).Select(cell => cell.Property == Internal.Name
        ? new LoggedChange(cell.Node, cell.Property, cell.Key, null, null, IsWithheld: true)
        : new LoggedChange(cell.Node, cell.Property, cell.Key, moment == 0 ? null : HeldIn(_worlds[moment - 1], cell), HeldIn(_worlds[moment], cell)));

    private static string? HeldIn(World world, Fact cell)
    {
        var held = world.Find(cell.Node)?.All.Where(f => f.Property == cell.Property && (f.Key.IsNone ? null : f.Key.ToString()) == cell.Key).Select(f => f.Held).SingleOrDefault();
        return held is null or { IsNothing: true } ? null : cell.Property == Password.Name || cell.Property == Core.Password.Name ? "true" : held.ToJson();
    }

    private readonly Dictionary<(Uuid, int, int), Place> _places = [];
    private DateTimeOffset _forgotten;

    /// <param name="Up">The node and those above it, as they were, and as they are above the nearest one that is still there.</param>
    /// <param name="Gone">Those of them that are no longer there, as they were in the last world that had them.</param>
    /// <param name="There">The nearest one that still is.</param>
    private sealed record Place(HashSet<Uuid> Up, List<(Uuid Node, NodeFacts Was, int At)> Gone, Uuid There);

    /// <summary>E7, from the worlds themselves: a node is still there if it has been in every world since.</summary>
    private Place PlaceOf(Uuid node, int moment)
    {
        if (node == Core.RootId)
            return new([node], [], node);
        if (_places.TryGetValue((node, moment, _worlds.Count), out var known))
            return known;
        var at = moment;
        while (at >= 0 && StoredIn(at, node) is null)
            at--;
        if (at < 0)   // it was not there yet, or the log cannot know about it
            return _places[(node, moment, _worlds.Count)] = new([node, Core.RootId], [], Core.RootId);
        var (parent, lived) = (StoredIn(at, node)!.Parent, at);
        while (at < _worlds.Count && StoredIn(at, node) is not null)   // to when it was deleted
            at++;
        var isGone = at < _worlds.Count;
        if (isGone && _times[at] < _forgotten)
            return _places[(node, moment, _worlds.Count)] = new([node, Core.RootId], [], Core.RootId);
        var above = PlaceOf(parent, lived);
        return _places[(node, moment, _worlds.Count)] = new([node, .. above.Up], isGone ? [(node, StoredIn(at - 1, node)!, at), .. above.Gone] : [], isGone ? above.There : node);
    }

    private NodeFacts? StoredIn(int world, Uuid node) => _worlds[world].Find(node) is { } facts && facts.TypeJson != $"\"{Session.Name}\"" ? facts : null;

    /// <summary>What the reader reads of a request (E6), with the values that E8 allows.</summary>
    private static string Filtered(string json, Func<Uuid, bool> shows)
    {
        var request = JsonNode.Parse(json)!.AsObject();
        if (request["writes"] is JsonArray writes)
        {
            var parents = new Dictionary<Uuid, Uuid>();
            foreach (var create in writes.Where(w => (string)w!["do"]! == "create"))
                parents.TryAdd(IdIn(create!, "node"), IdIn(create!, "parent"));
            var shown = writes.Where(w => shows(OwnerOf(IdIn(w!, "node"), 0))).Select(w => w!.DeepClone().AsObject()).ToList();
            foreach (var write in shown)
            {
                if ((string?)write["property"] == Internal.Name)
                    write["value"] = true;
                if (write["values"] is JsonObject values && values.ContainsKey(Internal.Name))
                    values[Internal.Name] = true;
            }
            request["writes"] = new JsonArray([.. shown]);

            Uuid OwnerOf(Uuid node, int steps) => parents.TryGetValue(node, out var parent) && steps < parents.Count + 1 ? OwnerOf(parent, steps + 1) : node;
        }
        else
        {
            string[][] parts = request.ContainsKey("action") ? [["node", "action", "arguments"]] : [["node"], ["account"]];
            foreach (var part in parts.Where(p => request.ContainsKey(p[0]) && !shows(IdIn(request, p[0]))))
                foreach (var member in part)
                    request.Remove(member);
        }
        return request.ToJsonString();

        static Uuid IdIn(JsonNode o, string member) => Uuid.Parse((string)o[member]!);
    }

    /// <summary>In an order that does not depend on how they are read.</summary>
    public static IReadOnlyList<LoggedChange> Sorted(IEnumerable<LoggedChange> changes) => [.. changes.OrderBy(c => c.Node).ThenBy(c => c.Property, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal)];

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _folder.Dispose();
    }

    /// <summary>The store, which also passes on what it was told.</summary>
    private sealed class Recording(SqliteStore store, Action<StoredCommit> stored) : IStore, IAuditLog
    {
        public Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled) => store.LoadAsync(found, cancelled);

        public async Task SaveAsync(StoredCommit commit)
        {
            await store.SaveAsync(commit);
            stored(commit);
        }

        public void Add(RequestRecord record) => store.Add(record);
        public void Add(SignInRecord record) => store.Add(record);
        public ILogReader Read() => store.Read();
    }
}
