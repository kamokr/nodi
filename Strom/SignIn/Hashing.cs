namespace Strom;

/// <summary>
/// L6: at most so many passwords are hashed at a time. The others wait, those that go first before the rest, and while
/// <see cref="MostWaiting"/> wait, a hash that may be refused is.
/// </summary>
internal sealed class Hashing(int atOnce)
{
    public const int MostWaiting = 100;

    private readonly Lock _lock = new();
    private readonly Queue<TaskCompletionSource> _first = new(), _rest = new();
    private int _running, _hashing, _done;

    /// <summary>For tests: how many hashes ran at the same time at most.</summary>
    internal int MostAtOnce { get; private set; }

    /// <summary>For tests: how many hashes have run.</summary>
    internal int Done => Volatile.Read(ref _done);

    /// <returns>Null: it is refused, as too many wait.</returns>
    public Task<T>? TryRun<T>(Func<T> hash, bool first) => Run(hash, first, mayRefuse: true);

    /// <summary>Waits for its turn, however many wait.</summary>
    public Task<T> Run<T>(Func<T> hash, bool first) => Run(hash, first, mayRefuse: false)!;

    private Task<T>? Run<T>(Func<T> hash, bool first, bool mayRefuse)
    {
        Task turn;
        lock (_lock)
        {
            if (_running < atOnce)
            {
                _running++;
                turn = Task.CompletedTask;
            }
            else if (mayRefuse && _first.Count + _rest.Count >= MostWaiting)
            {
                return null;
            }
            else
            {
                var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                (first ? _first : _rest).Enqueue(waiting);
                turn = waiting.Task;
            }
        }
        return RunAsync(turn, hash);
    }

    private async Task<T> RunAsync<T>(Task turn, Func<T> hash)
    {
        await turn.ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var now = Interlocked.Increment(ref _hashing);
                lock (_lock)
                    MostAtOnce = Math.Max(MostAtOnce, now);
                try
                {
                    return hash();
                }
                finally
                {
                    Interlocked.Decrement(ref _hashing);
                    Interlocked.Increment(ref _done);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (_first.TryDequeue(out var next) || _rest.TryDequeue(out next))
                    next.SetResult();   // its turn is that of this one
                else
                    _running--;
            }
        }
    }
}
