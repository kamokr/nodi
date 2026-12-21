using Microsoft.Extensions.DependencyInjection;

namespace Strom;

/// <summary>Handles the invocations of an action. The server creates an instance from the application's container for each invocation (H5).</summary>
public interface IActionHandler
{
    /// <summary>Handles one invocation. The server commits the context's scope when it returns.</summary>
    Task HandleAsync(ActionContext context);
}

/// <summary>Runs inside the server while the server runs (H6).</summary>
public interface IService
{
    /// <summary>If it throws, a new instance runs after a delay. If it returns, the service has finished.</summary>
    /// <param name="stopping">Cancelled when the server stops, after its last client has been disconnected.</param>
    Task RunAsync(CancellationToken stopping);
}

/// <summary>What the server is made of: modules, the handlers of their actions, and services.</summary>
public sealed class StromBuilder
{
    private readonly List<Action<Server, IServiceProvider>> _parts = [];

    internal StromBuilder()
    {
    }

    internal List<ServiceToRun> Services { get; } = [];

    /// <summary>The server loads the module when it starts. Strom's own module is always loaded.</summary>
    public StromBuilder Load(Module module)
    {
        _parts.Add((server, _) => server.Load(module));
        return this;
    }

    /// <summary>The handler of an action, as a function.</summary>
    public StromBuilder Handle(NodeAction action, Func<ActionContext, Task> handler)
    {
        _parts.Add((server, _) => server.Handle(action, handler));
        return this;
    }

    /// <summary>Each invocation has an instance and a dependency injection scope of its own (H5).</summary>
    public StromBuilder Handle<THandler>(NodeAction action) where THandler : class, IActionHandler
    {
        _parts.Add((server, container) => server.Handle(action, async context =>
        {
            await using var scope = container.CreateAsyncScope();
            await using var handler = new Made<THandler>(scope.ServiceProvider);
            await handler.Value.HandleAsync(context).ConfigureAwait(false);
        }));
        return this;
    }

    /// <summary>The server starts its services in the order in which they were added (H6).</summary>
    public StromBuilder Run<TService>() where TService : class, IService
    {
        Services.Add(new(typeof(TService).Name, provider => new Made<TService>(provider)));
        return this;
    }

    internal Server Fill(Server server, IServiceProvider container)
    {
        foreach (var part in _parts)
            part(server, container);
        return server;
    }
}

internal sealed record ServiceToRun(string Name, Func<IServiceProvider, IMade<IService>> Make);

internal interface IMade<out T> : IAsyncDisposable
{
    T Value { get; }
}

/// <summary>An instance that was created with the services of a container, but is not disposed by it.</summary>
internal sealed class Made<T>(IServiceProvider provider) : IMade<T> where T : class
{
    public T Value { get; } = ActivatorUtilities.CreateInstance<T>(provider);

    public async ValueTask DisposeAsync()
    {
        if (Value is IAsyncDisposable disposable)
            await disposable.DisposeAsync().ConfigureAwait(false);
        else
            (Value as IDisposable)?.Dispose();
    }
}
