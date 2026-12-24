using System.Diagnostics;

namespace Nodi;

/// <summary>What a server is made of: modules, the handlers of their actions, and where the facts are stored.</summary>
/// <param name="store">Null: nothing is stored.</param>
public sealed class Server(IStore? store = null)
{
    private readonly List<Module> _modules = [];
    private readonly Dictionary<string, Func<ActionContext, Task>> _handlers = new()
    {
        [Core.SetPassword.Name] = c => c.Engine.SignIns.SetAsync(c), [Core.ChangePassword.Name] = c => c.Engine.SignIns.ChangeAsync(c),
    };

    /// <summary>The clock that the server reads, for commits, tokens and records.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>For how many commits a follower delivers only what they have changed, and every signal. A follower that is further behind compares everything, and has missed signals (D2).</summary>
    public int LogLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 100_000;

    /// <summary>How long the audit log retains its records (Audit's E10): the engine returns no older ones. The program that starts the server deletes them from the store. Null: forever.</summary>
    public TimeSpan? AuditRetention { get; init; } = TimeSpan.FromDays(90);

    /// <summary>Tokens, and limits on sign-in attempts.</summary>
    public SignInSettings SignIn { get; init; } = new();

    /// <summary>Limits on uploads, and how long an unused file is there.</summary>
    public FileSettings Files { get; init; } = new();

    /// <summary>Called with the faults of modules: where each happened, and what was thrown. Faults stop nothing else.</summary>
    public Action<string, Exception> OnFault { get; init; } = (where, e) => Trace.TraceError($"A fault in {where}: {e}");

    /// <summary>Nodi's own module is always loaded.</summary>
    public Server Load(Module module)
    {
        _modules.Add(module);
        return this;
    }

    /// <summary>The handler of an action. A module with an action that has no handler does not fit (M3).</summary>
    public Server Handle(NodeAction action, Func<ActionContext, Task> handler)
    {
        _handlers.Add(action.Name, handler);
        return this;
    }

    /// <summary>The modules that would be left out, and why. The program that starts the server decides whether to continue without them (M3).</summary>
    public IReadOnlyList<NotLoaded> NotLoaded => SchemaOf(_handlers).NotLoaded;

    /// <summary>Loads the modules that fit, reads what is stored, writes the missing initial values, and accepts what is broken.</summary>
    public Task<Engine> StartAsync(CancellationToken cancelled = default)
    {
        var handlers = new Dictionary<string, Func<ActionContext, Task>>(_handlers);
        return Engine.StartAsync(this, SchemaOf(handlers), store, handlers, cancelled);
    }

    private Schema SchemaOf(Dictionary<string, Func<ActionContext, Task>> handlers) => Schema.Of(_modules, a => handlers.ContainsKey(a.Name));
}
