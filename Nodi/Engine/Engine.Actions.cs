namespace Nodi;

public sealed partial class Engine
{
    /// <summary>Invokes an action for an account (C1 to C3).</summary>
    /// <param name="request">The id of the audit log's record of the request, which the store is told with the commit. Null: there is none.</param>
    /// <exception cref="Refused">Nothing was written.</exception>
    /// <exception cref="Failed">The handler failed, and nothing was written.</exception>
    public async Task<Answer> InvokeAsync(Uuid account, Uuid node, NodeAction action, Action<Values>? arguments = null, CancellationToken cancelled = default, Uuid? request = null)
    {
        (var view, action) = Called(account, node, action);
        var given = ArgumentsOf(account, node, action, arguments, view, out var problems);
        if (problems.Count > 0)
            throw new Refused(problems);

        using var files = _unused.Hold(FilesIn(given.All.Select(f => f.Held)));   // until what the handler has written is committed
        var context = new ActionContext(this, account, node, action, given, request, cancelled);
        try
        {
            await _handlers[action.Name](context).ConfigureAwait(false);
            if (Checks.OfValues(action.Name, action.Results, context.Results, null, null).ToList() is { Count: > 0 } wrong)
                throw new InvalidOperationException($"The results do not fit the declarations: {string.Join(' ', wrong.Select(p => p.Text))}");
        }
        catch (Refused refused) when (refused.Problems.FirstOrDefault(p => !Names.IsOfOneOf(p.Name, Schema.Modules)) is { } wrong)
        {
            _onFault($"the handler of {action}", new InvalidOperationException($"It refused with \"{wrong.Name}\", which is not formed like a name or does not start with the name of a loaded module (W3)."));
            throw new Failed(action.Name);
        }
        catch (Exception e) when (e is not Refused && !(e is OperationCanceledException && cancelled.IsCancellationRequested))
        {
            _onFault($"the handler of {action}", e);
            throw new Failed(action.Name);
        }
        var sequence = context.Scope.Writes.Count + context.Scope.Signals.Count > 0 ? await CommitAsync(context.Scope, cancelled).ConfigureAwait(false) : Sequence;
        return new Answer(sequence, Shown(action.Results, context.Results, Read(account)));
    }

    /// <summary>The same with names and JSON from outside the server (W9).</summary>
    /// <param name="action">The name of an action of the node's type.</param>
    /// <param name="arguments">A values object, with each member deserialized strictly as the declared type.</param>
    /// <inheritdoc cref="InvokeAsync(Uuid, Uuid, NodeAction, Action{Values}?, CancellationToken, Uuid?)"/>
    public Task<Answer> InvokeAsync(Uuid account, Uuid node, string action, string? arguments, CancellationToken cancelled = default, Uuid? request = null)
    {
        var declared = ActionNamed(account, node, action);
        return InvokeAsync(account, node, declared, ArgumentsFrom(declared, arguments), cancelled, request);
    }

    /// <inheritdoc cref="InvokeAsync(Uuid, Uuid, string, string?, CancellationToken, Uuid?)"/>
    public Form FormOf(Uuid account, Uuid node, string action, string? arguments)
    {
        var declared = ActionNamed(account, node, action);
        return FormOf(account, node, declared, ArgumentsFrom(declared, arguments));
    }

    /// <summary>An action of the node's type, as the account sees the node.</summary>
    private NodeAction ActionNamed(Uuid account, Uuid id, string name)
    {
        var node = Read(account).Get(id);
        return node.Members.Actions.FirstOrDefault(a => a.Name == name) ?? throw new Refused(Refusals.NoAction(id, node.Type, name));
    }

    private static Action<Values>? ArgumentsFrom(NodeAction action, string? json)
        => json is null ? null : v => v.ReadStrictly(json, name => action.Arguments.FirstOrDefault(p => p.Name == name), name => Refusals.NoProperty(null, action.Name, name));

    /// <summary>What a form for an action shows. Nothing is changed.</summary>
    public Form FormOf(Uuid account, Uuid node, NodeAction action, Action<Values>? arguments = null)
    {
        (var view, action) = Called(account, node, action);
        var given = ArgumentsOf(account, node, action, arguments, view, out var problems);
        return new Form(Shown(action.Arguments, new Values(given), view), problems);
    }

    /// <summary>C1.</summary>
    /// <returns>The caller's view, and the action as the loaded modules declare it: another declaration can have its name, but says nothing about who may invoke it.</returns>
    private (Reader View, NodeAction Action) Called(Uuid account, Uuid id, NodeAction called)
    {
        var view = Read(account);
        var node = view.Get(id);
        var action = node.Members.Actions.FirstOrDefault(a => a == called) ?? throw new Refused(Refusals.NoAction(id, node.Type, called));
        if (!view.Holds(id, action.Permission))
            throw new Refused(Refusals.MayNot(id, action.Name, action.Permission));
        var server = new WorldReader(Schema, view.Existence);
        if (action.When.FirstOrDefault(c => !c.Holds(server.HeldIn(node, c.Property))) is { } unmet)
            throw new Refused(Refusals.NotNow(id, action, unmet));
        return (view, action);
    }

    /// <summary>C2: an argument that is left out gets its initial value, computed from the action's node.</summary>
    private NodeFacts ArgumentsOf(Uuid account, Uuid node, NodeAction action, Action<Values>? arguments, Reader view, out IReadOnlyList<Problem> problems)
    {
        var given = new Values();
        arguments?.Invoke(given);
        foreach (var property in action.Arguments.Where(p => p.HasInitial && given.Facts[p.Name] is null))
        {
            if (InitialOf(property, view.Get(node)) is { } initial)
                given.With(property, default, initial);
        }
        problems =
        [
            .. Checks.OfValues(action.Name, action.Arguments, given, view, action.Permission),
            .. action.Arguments.SelectMany(p => given.Facts.Of(p).Where(h => h.File is { } file && !IsThere(file, account, FilePlace.Named(node, action.Name, p.Name), view)).Select(h => Refusals.NoFile(h.File!.Id, null, p))),
        ];
        return given.Facts;
    }

    /// <summary>V1: values on their way to a reader, without what is not there for the reader.</summary>
    internal static Values Shown(IReadOnlyList<Property> declared, Values values, Reader reader)
    {
        var shown = new Values(find: reader.Find);
        foreach (var (name, key, held) in values.Facts.All)
        {
            if (declared.FirstOrDefault(p => p.Name == name) is { } property && reader.Shown(property, key, held) is { } seen)
                shown.With(property, key, seen);
        }
        return shown;
    }
}
