namespace Strom;

/// <summary>What the handler of an action works with.</summary>
public sealed class ActionContext
{
    private readonly Uuid _node;

    internal ActionContext(Engine engine, Uuid caller, Uuid node, NodeAction action, NodeFacts arguments, CancellationToken cancelled)
    {
        (_node, Engine, Caller, Cancelled) = (node, engine, caller, cancelled);
        Scope = new Scope(engine, caller, action.AsServer) { IsOfAction = true, Invoked = new ActionCall(action.Name, node) };
        Arguments = new Values(arguments, id => Scope.Find(id));
        Results = new Values(find: id => Scope.Find(id));
    }

    internal Engine Engine { get; }

    /// <summary>The account that invokes the action.</summary>
    public Uuid Caller { get; }

    /// <summary>The node of the action, as it is in the scope.</summary>
    public Node Node => Scope.Get(_node);

    /// <summary>Acts for the caller, or for the caller as the server. It is committed when the handler has returned.</summary>
    public Scope Scope { get; private set; }

    public Values Arguments { get; }
    public Values Results { get; }
    public CancellationToken Cancelled { get; }

    /// <summary>After waiting for something, such as a device: the scope goes on with the world as it is now, and what was read before does not count.</summary>
    public void Renew() => Scope = Scope.Renew();
}

/// <summary>What an action answers, with the number of the commit that it made, or else of the last one.</summary>
public sealed record Answer(long Sequence, Values Results);

/// <summary>What a form for an action shows: the arguments with their initial values, and all that is wrong with them.</summary>
public sealed record Form(Values Arguments, IReadOnlyList<Problem> Problems);
