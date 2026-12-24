namespace Nodi;

/// <summary>What the handler of an action works with.</summary>
public sealed class ActionContext
{
    private readonly Uuid _node;

    internal ActionContext(Engine engine, Uuid caller, Uuid node, NodeAction action, NodeFacts arguments, Uuid? request, CancellationToken cancelled)
    {
        (_node, Engine, Caller, Cancelled) = (node, engine, caller, cancelled);
        Scope = new Scope(engine, caller, action.AsServer) { IsOfAction = true, Invoked = new ActionCall(action.Name, node), Request = request, Files = [.. arguments.All.Select(a => a.Held.File).OfType<FileRef>()] };
        Arguments = new Values(arguments, action.Arguments, id => Scope.Find(id));
        Results = new Values(find: id => Scope.Find(id));
    }

    internal Engine Engine { get; }

    /// <summary>The account that invokes the action.</summary>
    public Uuid Caller { get; }

    /// <summary>The node of the action, as it is in the scope.</summary>
    public Node Node => Scope.Get(_node);

    /// <summary>The scope, which acts for the caller, or for the caller as the server. It is committed when the handler returns.</summary>
    public Scope Scope { get; private set; }

    /// <summary>What the caller passed.</summary>
    public Values Arguments { get; }
    /// <summary>What the handler returns to the caller: it sets them here.</summary>
    public Values Results { get; }
    /// <summary>The token that the invocation was given: cancelled when the caller no longer waits for the answer.</summary>
    public CancellationToken Cancelled { get; }

    /// <summary>The bytes of the file that the caller passed, as a stream that can seek.</summary>
    /// <exception cref="Refused"><see cref="Why.NotFound"/>: the property that the caller took it from no longer holds it, and it has been deleted.</exception>
    /// <exception cref="InvalidOperationException">The caller passed none, which <see cref="Property.Required"/> prevents.</exception>
    public Stream OpenFile(Property<FileRef> argument) => OpenFile(Arguments.Get(argument) ?? throw new InvalidOperationException($"{argument} was not given."));

    /// <summary>The bytes of any file, such as an element of an argument, or one that a node holds.</summary>
    /// <exception cref="Refused"><see cref="Why.NotFound"/>: it has been deleted.</exception>
    public Stream OpenFile(FileRef file) => Engine.OpenFile(file.Id);

    /// <summary>Called after waiting for something, such as a device: the scope continues with the world as it is now, and what it read before no longer counts.</summary>
    public void Renew() => Scope = Scope.Renew();
}

/// <summary>The result of an action, with the number of the commit that it made, or otherwise of the last commit.</summary>
public sealed record Answer(long Sequence, Values Results);

/// <summary>What a form for an action shows: the arguments with their initial values, and everything that is wrong with them.</summary>
public sealed record Form(Values Arguments, IReadOnlyList<Problem> Problems);
