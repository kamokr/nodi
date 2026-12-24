namespace Nodi;

public sealed partial class Engine
{
    private readonly SemaphoreSlim _commits = new(1, 1);

    /// <summary>A rule's result after a commit, and what the rule read to compute it.</summary>
    private sealed record Checked(Uuid Node, Rule Rule, IReadOnlyCollection<Cell> Reads);

    private sealed record Judged(Transition? Transition, IReadOnlyList<Checked> Rules, IReadOnlyList<Problem> Problems)
    {
        public Judged(params IReadOnlyList<Problem> problems) : this(null, [], problems) { }
    }

    internal async Task<long> CommitAsync(Scope scope, CancellationToken cancelled)
    {
        if (scope.IsCommitted)
            throw new InvalidOperationException("The scope has already been committed.");
        await _commits.WaitAsync(cancelled).ConfigureAwait(false);
        var files = FilesIn(scope.Writes.Values).ToList();
        try
        {
            using var held = _unused.Hold(files);
            var judged = Judge(scope);
            if (judged.Problems.Count > 0)
                throw new Refused(judged.Problems);
            await HappenAsync(judged.Transition!, judged.Rules, scope.Signals, scope).ConfigureAwait(false);
            scope.IsCommitted = true;
            foreach (var file in files.Where(_world.Names))
                _unused.Remove(file.Id);
            return _world.Sequence;
        }
        finally
        {
            _commits.Release();
        }
    }

    internal IReadOnlyList<Problem> ProblemsOf(Scope scope) => Judge(scope).Problems;

    /// <summary>Stored first, and then there for everyone at once (S3).</summary>
    /// <param name="by">The scope that made it. Null: the server itself, without a scope.</param>
    /// <param name="isKept">Null: F4 decides.</param>
    private async Task HappenAsync(Transition transition, IReadOnlyList<Checked> rules, IReadOnlyList<SentSignal> signals, Scope? by = null, Func<Cell, bool>? isKept = null)
    {
        if (transition.Changed.Count == 0 && signals.Count == 0)
            return;
        await KeepAsync(transition, isKept ?? (c => IsKept(transition.After.Find(c.Node) is null ? transition.Before : transition.After, c)), by).ConfigureAwait(false);
        lock (_lock)
        {
            foreach (var (id, rule) in transition.Went.SelectMany(id => Schema.Find(transition.Before.Find(id))!.Rules.Select(r => (id, r))))
                _ruleReads.Remove((id, rule));
            foreach (var (id, rule, reads) in rules)
                _ruleReads.Set((id, rule), reads);
            foreach (var account in _accessReads.Of(transition.Changed))
            {
                _access.Remove(account);
                _accessReads.Remove(account);
            }
            _log[transition.After.Sequence % _log.Length] = new Logged([.. transition.Touched()], [.. signals]);
            _world = transition.After;
        }
        Interlocked.Exchange(ref _next, new(TaskCreationOptions.RunContinuationsAsynchronously)).SetResult();
    }

    /// <summary>F4.</summary>
    private bool IsKept(World world, Cell cell) => Schema.Find(world.Find(cell.Node)) is not { } type || !(type.Type.Memory || type.Find(cell.Property) is { Memory: true });

    /// <summary>The facts, and with them what the audit log needs to know of the commit: for whom, when, by which action, and what the cells held before.</summary>
    private async Task KeepAsync(Transition transition, Func<Cell, bool> isKept, Scope? by)
    {
        if (_store is null)
            return;
        var (written, takenOut, before, secrets, files) = (new List<Fact>(), new List<Fact>(), new List<Fact>(), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var cell in transition.Written.Where(isKept))
        {
            var (was, held) = (transition.Before[cell], transition.After[cell]);
            (held is null ? takenOut : written).Add(new Write(cell, held).ToFact());
            if (was?.ToJson() is not null && !MayBeSecret(cell, was))
                before.Add(new Write(cell, was).ToFact());
            if (held is { IsSecret: true } || was is { IsSecret: true })
                secrets.Add(cell.Property);
            if (held is { IsFile: true } || was is { IsFile: true })
                files.Add(cell.Property);
        }
        if (written.Count + takenOut.Count > 0)
        {
            var commit = new StoredCommit(transition.After.Sequence, Time.GetUtcNow(), by?.Account, by?.AsServer ?? false, by?.Invoked, written, takenOut, before, secrets, files, by?.Request);
            await _store.SaveAsync(commit).ConfigureAwait(false);
        }
    }

    /// <summary>The audit log holds no secret, so the store is not told what a cell held before if that was a secret, or if no loaded module declares the property, because then no one can tell.</summary>
    private bool MayBeSecret(Cell cell, Held held) => held.IsSecret || (Schema.FindProperty(cell.Property) is null && !EveryNode.Names.Contains(cell.Property));

    // ---- judging: first whether what the scope read has changed, then what the account may do, then the rules ----

    /// <summary>What the commit would do to the world as it is now, and why it would be refused.</summary>
    private Judged Judge(Scope scope)
    {
        var (world, access) = (_world, (Access?)null);
        if (scope.Account is { } account && !TryLook(account, out world, out access))
            return new(Refusals.Disabled());
        if (HasChanged(scope, world, access))
            return new(Refusals.HasChanged());
        if (scope.Created.Where(id => world.Find(id) is not null).Select(Refusals.IsTaken).ToList() is { Count: > 0 } taken)
            return new(taken);

        // a delete removes what there is when it commits, and what the scope itself has written (N4). The root stays, which WhatCannotBe reports, so nothing is removed for it.
        var writer = new WorldReader(Schema, world, scope.AsServer ? null : access);
        List<Write> writes = [.. scope.Writes.Where(w => w.Key != Cell.Fact(Core.RootId, EveryNode.Type)).Select(w => new Write(w.Key, w.Value)).Where(w => !TakesOutWhatIsNotThere(writer, w))];
        if (scope.Deleted.Where(id => id != Core.RootId).ToList() is { Count: > 0 } deleted)
        {
            var takenOut = TakingOut(world.Write(writes), deleted, scope.Created.ToHashSet()).Writes;
            var cells = takenOut.Select(w => w.Cell).ToHashSet();
            writes = [.. writes.Where(w => !cells.Contains(w.Cell)), .. takenOut];   // each cell once, so that what never was there does not count as removed
        }
        var transition = new Transition(Schema, world, writes);
        if (Authorize(scope, transition, access) is { Count: > 0 } notAllowed)
            return new(notAllowed);

        var rules = Check(transition, out var worse);
        var view = new WorldReader(Schema, transition.Is, access);
        var shown = worse.Where(p => view.Contains(p.Node!.Value)).ToList();   // R3
        return new(transition, rules, [.. WhatCannotBe(scope, transition), .. shown, .. shown.Count < worse.Count ? [Refusals.InTheWay()] : (Problem[])[]]);
    }

    /// <summary>S2: repeats the scope's reads, in the same order and with its writes in between, and compares the answers, which come from its account's view then and now.</summary>
    private bool HasChanged(Scope scope, World world, Access? access)
    {
        if (scope.AsServer)
            access = null;
        if (ReferenceEquals(scope.Base, world))
            return false;   // nothing has happened, and access is computed anew only after a commit
        var (then, now) = (new Existence(Schema, scope.Base), new Existence(Schema, world));
        foreach (var step in scope.Steps)
        {
            var (first, again) = (new WorldReader(Schema, then, scope.Access), new WorldReader(Schema, now, access));
            if (!step.Reads.All(cell => Answers.AreSame(cell, first, again)))
                return true;
            (then, now) = (new Existence(Schema, then.World.Write(step.Writes)), new Existence(Schema, now.World.Write(step.Writes)));
        }
        return false;
    }

    /// <summary>N5: a reference to a node that is not there for the writer is nothing to them, so writing nothing there changes nothing.</summary>
    private static bool TakesOutWhatIsNotThere(Reader writer, Write write)
        => write.Held is null or { IsNothing: true } && writer.MembersOf(write.Cell.Node)?.Find(write.Cell.Property) is IReference reference
            && (write.Cell.Key.IsNone ? writer.World[write.Cell]?.Target ?? default : write.Cell.Key.Node) is { IsEmpty: false } target && !writer.IsThere(reference, target);

    /// <summary>S4, S5, N5, A3 and Files' B5: what the writer may not do, judged by what they may do now.</summary>
    private List<Problem> Authorize(Scope scope, Transition transition, Access? access)
    {
        var problems = new List<Problem>();
        var (was, becomes) = (new WorldReader(Schema, transition.Was), new WorldReader(Schema, transition.Is));
        var (before, after) = scope.Access is null ? (was, becomes) : (new WorldReader(Schema, transition.Was, access), new WorldReader(Schema, transition.Is, access));
        foreach (var writes in scope.Writes.GroupBy(w => w.Key.Node))
            AuthorizeNode(scope, writes.Key, [.. writes], before, after, problems);
        foreach (var (id, signal, values) in scope.Signals)
        {
            if (after.Find(id) is not { } node)
                problems.Add(Refusals.NotFound(id));
            else if (!node.Members.Signals.Contains(signal))
                problems.Add(Refusals.NoSignal(id, node.Type, signal));
            else
                problems.AddRange(Checks.OfValues(signal.Name, signal.Payload, values, after, null));
        }
        if (problems.Count == 0 && scope.Account is { } account)
            problems.AddRange(DoMore(account, scope, transition, access));
        return problems;
    }

    /// <summary>
    /// A3: whoever writes a role or an account decides what it can do, and so does whoever removes one together with what it
    /// cannot exist without. It must not be able to do anything that they cannot. The account is told which ones, where it sees them (R3).
    /// </summary>
    private IEnumerable<Problem> DoMore(Uuid account, Scope scope, Transition transition, Access? access)
    {
        var (was, becomes) = (new WorldReader(Schema, transition.Was), new WorldReader(Schema, transition.Is));
        var (ever, hidden) = (new Access(was, account, ever: true), false);
        foreach (var id in scope.Writes.Keys.Select(c => c.Node).Concat(transition.Went).Distinct())
        {
            if ((was.MembersOf(id) ?? becomes.MembersOf(id))?.Type is not { } type || (type != Core.Role && type != Core.Account) || (ever.HoldsAllOf(was, id) && ever.HoldsAllOf(becomes, id)))
                continue;
            if (new[] { transition.Was, transition.Is }.Any(e => new WorldReader(Schema, e, access).Contains(id)))
                yield return Refusals.DoesMore(id);
            else
                hidden = true;
        }
        if (hidden)
            yield return Refusals.InTheWay();
    }

    /// <summary>Each node is judged as it was, or, if the commit creates it, as it becomes.</summary>
    private void AuthorizeNode(Scope scope, Uuid id, IReadOnlyList<KeyValuePair<Cell, Held?>> writes, Reader before, Reader after, List<Problem> problems)
    {
        var isNew = before.World.Find(id) is null;
        var judged = before.Existence.Of(id) ? before : after;
        var asked = isNew ? after.World.Find(id)?.Parent ?? default : id;
        if (!(isNew ? after : judged).Contains(asked) || judged.MembersOf(id) is not { } type)
        {
            problems.Add(Refusals.NotFound(isNew && !asked.IsEmpty ? asked : id));
            return;
        }
        if (writes.Any(w => EveryNode.Names.Contains(w.Key.Property)) && !judged.Holds(id, type.Type.Manage))
        {
            problems.Add(Refusals.MayNot(id, $"{(isNew ? "Creating" : "Deleting")} a {type.Type}", type.Type.Manage));
            return;
        }
        foreach (var (cell, held) in writes.Where(w => !EveryNode.Names.Contains(w.Key.Property)))
        {
            var isGiven = scope.Given.Contains(cell);   // an initial value is not the creator's write
            if (type.Find(cell.Property) is not { } property)
                problems.Add(Refusals.NoProperty(id, type.Type.Name, cell.Property));
            else if (!isGiven && !judged.Holds(id, property.Write!))
                problems.Add(Refusals.MayNot(id, $"Writing {property}", property.Write!, property));
            else
            {
                if (!isGiven && held is { IsNothing: false } && property is IReference reference)
                    problems.AddRange(Checks.OfTarget(id, property, cell.Key.IsNone ? held.Target : cell.Key.Node, after, reference.Needs));
                if (held?.File is { } file && !MayName(scope, cell, held, isNew ? FilePlace.Named(asked, type.Type.Name, cell.Property) : FilePlace.Named(id, null, cell.Property), before))
                    problems.Add(Refusals.NoFile(file.Id, id, property));
            }
        }
    }

    /// <summary>N1 and N4: what a commit creates exists after it, what is essential is not removed, and the root stays.</summary>
    private IEnumerable<Problem> WhatCannotBe(Scope scope, Transition transition)
    {
        var after = transition.After;
        foreach (var (cell, held) in scope.Writes)
        {
            if (cell == Cell.Fact(Core.RootId, EveryNode.Type) && held is null)
                yield return Refusals.IsRoot();
            else if (cell.Property == EveryNode.Type && held is not null && !transition.Is.Of(cell.Node))
                yield return WhyNotThere(cell.Node);
            else if (Schema.Find(after.Find(cell.Node))?.Find(cell.Property) is Ref { Essential: true } essential && after[cell]?.Target is var target && !(target is { IsEmpty: false } needed && transition.Is.Of(needed)))
                yield return Refusals.IsEssential(cell.Node, essential);
        }

        Problem WhyNotThere(Uuid id)
        {
            var (node, type) = (after.Find(id)!, Schema.Find(after.Find(id))!);
            return Schema.Find(after.Find(node.Parent)) is { } parent && !type.MayBeUnder(parent.Type) ? Refusals.WrongParent(id, type.Type, parent.Type)
                : !after.IsUnder(id, Core.RootId) ? Refusals.TooDeep(id)
                : Refusals.WouldNotExist(id);
        }
    }

    // ---- rules (R1, R2) ----

    /// <summary>Evaluates the rules whose results the commit may have changed: those that have read something that is different now, and those of nodes that were created.</summary>
    /// <param name="worse">What is broken worse than before, in a deterministic order.</param>
    private IReadOnlyList<Checked> Check(Transition transition, out IReadOnlyList<Problem> worse)
    {
        var (before, after) = (new WorldReader(Schema, transition.Was), new WorldReader(Schema, transition.Is));
        List<Problem> problems = [];

        foreach (var (id, name) in WrittenProperties(transition))
        {
            if (after.Find(id) is not { } node || node.Members.Find(name) is not { } property)
                continue;
            var was = before.Find(id);
            foreach (var limit in property.Limits)
            {
                if (limit.Broken(node) is > 0 and var broken && broken > (was is null ? 0 : limit.Broken(was)))
                    problems.Add(Refusals.Broken(id, property, limit));
            }
        }

        HashSet<(Uuid Node, Rule Rule)> affected;
        lock (_lock)
            affected = _ruleReads.Of(transition.Changed);
        affected.UnionWith(transition.Came.SelectMany(id => after.MembersOf(id)!.Rules.Select(r => (id, r))));
        List<Checked> rules = [];
        foreach (var (id, rule) in affected)
        {
            var reads = new HashSet<Cell>();
            if (new WorldReader(Schema, transition.Is, reads: reads).Find(id) is not { } node)
                continue;
            if (BrokenOn(node, rule) is > 0 and var broken && broken > (before.Find(id) is { } was ? BrokenOn(was, rule) : 0))
                problems.Add(Refusals.Broken(id, rule));
            rules.Add(new Checked(id, rule, reads));
        }
        worse = [.. problems.OrderBy(p => p.Node).ThenBy(p => p.Property, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal)];
        return rules;
    }

    /// <summary>The properties that now hold something different: those that were written, those that refer to a node that was created or deleted, and every property of a node that was created.</summary>
    private HashSet<(Uuid Node, string Property)> WrittenProperties(Transition transition)
        => [
            .. transition.Written.Select(c => (c.Node, c.Property)),
            .. transition.Came.Concat(transition.Went).SelectMany(id => Schema.References.SelectMany(r => transition.Having(r, id).Select(n => (n, r)))),
            .. transition.Came.SelectMany(id => Schema.Find(transition.After.Find(id))!.Properties.Select(p => (id, p.Name))),
        ];

    /// <summary>Everything that is broken now, and how badly: what was broken when the server started, or already existed when a rule was added.</summary>
    public IReadOnlyList<(Problem Problem, int Broken)> Broken()
    {
        var server = new WorldReader(Schema, _world);
        List<(Problem, int)> all = [];
        foreach (var node in Schema.Types.SelectMany(t => server.OfType(t.Type)))
        {
            all.AddRange(node.Members.Properties.SelectMany(p => p.Limits.Select(l => (Refusals.Broken(node.Id, p, l), l.Broken(node)))).Where(p => p.Item2 > 0));
            all.AddRange(node.Members.Rules.Select(r => (Refusals.Broken(node.Id, r), BrokenOn(node, r))).Where(p => p.Item2 > 0));
        }
        return all;
    }
}
