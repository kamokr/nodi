using System.Runtime.ExceptionServices;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Nodi;

/// <summary>
/// The server inside its application. It starts before the application opens its ports, admits clients once they are open, and
/// stops in the reverse order (H3, H8). The methods that work on a stopped server open its files through it too (H2).
/// </summary>
internal sealed class RunningServer(RunSettings settings, NodiBuilder parts, IServiceProvider container, IHostApplicationLifetime application, IHostLifetime lifetime, IOptions<HostOptions> host, ILoggerFactory logs)
    : IHostedLifecycleService, IAsyncDisposable
{
    /// <summary>E10: how often the server deletes the records of the audit log that are too old.</summary>
    private static readonly TimeSpan BetweenDeletions = TimeSpan.FromHours(1);

    private readonly ILogger _log = logs.CreateLogger("Nodi");
    private readonly SemaphoreSlim _backingUp = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private SqliteStore? _store;
    private Engine? _engine;
    private Services? _services;
    private Task _backups = Task.CompletedTask, _deletions = Task.CompletedTask;
    private RestartNeededException? _restartNeeded;
    private bool _started;

    public Engine Engine => _engine ?? throw new InvalidOperationException("The server has not started yet. A class that needs its engine is an IService, which is created once the engine is there.");

    /// <summary>Null: the server has not started yet.</summary>
    public Gateway? Gateway { get; private set; }

    /// <summary>For tests: called with the store before anything is stored in it.</summary>
    internal Action<SqliteStore>? Opened { get; set; }

    // ---- starting (H3) ----

    public async Task StartingAsync(CancellationToken cancelled)
    {
        try
        {
            var (store, engine) = (_store, _engine) = await OpenAsync(create: false, cancelled).ConfigureAwait(false);
            var broken = _engine.Broken();
            if (broken.Any(b => b.Problem.Name == Core.HasAdministrator.Name))   // H4
                throw new InvalidOperationException("No one can sign in as the administrator of this server. Set it up, or recover its administrator, before starting it.");
            foreach (var rule in broken.GroupBy(b => (b.Problem.Name, b.Problem.Property)))
                _log.LogWarning("{Rule} is broken on {Count} nodes{Property}.", rule.Key.Name, rule.Select(b => b.Problem.Node).Distinct().Count(), rule.Key.Property is { } property ? $" ({property})" : "");

            Gateway = new Gateway(_engine, settings.Gateway with
            {
                Recorded = record =>
                {
                    store.Add(record);
                    settings.Gateway.Recorded?.Invoke(record);
                },
                OnFault = (where, e) =>
                {
                    _log.LogError(e, "A fault in the Gateway: {Where}.", where);
                    settings.Gateway.OnFault?.Invoke(where, e);
                },
            });
            _services = new Services(container, settings.Time, _log);
            await _services.StartAsync(parts.Services).ConfigureAwait(false);
        }
        catch   // .NET logs why the application does not start
        {
            await CloseAsync(CancellationToken.None).ConfigureAwait(false);   // no service has started yet
            throw;
        }
    }

    public Task StartAsync(CancellationToken cancelled) => Task.CompletedTask;

    /// <summary>The application has opened its ports.</summary>
    public Task StartedAsync(CancellationToken cancelled)
    {
        Gateway!.Start();
        if (settings.Backups is { } backups)
            _backups = Task.Run(() => new Backups(backups, settings.Time, _log).RunAsync(WithStoreAsync, _stopping.Token), CancellationToken.None);
        if (settings.AuditRetention is { } retention)
            _deletions = Task.Run(() => DeleteOldRecordsAsync(_store!, retention, _stopping.Token), CancellationToken.None);
        _started = true;
        _log.LogInformation("The server has started at commit {Number}.", Engine.Sequence);
        return Task.CompletedTask;
    }

    /// <summary>Steps 1 to 3 of H3: the settings and keys, the modules, and the store with the kernel.</summary>
    /// <param name="create">Whether to create the database, and the key file with it, if they do not exist (H2).</param>
    public async Task<(SqliteStore Store, Engine Engine)> OpenAsync(bool create, CancellationToken cancelled = default)
    {
        settings.Check();
        var unfit = parts.Fill(new Server(), container).NotLoaded;
        if (unfit.Where(n => !settings.StartWithout.Contains(n.Module.Name)).ToList() is { Count: > 0 } refused)
            throw new InvalidOperationException($"Modules do not fit, and StartWithout does not name them. {string.Join(" ", refused.Select(Explain))}");
        foreach (var module in unfit)
            _log.LogWarning("The server starts without a module. {Reason}", Explain(module));

        var store = await OpenStoreAsync(create).ConfigureAwait(false);
        try
        {
            store.RecordsWaiting = OnRecordsWaiting;
            store.RecordsDropped = gap => _log.LogError("The audit log lacks {Count} records of requests and sign-ins, from {From} to {Until}, because they could not be written.", gap.Lost, gap.From, gap.Until);
            store.FileNotDeleted = (file, e) => _log.LogError(e, "The file {File}, which nothing needs any more, could not be deleted. The server tries again when it deletes the next one, and when it starts.", file);
            Opened?.Invoke(store);
            var server = new Server(new Watched(store, OnRestartNeeded))
            {
                Time = settings.Time, LogLength = settings.LogLength, AuditRetention = settings.AuditRetention, Files = settings.Files,
                SignIn = settings.SignIn with
                {
                    TokenKey = store.TokenKey,
                    Recorded = record =>
                    {
                        store.Add(record);
                        settings.SignIn.Recorded?.Invoke(record);
                    },
                },
                OnFault = (where, e) => _log.LogError(e, "A fault in {Where}.", where),
            };
            var engine = await parts.Fill(server, container).StartAsync(cancelled).ConfigureAwait(false);
            foreach (var lost in store.Lost)
                _log.LogWarning("The secret in {Property} of node {Node} is lost, and has to be entered again.", lost.Property, lost.Node);
            foreach (var missing in store.MissingFiles)
                _log.LogWarning("The file {File}, which {Property} of node {Node} names, is not in the folder of the server's files.", JsonSerializer.Deserialize<FileRef>(missing.Json!, NodiJson.Options)!.Id, missing.Property, missing.Node);
            return (store, engine);
        }
        catch
        {
            await store.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        static string Explain(NotLoaded module) => $"{module.Module.Name}: {string.Join(" ", module.Problems)}";
    }

    public async Task<SqliteStore> OpenStoreAsync(bool create, bool forgetLost = false, bool endSessions = false)
    {
        settings.Check();
        var exists = File.Exists(settings.Database);
        if (!exists && !create)
            throw new FileNotFoundException($"The database {settings.Database} does not exist. Setting up the server creates it.", settings.Database);
        if (!exists && !Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(settings.Database))))   // before a key file is created
            throw new DirectoryNotFoundException($"The folder of the database {settings.Database} does not exist.");
        if (settings.KeyFile is { } file && !File.Exists(file))
        {
            if (exists && !forgetLost)
                throw new FileNotFoundException($"The key file {file} does not exist. Without its keys, the secrets in {settings.Database} cannot be read.", file);
            KeyFile.Create(file);
        }
        return await SqliteStore.OpenAsync(settings.Database, settings.Keys ?? KeyFile.Read(settings.KeyFile!), forgetLost, endSessions, BeforeUpgradeAsync).ConfigureAwait(false);
    }

    /// <summary>H9: a backup that still has the old layout. If it fails, the server does not start.</summary>
    private async Task BeforeUpgradeAsync(Func<string, Task> backUp)
    {
        if (settings.Backups is { } backups)
            await new Backups(backups, settings.Time, _log).MakeAsync(backUp).ConfigureAwait(false);
        else
            _log.LogWarning("The layout of the database {Path} is upgraded without a backup, because the server makes none.", settings.Database);
    }

    // ---- while it runs ----

    public Task BackupAsync(string path) => WithStoreAsync(store => store.BackupAsync(path));

    /// <summary>For what makes backups and deletes them: one at a time, and never while the store is being closed.</summary>
    private async Task WithStoreAsync(Func<SqliteStore, Task> work)
    {
        await _backingUp.WaitAsync().ConfigureAwait(false);
        try
        {
            var store = _store ?? throw new InvalidOperationException("A backup is made while the server runs.");
            await Task.Run(() => work(store)).ConfigureAwait(false);
        }
        finally
        {
            _backingUp.Release();
        }
    }

    /// <summary>E10.</summary>
    private async Task DeleteOldRecordsAsync(SqliteStore store, TimeSpan retention, CancellationToken stopping)
    {
        while (true)
        {
            try
            {
                await store.DeleteRecordsAsync(settings.Time.GetUtcNow() - retention, stopping).ConfigureAwait(false);
            }
            catch (Exception e) when (!stopping.IsCancellationRequested)
            {
                _log.LogError(e, "Old records of the audit log could not be deleted. The server tries again in 1 hour.");
            }
            catch (Exception)
            {
                return;
            }
            try
            {
                await Task.Delay(BetweenDeletions, settings.Time, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>E4.</summary>
    /// <param name="failure">Null: they can be written again.</param>
    private void OnRecordsWaiting(Exception? failure)
    {
        if (failure is null)
            _log.LogInformation("The records of requests and sign-ins can be written to the audit log again.");
        else
            _log.LogError(failure, "The records of requests and sign-ins cannot be written to the audit log. They wait in memory, and the server tries again every second.");
    }

    /// <summary>H7.</summary>
    private void OnRestartNeeded(RestartNeededException e)
    {
        if (Interlocked.CompareExchange(ref _restartNeeded, e, null) is not null)
            return;
        _log.LogError("The server stops: {Reason}", e.Message);
        _ = Task.Run(application.StopApplication);   // not here, where the commit lock is held
    }

    // ---- stopping (H8) ----

    public async Task StoppingAsync(CancellationToken outOfTime)
    {
        if (Gateway is not null)
            await InTimeAsync(Gateway.StopAsync(), "The connections did not close", outOfTime).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken outOfTime) => Task.CompletedTask;

    /// <summary>The application has closed its ports.</summary>
    /// <exception cref="RestartNeededException">The server stopped because of it, so <c>RunAsync</c> throws it too.</exception>
    public async Task StoppedAsync(CancellationToken outOfTime)
    {
        await CloseAsync(outOfTime).ConfigureAwait(false);
        if (_restartNeeded is not { } needed)
            return;
        if (OperatingSystem.IsWindows() && lifetime is ServiceBase service)
            service.ExitCode = 1;   // which .NET reports to Windows after this; the exception alone comes too late for it
        ExceptionDispatchInfo.Throw(needed);
    }

    /// <summary>Also for a server that has started only in part.</summary>
    private async Task CloseAsync(CancellationToken outOfTime)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_services is not null)
            await InTimeAsync(_services.StopAsync(), "The services did not end", outOfTime).ConfigureAwait(false);
        var noBackup = await InTimeAsync(_backingUp.WaitAsync(outOfTime), "The backup did not end", outOfTime).ConfigureAwait(false);
        await InTimeAsync(_deletions, "The deletion of old records did not end", outOfTime).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _store, null) is { } store)
        {
            await store.DisposeAsync().ConfigureAwait(false);
            if (_started)
                _log.LogInformation("The server has stopped at commit {Number}.", Engine.Sequence);
        }
        if (noBackup)
            _backingUp.Release();   // whoever still waits for it is told that the server does not run
        await InTimeAsync(_backups, "The backups did not end", outOfTime).ConfigureAwait(false);
    }

    /// <returns>Whether it completed.</returns>
    private async Task<bool> InTimeAsync(Task work, string otherwise, CancellationToken outOfTime)
    {
        try
        {
            await work.WaitAsync(outOfTime).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (outOfTime.IsCancellationRequested)
        {
            _log.LogWarning("{What} within the time limit.", otherwise);
            return false;
        }
    }

    /// <summary>For an application that failed to start after its services had, such as on a port that is taken, or that was not stopped. The time limit of a stop applies to it too.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_store is null)
            return;
        using var outOfTime = new CancellationTokenSource(host.Value.ShutdownTimeout);
        await StoppingAsync(outOfTime.Token).ConfigureAwait(false);
        await CloseAsync(outOfTime.Token).ConfigureAwait(false);
    }

    /// <summary>The store, which reports when only a restart lets it store commits again.</summary>
    private sealed class Watched(SqliteStore store, Action<RestartNeededException> onRestartNeeded) : IStore, IAuditLog, IFileStore
    {
        public Task<long> CreateAsync(Uuid file, Stream content, CancellationToken cancelled) => store.CreateAsync(file, content, cancelled);

        public Stream? Open(Uuid file) => store.Open(file);

        public void Delete(Uuid file) => store.Delete(file);

        public void Add(RequestRecord record) => store.Add(record);

        public void Add(SignInRecord record) => store.Add(record);

        public ILogReader Read() => store.Read();

        public Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled) => store.LoadAsync(found, cancelled);

        public async Task SaveAsync(StoredCommit commit)
        {
            try
            {
                await store.SaveAsync(commit).ConfigureAwait(false);
            }
            catch (RestartNeededException e)
            {
                onRestartNeeded(e);
                throw;
            }
        }
    }
}
