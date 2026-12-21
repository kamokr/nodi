using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Strom;

/// <summary>H6: runs the services, and runs one that failed again after a delay.</summary>
internal sealed class Services(IServiceProvider container, TimeProvider time, ILogger log)
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(1), LongestDelay = TimeSpan.FromMinutes(1);

    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _running = [];

    /// <summary>Starts them in their order: each is created after the one before it was, and does not wait for what that one does then.</summary>
    public async Task StartAsync(IEnumerable<ServiceToRun> services)
    {
        foreach (var service in services)
        {
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _running.Add(Task.Run(() => RunAsync(service, created)));
            await created.Task.ConfigureAwait(false);
        }
    }

    /// <summary>Completes when every service has ended.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_running).ConfigureAwait(false);
    }

    private async Task RunAsync(ServiceToRun service, TaskCompletionSource created)
    {
        for (var delay = FirstDelay; ; delay = delay * 2 < LongestDelay ? delay * 2 : LongestDelay)
        {
            var started = time.GetUtcNow();
            try
            {
                await using var scope = container.CreateAsyncScope();
                await using var made = service.Make(scope.ServiceProvider);
                created.TrySetResult();
                await made.Value.RunAsync(_stopping.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                created.TrySetResult();   // it could not be created
                if (_stopping.IsCancellationRequested)
                {
                    log.LogError(e, "The service {Service} failed while the server was stopping.", service.Name);
                    return;
                }
                if (time.GetUtcNow() - started > LongestDelay)
                    delay = FirstDelay;
                log.LogError(e, "The service {Service} failed. It runs again in {Delay} s.", service.Name, delay.TotalSeconds);
            }
            try
            {
                await Task.Delay(delay, time, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
