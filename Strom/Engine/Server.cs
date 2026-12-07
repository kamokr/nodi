using System.Diagnostics;

namespace Strom;

/// <summary>What a server is made of: modules, the handlers of their actions, and where the facts are kept.</summary>
/// <param name="store">Null: nothing is kept.</param>
public sealed class Server(IStore? store = null)
{
    private readonly List<Module> _modules = [];
    private readonly Dictionary<string, Func<ActionContext, Task>> _handlers = new()
    {
        [Core.SetPassword.Name] = c => c.Engine.SignIns.SetAsync(c), [Core.ChangePassword.Name] = c => c.Engine.SignIns.ChangeAsync(c),
    };

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>For how many commits followers are told only what these have changed, and all signals. One that is further behind compares everything, and has missed signals (D2).</summary>
    public int LogLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 100_000;

    /// <summary>Tokens, and limits on attempts to sign in.</summary>
    public SignInSettings SignIn { get; init; } = new();

    /// <summary>Told of the faults of modules: where, and what was thrown. They stop nothing else.</summary>
    public Action<string, Exception> OnFault { get; init; } = (where, e) => Trace.TraceError($"A fault in {where}: {e}");

    /// <summary>Strom's own module is always there.</summary>
    public Server Load(Module module)
    {
        _modules.Add(module);
        return this;
    }

    public Server Handle(NodeAction action, Func<ActionContext, Task> handler)
    {
        _handlers.Add(action.Name, handler);
        return this;
    }

    /// <summary>The modules that would be left out, and why. The program that starts the server decides whether it goes on without them (M3).</summary>
    public IReadOnlyList<NotLoaded> NotLoaded => SchemaOf(_handlers).NotLoaded;

    /// <summary>Loads the modules that fit, reads what is kept, writes the initial values that are missing, and accepts what is broken.</summary>
    public Task<Engine> StartAsync(CancellationToken cancelled = default)
    {
        var handlers = new Dictionary<string, Func<ActionContext, Task>>(_handlers);
        return Engine.StartAsync(this, SchemaOf(handlers), store, handlers, cancelled);
    }

    private Schema SchemaOf(Dictionary<string, Func<ActionContext, Task>> handlers) => Schema.Of(_modules, a => handlers.ContainsKey(a.Name));
}
