namespace Nodi;

/// <summary>
/// Reads one world, the one that existed when it began, with its own writes on top (S1). It commits them if it would still read
/// the same (S2). It holds no resources, no lock and no connection, and does not need to be closed. It is for one thread at a time.
/// </summary>
public sealed class Scope : Reader
{
    private readonly Engine _engine;
    private readonly List<Step> _steps = [];
    private Existence _existence;

    internal Scope(Engine engine, Uuid? account, bool asServer) : base(engine.Schema)
    {
        (_engine, Account, AsServer) = (engine, account, asServer);
        (Base, AccessThen) = engine.Look(account);
        _existence = new Existence(Schema, Base);
    }

    /// <summary>The account it acts for. Null: the server itself.</summary>
    public Uuid? Account { get; }

    /// <summary>It acts for the account, but sees everything, and needs no permission.</summary>
    public bool AsServer { get; }

    // ---- writing: nothing happens before the commit ----

    /// <summary>A new node. What <paramref name="values"/> leaves out gets its initial value.</summary>
    /// <param name="id">Chosen by a caller that may have to repeat the creation. Otherwise a new id is generated.</param>
    public Uuid Create(NodeType type, Uuid parent, Action<Values>? values = null, Uuid? id = null)
    {
        var node = id ?? Uuid.NewRandom();
        if (!node.IsRandom)
            throw new Refused(Refusals.NotRandom(node));
        if (Writes.ContainsKey(Cell.Fact(node, EveryNode.Type)))
            throw new Refused(Refusals.IsTaken(node));
        var members = Schema.Find(type) ?? throw new Refused(Refusals.NoType(type.Name));
        var given = new Values();
        values?.Invoke(given);
        Write([
            new(Cell.Fact(node, EveryNode.Type), new Held(members.TypeJson)),
            new(Cell.Fact(node, EveryNode.Parent), new Held(parent)),
            .. given.Facts.All.Select(f => new Write(Declared(node, f.Property, f.Key), f.Held)),
        ]);
        GiveInitialValues(node, members);
        return node;
    }

    /// <param name="value">Null: it holds nothing any more.</param>
    public void Set<T>(Uuid node, Property<T> property, T? value) => Write(node, property, default, value is null ? Held.Nothing : property.Hold(value));

    /// <param name="target">Null: it no longer refers to a node.</param>
    public void Set(Uuid node, Ref reference, Uuid? target) => Write(node, reference, default, target is { IsEmpty: false } id ? new Held(id) : Held.Nothing);

    /// <summary>Makes the property hold nothing.</summary>
    public void Clear<T>(Uuid node, Property<T> property) => Write(node, property, default, Held.Nothing);
    /// <summary>Makes the reference refer to no node.</summary>
    public void Clear(Uuid node, Ref reference) => Write(node, reference, default, Held.Nothing);

    /// <summary>Puts an element in the map, or replaces the element with the same key.</summary>
    public void Put<T>(Uuid node, Map<T> map, string key, T value) => Write(node, map, Values.KeyIn(map, key), map.Hold(value));
    /// <summary>Removes the element with this key from the map.</summary>
    public void Remove<T>(Uuid node, Map<T> map, string key) => Write(node, map, Values.KeyIn(map, key), null);

    /// <summary>Puts the node at the end of the list, or directly before or after another node in it. A node that is already in the list moves there.</summary>
    public void Put(Uuid node, Refs list, Uuid target, Uuid? before = null, Uuid? after = null)
    {
        if (before is not null && after is not null)
            throw new ArgumentException("Before one node or after one, not both.", nameof(before));
        // the position is among the nodes that the writer sees; finding it does not count as reading, so two scopes can arrange a list at the same time
        Holder holder = new WorldReader(Schema, _existence, Access).Find(node) is { } there ? there : new Values();
        var rank = Values.RankIn(holder, list, target, before, after) ?? throw new Refused(Refusals.NotInList(node, list, (before ?? after)!.Value));
        Write(node, list, target, new Held(rank));
    }

    /// <summary>Removes the node from the list.</summary>
    public void Remove(Uuid node, Refs list, Uuid target) => Write(node, list, target, null);

    /// <summary>Puts the node in the list with a value of its own, or replaces its value if the list already contains it.</summary>
    public void Put<T>(Uuid node, Refs<T> list, Uuid target, T value) => Write(node, list, target, list.Hold(value));
    /// <summary>Removes the node from the list.</summary>
    public void Remove<T>(Uuid node, Refs<T> list, Uuid target) => Write(node, list, target, null);

    /// <summary>
    /// Deletes the node when the scope commits, with what cannot exist without it and the references to all of it, as they
    /// are then (N4). From now on the node has no type in the scope, so it is not there, and neither is anything that cannot exist without it.
    /// </summary>
    public void Delete(Uuid node)
    {
        var type = Cell.Fact(node, EveryNode.Type);
        if (Writes.TryGetValue(type, out var created) && created is not null)
            throw new Refused(Refusals.WouldNotExist(node));   // what a commit creates exists after it
        Write([new(type, null)]);
    }

    /// <summary>Creates a file, which this scope and those that <see cref="Renew"/> makes of it can write into properties. It is deleted after a while if none of them commits it (Files' B4).</summary>
    /// <param name="name">One that <see cref="FileRef.IsName"/> allows.</param>
    /// <param name="mediaType">One that <see cref="FileRef.IsMediaType"/> allows.</param>
    /// <param name="content">Read to its end.</param>
    /// <exception cref="Refused"><see cref="Why.Invalid"/>: the server does not hold files.</exception>
    public async Task<FileRef> CreateFileAsync(string name, string mediaType, Stream content, CancellationToken cancelled = default)
    {
        var file = await _engine.CreateFileAsync(name, mediaType, content, cancelled).ConfigureAwait(false);
        Files.Add(file);
        return file;
    }

    /// <summary>Sends a signal, which the followers of the node deliver if the commit succeeds.</summary>
    public void Send(Uuid node, Signal signal, Action<Values>? values = null)
    {
        var payload = new Values();
        values?.Invoke(payload);
        Signals.Add(new SentSignal(node, Schema.FindSignal(signal.Name) ?? signal, payload));   // the loaded one says who receives it
    }

    // ---- what a person saw when they made their decision: a Conflict if it has changed since ----

    /// <param name="seen">Null: nothing.</param>
    public void Expect<T>(Uuid node, Property<T> property, T? seen) => Expect(node, property, default, property.Seen(seen));
    /// <summary>That the element with this key held this value.</summary>
    /// <param name="seen">Null: there was no such element.</param>
    public void Expect<T>(Uuid node, Map<T> map, string key, T? seen) => Expect(node, map, Values.KeyIn(map, key), map.Seen(seen));
    /// <summary>That the reference referred to this node.</summary>
    /// <param name="seen">Null: to none.</param>
    public void Expect(Uuid node, Ref reference, Uuid? seen) => Expect(node, reference, default, seen is { IsEmpty: false } id ? new Held(id) : null);
    /// <summary>That the list held this value for the node.</summary>
    /// <param name="seen">Null: the list did not contain the node.</param>
    public void Expect<T>(Uuid node, Refs<T> list, Uuid target, T? seen) => Expect(node, list, target, list.Seen(seen));

    /// <summary>That a list contains a node, or does not.</summary>
    public void Expect(Uuid node, Refs list, Uuid target, bool seen)
    {
        if (seen != (Find(node) is { } there && HeldIn(there, list, target) is not null))
            throw new Refused(Refusals.NotAsSeen(node, list));
    }

    /// <summary>That the property held nothing, also for a number or another value type.</summary>
    public void ExpectNothing(Uuid node, Property property)
    {
        if (Find(node)?.Has(property) ?? false)
            throw new Refused(Refusals.NotAsSeen(node, property));
    }

    private void Expect(Uuid node, Property property, Key key, Held? seen)
    {
        if (!Held.AreSame(seen, Find(node) is { } there ? HeldIn(there, property, key) : null))
            throw new Refused(Refusals.NotAsSeen(node, property));
    }

    // ---- the same with names and JSON from outside the server (W9) ----
    // A name is one that the loaded modules declare, and a value is deserialized strictly as the declared type: a member that a
    // record does not declare, or a member given twice, makes the value invalid. An element is found by its key in a map, or by
    // the id of the node that it refers to in a Refs or a Refs<T>.

    /// <inheritdoc cref="Create(NodeType, Uuid, Action{Values}?, Uuid?)"/>
    /// <param name="values">A values object: a member for each property, by its name, that holds the property's JSON. Null for a member: the property holds nothing.</param>
    public Uuid Create(string type, Uuid parent, string? values, Uuid id)
    {
        var members = Schema.FindMembers(type) ?? throw new Refused(Refusals.NoType(type));
        return Create(members.Type, parent, values is null ? null : v => v.ReadStrictly(values, members.Find, name => Refusals.NoProperty(id, type, name)), id);
    }

    /// <param name="json">The value, or for a <see cref="Ref"/>, the id of the node that it refers to. Null: it holds nothing any more.</param>
    public void Set(Uuid node, string property, string? json)
    {
        var declared = Named(node, property);
        Write(node, declared, default, declared.HasElements ? throw new Refused(Refusals.NoValue(declared)) : json is null ? Held.Nothing : declared.ReadStrictly(json));
    }

    /// <param name="json">The value of an element of a map or a <see cref="Refs{T}"/>. Null for a <see cref="Refs"/>, which puts the node at the end, or directly before or after another one.</param>
    public void Put(Uuid node, string property, string key, string? json, Uuid? before = null, Uuid? after = null)
    {
        var declared = Named(node, property);
        if (declared is Refs list && json is null)
            Put(node, list, TargetIn(list, key), before, after);
        else if (declared is { HasElements: true } and not Refs && json is not null && before is null && after is null)
            Write(node, declared, KeyIn(declared, key), declared.ReadStrictly(json));
        else
            throw new Refused(Refusals.NoValue(declared));
    }

    /// <summary>Removes an element of the property with this name.</summary>
    /// <param name="key">The key of an element of a map, or the id of the node that an element of a list refers to.</param>
    public void Remove(Uuid node, string property, string key)
    {
        var declared = Named(node, property);
        Write(node, declared, declared.HasElements ? KeyIn(declared, key) : throw new Refused(Refusals.NoValue(declared)), null);
    }

    /// <param name="key">The key of an element. Null: for a property with one cell.</param>
    /// <param name="json">What the person saw, as the JSON that their copy holds. For an element of a <see cref="Refs"/>: <c>true</c> if the list contains the node, <c>false</c> if not. Null: nothing.</param>
    public void Expect(Uuid node, string property, string? key, string? json)
    {
        var declared = Named(node, property);
        if (declared is Refs list && key is not null)
            Expect(node, list, TargetIn(list, key), json is not null && NodiJson.TryRead<bool>(json, NodiJson.Strict, out var named) ? named : throw new Refused(Refusals.NoValue(list)));
        else if (declared.HasElements == key is not null)
            Expect(node, declared, key is null ? default : KeyIn(declared, key), json is null ? null : declared.SeenStrictly(json));
        else
            throw new Refused(Refusals.NoValue(declared));
    }

    /// <inheritdoc cref="ExpectNothing(Uuid, Property)"/>
    public void ExpectNothing(Uuid node, string property) => ExpectNothing(node, Named(node, property));

    /// <summary>The property with this name, as the loaded modules declare it, or <see cref="Why.Invalid"/>. The commit checks whether the node has it.</summary>
    private Property Named(Uuid node, string name) => Schema.FindProperty(name) ?? throw new Refused(Refusals.NoProperty(node, Find(node)?.Type.Name ?? "A node", name));

    private static Key KeyIn(Property property, string key) => property is IReference ? TargetIn(property, key) : Values.KeyIn(property, key);

    private static Uuid TargetIn(Property property, string key) => Uuid.TryParse(key, out var target) && !target.IsEmpty ? target : throw new Refused(Refusals.NoValue(property));

    // ---- the end of it ----

    /// <summary>Why a commit would be refused now. A form is a scope that asks this, and never commits.</summary>
    public IReadOnlyList<Problem> Problems() => _engine.ProblemsOf(this);

    /// <summary>
    /// A new scope with the same writes on the world as it is now. The initial values of new nodes are computed anew, and what
    /// this scope has read does not count for that one.
    /// </summary>
    public Scope Renew()
    {
        var scope = new Scope(_engine, Account, AsServer) { IsOfAction = IsOfAction, Invoked = Invoked, Request = Request, Files = Files };
        scope.Write([.. Writes.Where(w => !Given.Contains(w.Key)).Select(w => new Write(w.Key, w.Value))]);
        foreach (var node in Created)
            scope.GiveInitialValues(node, scope.MembersOf(node)!);
        scope.Signals.AddRange(Signals);
        return scope;
    }

    /// <returns>The number of the commit. If it changes nothing, that of the last one.</returns>
    /// <exception cref="Refused">None of it has taken effect.</exception>
    public Task<long> CommitAsync(CancellationToken cancelled = default)
        => IsOfAction ? throw new InvalidOperationException("The scope of an action is committed when its handler returns.") : _engine.CommitAsync(this, cancelled);

    // ---- for the kernel ----

    internal override Existence Existence => _existence;
    internal override Access? Access => AsServer ? null : AccessThen;

    /// <summary>The world when it began.</summary>
    internal World Base { get; }

    /// <summary>What the account could do then. Null: it acts for the server itself.</summary>
    internal Access? AccessThen { get; }

    /// <summary>What it has read and written, in this order.</summary>
    internal IReadOnlyList<Step> Steps => _steps;

    /// <summary>What was written last to each cell, in the order of the first writes.</summary>
    internal OrderedDictionary<Cell, Held?> Writes { get; } = [];

    /// <summary>The cells that hold initial values, which are not the creator's writes.</summary>
    internal HashSet<Cell> Given { get; } = [];

    internal IEnumerable<Uuid> Created => Writes.Where(w => w.Key.Property == EveryNode.Type && w.Value is not null).Select(w => w.Key.Node);
    internal IEnumerable<Uuid> Deleted => Writes.Where(w => w.Key.Property == EveryNode.Type && w.Value is null).Select(w => w.Key.Node);
    internal List<SentSignal> Signals { get; } = [];

    /// <summary>The files that it, or one that it renews, has created, and those that its handler received as arguments (Files' B5).</summary>
    internal HashSet<FileRef> Files { get; init; } = [];
    internal bool IsOfAction { get; init; }

    /// <summary>The action whose handler it is for, which the store is told with its commit. Null: it is not the scope of an action.</summary>
    internal ActionCall? Invoked { get; init; }

    /// <summary>The id of the record of the request that it is for, which the store is told with its commit. Null: none was given.</summary>
    internal Uuid? Request { get; init; }
    internal bool IsCommitted { get; set; }

    internal override void Note(Cell cell)
    {
        if (_steps is not [.., { Writes.Count: 0 } step])
            _steps.Add(step = new Step());
        step.Reads.Add(cell);
    }

    private void GiveInitialValues(Uuid node, Members members)
    {
        foreach (var property in members.Properties.Where(p => p.HasInitial && !Writes.ContainsKey(Cell.Fact(node, p.Name))))
        {
            if (_engine.InitialOf(property, new Node(this, node, members)) is not { } initial)
                continue;
            Write([new(Cell.Fact(node, property.Name), initial)]);
            Given.Add(Cell.Fact(node, property.Name));
        }
    }

    private void Write(Uuid node, Property property, Key key, Held? held) => Write([new(Declared(node, property.Name, key), held)]);

    internal void Write(IReadOnlyList<Write> writes)
    {
        if (IsCommitted)
            throw new InvalidOperationException("The scope has already been committed.");
        if (_steps is not [.., var step])
            _steps.Add(step = new Step());
        step.Writes.AddRange(writes);
        foreach (var (cell, held) in writes)
        {
            Writes[cell] = held;
            Given.Remove(cell);
        }
        _existence = new Existence(Schema, World.Write(writes));
    }

    /// <summary>The facts that every node has are not properties: creating and deleting write them.</summary>
    private static Cell Declared(Uuid node, string property, Key key)
        => EveryNode.Names.Contains(property) ? throw new Refused(Refusals.NoProperty(node, "A node", property)) : Cell.Fact(node, property, key);

    /// <summary>What was read, and then written.</summary>
    internal sealed class Step
    {
        public HashSet<Cell> Reads { get; } = [];
        public List<Write> Writes { get; } = [];
    }
}

/// <summary>A signal that a commit has sent, as far as its recipient is allowed to know it.</summary>
public sealed record SentSignal(Uuid Node, Signal Signal, Values Values);
