using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static Nodi.Tests.Installation;

namespace Nodi.Tests;

/// <summary>H7 and H8: when a server stops, and what has happened once it has.</summary>
[TestClass]
public sealed class StopTests
{
    [TestMethod]
    [DataRow(false, DisplayName = "at once")]
    [DataRow(true, DisplayName = "after commits that store nothing")]
    public async Task A_server_stops_when_the_file_has_a_commit_that_it_does_not_have(bool storingNothing)
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        var (failing, store) = (false, default(SqliteStore));
        await using var app = installation.Build();
        app.Services.GetRequiredService<RunningServer>().Opened = s => store = s;
        var running = app.RunAsync();
        await UntilAsync(() => app.Services.GetRequiredService<RunningServer>().Gateway?.Admits == true, "the start");
        var engine = EngineOf(app);
        store!.Disk = ended =>
        {
            if (ended && failing)
                throw new IOException("The disk failed.");
        };

        failing = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => engine.DoAsync(s => s.Set(Core.RootId, Work.Number, 1)));
        failing = false;
        if (storingNothing)
            await engine.DoAsync(s => s.Set(Core.RootId, Work.Now, 1));
        Assert.IsFalse(running.IsCompleted);
        await Assert.ThrowsExactlyAsync<RestartNeededException>(() => engine.DoAsync(s => s.Set(Core.RootId, Work.Done, 1)));
        await Assert.ThrowsExactlyAsync<RestartNeededException>(() => running.WaitAsync(Machine.More(TimeSpan.FromSeconds(20))), "RunAsync throws, so the process ends with an exit code other than 0");
        Assert.IsTrue(installation.Log.Any(l => l.Level == LogLevel.Error && l.Text.StartsWith("The server stops: ", StringComparison.Ordinal)));

        await using var again = await installation.StartAsync();
        var root = EngineOf(again).Read().Get(Core.RootId);
        Assert.AreEqual((1, 0), (root.Get(Work.Number), root.Get(Work.Done)), "the commit that the disk had, and none after it");
    }

    [TestMethod, OSCondition(OperatingSystems.Windows), SupportedOSPlatform("windows")]
    [DataRow(false, 0, DisplayName = "when it is asked to stop")]
    [DataRow(true, 1, DisplayName = "when it has to be restarted")]
    public async Task A_Windows_service_reports_an_error_only_if_it_has_to_be_restarted(bool restart, int exitCode)
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        using var service = new Service();
        var failing = false;
        await using var app = installation.Build(services: s => s.AddSingleton<IHostLifetime>(service));
        app.Services.GetRequiredService<RunningServer>().Opened = s => s.Disk = ended =>
        {
            if (ended && failing)
                throw new IOException("The disk failed.");
        };
        await app.StartAsync();
        if (restart)
        {
            var engine = EngineOf(app);
            failing = true;
            await Assert.ThrowsExactlyAsync<IOException>(() => engine.DoAsync(s => s.Set(Core.RootId, Work.Number, 1)));
            await Assert.ThrowsExactlyAsync<RestartNeededException>(() => engine.DoAsync(s => s.Set(Core.RootId, Work.Number, 2)));
            await Assert.ThrowsExactlyAsync<RestartNeededException>(() => app.WaitForShutdownAsync().WaitAsync(Machine.More(TimeSpan.FromSeconds(20))));
        }
        else
        {
            await app.StopAsync();
        }
        Assert.AreEqual(exitCode, service.Reported);
    }

    [TestMethod]
    public async Task A_server_continues_while_its_disk_is_full()
    {
        using var installation = new Installation();
        ConcurrentQueue<string> faults = [];
        installation.Settings = installation.Settings with { Gateway = installation.Settings.Gateway with { OnFault = (where, _) => faults.Enqueue(where) } };
        var full = false;
        await using var app = await installation.StartAsync(opened: s => s.Disk = ended =>
        {
            if (!ended && full)
                throw new IOException("The disk is full.");
        });
        await using var client = await ConnectAsync(app);
        full = true;
        for (var i = 1; i <= 3; i++)
        {
            await Assert.ThrowsAsync<Exception>(() => client.WriteAsync(w => w.Set(Core.RootId, Work.Number, i)));
            await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Now, i));   // which stores nothing
        }
        await UntilAsync(() => client.Copy.Get(Core.RootId).Get(Work.Now) == 3, "a client still follows");
        Assert.HasCount(3, faults, "the program is told of the Gateway's faults");
        Assert.HasCount(3, installation.Log.Where(l => l.Level == LogLevel.Error && l.Text.StartsWith("A fault in the Gateway: request", StringComparison.Ordinal)), "and the operator");
        Assert.AreEqual(0, client.Copy.Get(Core.RootId).Get(Work.Number));
        full = false;
        await client.WriteAsync(w => w.Set(Core.RootId, Work.Number, 4));
        Assert.IsFalse(app.Lifetime.ApplicationStopping.IsCancellationRequested);
        await app.StopAsync();
        Assert.AreEqual("4", installation.InDatabase("SELECT Json FROM Facts WHERE Property = 'Work.Number'"));
    }

    [TestMethod]
    public async Task A_server_that_stops_while_everyone_writes_has_exactly_the_commits_that_it_confirmed()
    {
        using var installation = new Installation();
        await using var app = await installation.StartAsync(s => s.AddWork().Run<Counting>());
        ConcurrentBag<long> confirmed = [];
        var unknown = 0;
        var clients = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ConnectAsync(app)));
        var writing = clients.Select(async client =>
        {
            for (var i = 0; ; i++)
            {
                try
                {
                    confirmed.Add(await client.WriteAsync(w => w.Set(client.Account, Core.Name, $"{Uuid.NewRandom()}")));
                }
                catch (ConnectionLost)
                {
                    Interlocked.Increment(ref unknown);
                    return;
                }
                catch (OperationCanceledException)   // before its commit started
                {
                    return;
                }
            }
        }).ToList();
        var working = clients[0].InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, Machine.More(60_000)));   // which heeds that it is cancelled
        await UntilAsync(() => confirmed.Count > 100 && installation.Events.Contains("handler runs"), "writes");
        await app.StopAsync();
        await Task.WhenAll(writing);
        await Assert.ThrowsAsync<Exception>(() => working);
        foreach (var client in clients)
            await client.DisposeAsync();

        using var db = Folder.Open(installation.Database);
        foreach (var number in confirmed.Concat(Counting.Confirmed))
            Assert.AreEqual(1L, Folder.Scalar(db, $"SELECT count(*) FROM Commits WHERE Number = {number}"), $"commit {number}");
        var stored = (long)Folder.Scalar(db, "SELECT count(*) FROM Changes WHERE Property = 'Nodi.Name' AND Before IS NOT NULL")!;
        Assert.IsTrue(stored >= confirmed.Count && stored <= confirmed.Count + unknown, $"{stored} stored, {confirmed.Count} confirmed, {unknown} unknown");
        Assert.AreEqual((long)Counting.Confirmed.Count, Folder.Scalar(db, "SELECT count(*) FROM Changes WHERE Property = 'Work.Number' AND Before IS NOT NULL"), "services know the outcome of all of theirs");
    }

    [TestMethod]
    public async Task A_service_that_is_told_to_stop_can_still_commit_before_it_ends()
    {
        using var installation = new Installation();
        await using var app = await installation.StartAsync(s => s.AddWork().Run<Finishing>());
        await app.StopAsync();
        Assert.AreEqual("3", installation.InDatabase("SELECT Json FROM Facts WHERE Property = 'Work.Done'"));
        var fault = Assert.ContainsSingle(installation.Log.Where(l => l.Text.Contains("The service Finishing failed", StringComparison.Ordinal)));
        Assert.AreEqual(LogLevel.Error, fault.Level);
        Assert.IsFalse(fault.Text.Contains("runs again", StringComparison.Ordinal), "because it does not");
    }

    /// <summary>As the container disposes of it: a program stops its server first, unless it fails.</summary>
    [TestMethod]
    public async Task A_server_that_is_disposed_without_having_been_stopped_stops()
    {
        using var installation = new Installation();
        var app = await installation.StartAsync(s => s.AddWork().Run<Finishing>());
        var client = await ConnectAsync(app);
        var lost = new TaskCompletionSource<WebSocketCloseStatus?>();
        client.Lost += (_, status) => lost.TrySetResult(status);
        await app.DisposeAsync();
        Assert.AreEqual(WebSocketCloseStatus.EndpointUnavailable, await lost.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(5))), "1001");
        Assert.AreEqual("3", installation.InDatabase("SELECT Json FROM Facts WHERE Property = 'Work.Done'"));
        using (new FileStream(installation.Database + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }
        await client.DisposeAsync();
    }

    [TestMethod]
    public async Task A_service_that_ignores_its_cancellation_does_not_hold_up_a_server_that_cannot_open_its_port()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        await using var app = installation.Build(s => s.AddWork().Run<Stubborn>(), stopIn: TimeSpan.FromSeconds(1), url: $"http://127.0.0.1:{((IPEndPoint)taken.LocalEndpoint).Port}");
        await Assert.ThrowsExactlyAsync<IOException>(() => app.RunAsync());
        Assert.DoesNotContain("stubborn commits", installation.Events, "the server waited for the service that ignores its cancellation");
        await UntilAsync(() => installation.Events.Contains("stubborn refused"), "it tries to commit");
    }

    [TestMethod]
    public async Task A_handler_and_a_service_that_ignore_their_cancellation_do_not_hold_up_the_server_beyond_the_time_limit()
    {
        using var installation = new Installation();
        await using var app = await installation.StartAsync(s => s.AddWork().Run<Stubborn>(), stopIn: TimeSpan.FromSeconds(2));
        await using var client = await ConnectAsync(app);
        var working = client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, Machine.More(4000)).Set(Work.Stubborn, true));
        await UntilAsync(() => installation.Events.Contains("handler runs"), "the handler");
        await app.StopAsync();
        await app.DisposeAsync();   // as RunAsync does
        Assert.IsFalse(installation.Events.Contains("handler disposed") || installation.Events.Contains("stubborn commits"), "the server waited for the handler or the service that ignores its cancellation");
        Assert.IsTrue(installation.Log.Any(l => l.Level == LogLevel.Warning && l.Text.Contains("The services did not end within the time limit", StringComparison.Ordinal)));
        await using (var store = await SqliteStore.OpenAsync(installation.Database, KeyFile.Read(installation.KeyFile)))   // the file is released
        {
        }
        await UntilAsync(() => installation.Events.Contains("handler disposed") && installation.Events.Contains("stubborn commits"), "both try to commit");
        await Assert.ThrowsAsync<Exception>(() => working);
        Assert.AreEqual("0", installation.InDatabase("SELECT Json FROM Facts WHERE Property = 'Work.Done'"), "what they commit after that is refused");
        Assert.Contains("stubborn refused", installation.Events);
    }

    // ---- in another process ----

    [TestMethod]
    public async Task The_process_ends_with_0_when_it_is_asked_to_stop_and_with_another_code_when_it_has_to_be_restarted()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        foreach (var command in new[] { "stop", "fail" })
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { typeof(StopTests).Assembly.Location, "run", installation.Root })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            try
            {
                var errors = process.StandardError.ReadToEndAsync();
                Assert.AreEqual("started", await process.StandardOutput.ReadLineAsync().WaitAsync(Machine.More(TimeSpan.FromSeconds(30))));
                await process.StandardInput.WriteLineAsync(command);
                await process.WaitForExitAsync(new CancellationTokenSource(Machine.More(TimeSpan.FromSeconds(30))).Token);
                if (command == "stop")
                    Assert.AreEqual(0, process.ExitCode, await errors);
                else
                    Assert.AreNotEqual(0, process.ExitCode);
                Assert.AreEqual(command == "fail", (await errors).Contains(nameof(RestartNeededException), StringComparison.Ordinal));
            }
            finally
            {
                process.Kill();   // which does nothing if it has ended
            }
        }
        await using var app = await installation.StartAsync();
        Assert.AreEqual(1, EngineOf(app).Read().Get(Core.RootId).Get(Work.Number));
    }

    /// <summary>The server in the other process. It does what it reads.</summary>
    internal static Task RunAsync(string folder) => RunAsync(folder, _ => { }, () => Console.WriteLine("started"), () => Task.FromResult(Console.ReadLine()));

    /// <summary>The server as a Windows service, in a folder in which it sets itself up. It tells of each start in one file, and fails once another one is there.</summary>
    internal static async Task RunAsServiceAsync(string folder)
    {
        try
        {
            await RunAsync(folder, services => services.AddWindowsService(), () => File.AppendAllText(Path.Combine(folder, "started.txt"), $"{Environment.ProcessId}{Environment.NewLine}"), async () =>
            {
                var fail = Path.Combine(folder, "fail");
                while (!File.Exists(fail))
                    await Task.Delay(100);
                File.Delete(fail);
                return "fail";
            });
        }
        catch (Exception e)
        {
            File.AppendAllText(Path.Combine(folder, "errors.txt"), $"{e}{Environment.NewLine}");
            throw;
        }
    }

    private static async Task RunAsync(string folder, Action<IServiceCollection> services, Action started, Func<Task<string?>> next)
    {
        var builder = WebApplication.CreateSlimBuilder();
        services(builder.Services);
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new ConcurrentQueue<string>());
        builder.AddNodi(SettingsIn(folder)).AddWork();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNodi();
        if (!File.Exists(SettingsIn(folder).Database))
            await app.SetUpServerAsync("admin");
        var failing = false;
        app.Services.GetRequiredService<RunningServer>().Opened = store => store.Disk = ended =>
        {
            if (ended && failing)
                throw new IOException("The disk failed.");
        };
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            started();
            if (await next() == "stop")
            {
                app.Lifetime.StopApplication();
                return;
            }
            var before = EngineOf(app).Read().Get(Core.RootId).Get(Work.Number);
            for (var i = 1; i <= 2; i++)
            {
                try
                {
                    failing = i == 1;
                    await EngineOf(app).DoAsync(s => s.Set(Core.RootId, Work.Number, before + i));
                }
                catch (Exception)
                {
                }
            }
        }));
        await app.RunAsync();
    }

    /// <summary>The host of a Windows service, except that Windows did not start it.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class Service : ServiceBase, IHostLifetime
    {
        /// <summary>The exit code when .NET reports to Windows that the service has stopped. Null: it has not.</summary>
        public int? Reported { get; private set; }

        public Task WaitForStartAsync(CancellationToken cancelled) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancelled)
        {
            Reported = ExitCode;
            return Task.CompletedTask;
        }
    }

    /// <summary>Commits continuously, until it is told to stop.</summary>
    private sealed class Counting(Engine engine) : IService
    {
        public static ConcurrentBag<long> Confirmed { get; } = [];

        public async Task RunAsync(CancellationToken stopping)
        {
            for (var i = 1; !stopping.IsCancellationRequested; i++)
                Confirmed.Add(await engine.DoAsync(s => s.Set(Core.RootId, Work.Number, i), cancelled: CancellationToken.None));
        }
    }

    /// <summary>Has something left to do when it is told to stop, and then fails.</summary>
    private sealed class Finishing(Engine engine) : IService
    {
        public async Task RunAsync(CancellationToken stopping)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping).ContinueWith(_ => { }, TaskScheduler.Default);
            await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None);
            await engine.DoAsync(s => s.Set(Core.RootId, Work.Done, 3), cancelled: CancellationToken.None);
            throw new InvalidOperationException("The device broke.");
        }
    }

    private sealed class Stubborn(Engine engine, ConcurrentQueue<string> events) : IService
    {
        public async Task RunAsync(CancellationToken stopping)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping).ContinueWith(_ => { }, TaskScheduler.Default);
            await Task.Delay(Machine.More(TimeSpan.FromSeconds(4)), CancellationToken.None);
            events.Enqueue("stubborn commits");
            try
            {
                await engine.DoAsync(s => s.Set(Core.RootId, Work.Done, 5), cancelled: CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                events.Enqueue("stubborn refused");
            }
        }
    }
}
