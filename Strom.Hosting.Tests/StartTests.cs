using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static Strom.Tests.Installation;

namespace Strom.Tests;

/// <summary>H3 to H6: what a server needs to start, in which order it starts and stops, and its handlers and services.</summary>
[TestClass]
public sealed class StartTests
{
    [TestMethod]
    public async Task A_server_that_cannot_start_says_why_and_releases_everything()
    {
        using var installation = new Installation();
        await FailsAsync<FileNotFoundException>("no database", "does not exist", isSetUp: false);
        Assert.IsEmpty(installation.Files(), "an ordinary start creates nothing");

        KeyFile.Create(installation.KeyFile);
        await using (var store = await SqliteStore.OpenAsync(installation.Database, KeyFile.Read(installation.KeyFile)))
            await new Server(store).StartAsync();
        await FailsAsync<InvalidOperationException>("no administrator", "No one can sign in");
        await installation.SetUpAsync();

        var misfit = new Module("Misfit") { Types = [new NodeType("Other.Type") { Under = () => [Core.Root], Manage = Permission.Nobody }] };
        var dependent = new Module("Dependent") { Types = [new NodeType("Dependent.Type") { Under = () => [misfit.Types[0]], Manage = Permission.Nobody }] };
        Action<StromBuilder> both = s => s.AddWork().Load(misfit).Load(dependent);
        await FailsAsync<InvalidOperationException>("modules that do not fit", "Misfit: ", both);
        installation.Settings = installation.Settings with { StartWithout = ["Misfit"] };
        await FailsAsync<InvalidOperationException>("a module that uses one that does not fit", "Dependent: ", both);
        var settings = installation.Settings;
        installation.Settings = settings with { KeyFile = Path.ChangeExtension(settings.Database, ".key") };
        await FailsAsync<ArgumentException>("the settings, which are checked before the modules", "is in the folder of the database", both);
        installation.Settings = settings;
        installation.Settings = installation.Settings with { StartWithout = ["Misfit", "Dependent"] };
        await using (var app = await installation.StartAsync(both))
        {
            Assert.HasCount(2, installation.Log.Where(l => l.Level == LogLevel.Warning && l.Text.Contains("without a module", StringComparison.Ordinal)));
            await app.StopAsync();
        }

        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        await FailsAsync<IOException>("a port that is taken", "address already in use", url: $"http://127.0.0.1:{((IPEndPoint)taken.LocalEndpoint).Port}", setup: s => s.AddWork().Run<Telling>());
        Assert.AreEqual("service created, service runs, service ends, service disposed", string.Join(", ", installation.Events), "what had started has ended");

        async Task FailsAsync<T>(string why, string text, Action<StromBuilder>? setup = null, string url = "http://127.0.0.1:0", bool isSetUp = true) where T : Exception
        {
            installation.Log.Clear();
            await using (var app = installation.Build(setup, url: url))
            {
                var failure = await Assert.ThrowsExactlyAsync<T>(() => app.RunAsync(), why);
                Assert.Contains(text, failure.Message, StringComparison.Ordinal, why);
                Assert.IsTrue(installation.Log.Any(l => l.Level >= LogLevel.Error && l.Text.Contains(text, StringComparison.Ordinal)), why);
            }
            if (!isSetUp)
                return;
            using var released = new FileStream(installation.Database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var unlocked = new FileStream(installation.Database + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    [TestMethod]
    public async Task A_start_that_is_cancelled_releases_the_database()
    {
        using var installation = new Installation();
        using var cancelling = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => installation.StartAsync(opened: _ => cancelling.Cancel(), cancelled: cancelling.Token));
        using var released = new FileStream(installation.Database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var unlocked = new FileStream(installation.Database + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [TestMethod]
    public async Task A_server_starts_its_services_before_it_opens_its_ports_and_stops_in_the_reverse_order()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        var (events, url) = (installation.Events, $"http://127.0.0.1:{FreePort()}");
        await using var app = installation.Build(s => s.AddWork().Run<Slow>().Run<Telling>().Run<Second>(), url: url, services: s => s.AddHostedService<Asking>().AddSingleton(new Address(url)));
        var client = default(StromConnection);
        app.Lifetime.ApplicationStarted.Register(() => events.Enqueue("application started"));
        await app.StartAsync();
        client = await ConnectAsync(app);
        client.Lost += (_, status) => events.Enqueue($"client disconnected: {(int?)status}");
        Assert.AreEqual(HttpStatusCode.OK, (await new HttpClient().GetAsync(url + "/health")).StatusCode);
        await client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, 0));
        await app.StopAsync();
        await client.DisposeAsync();
        Assert.AreEqual("""
            slow created
            service created
            service runs
            second created
            ports closed
            application started
            handler runs
            handler disposed
            client disconnected: 1001
            ports closed
            service ends
            service disposed
            """.ReplaceLineEndings(), string.Join(Environment.NewLine, events.Where(e => e != "second returns")));
        Assert.Contains("second returns", events, "a service that returns has finished, and does not run again");
        Assert.HasCount(1, events.Where(e => e == "second returns"));
        Assert.IsTrue(installation.Log.Any(l => l is (LogLevel.Information, var text) && text.StartsWith("The server has started at commit", StringComparison.Ordinal)));
        Assert.IsTrue(installation.Log.Any(l => l is (LogLevel.Information, var text) && text.StartsWith("The server has stopped at commit", StringComparison.Ordinal)));
    }

    /// <summary>A service that blocks its thread at once does not delay the start, nor the services after it.</summary>
    [TestMethod]
    public async Task A_service_that_blocks_delays_nothing()
    {
        using var installation = new Installation();
        using var release = new ManualResetEventSlim();
        await installation.SetUpAsync();
        await using var app = installation.Build(s => s.AddWork().Run<Blocking>().Run<Telling>(), services: s => s.AddSingleton(release));
        await app.StartAsync();
        await UntilAsync(() => installation.Events.Contains("service runs"), "the service after it");
        release.Set();
        await app.StopAsync();
    }

    [TestMethod]
    public async Task Each_invocation_has_a_handler_and_a_scope_of_its_own()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        await using var app = installation.Build(s => s.Load(Work.Module).Handle<Scoping>(Work.Do), services: s => s.AddScoped<Scoped>());
        await app.StartAsync();
        await using var client = await ConnectAsync(app);
        for (var i = 0; i < 2; i++)
            await client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, i));
        await Assert.ThrowsExactlyAsync<Refused>(() => client.InvokeAsync(Core.RootId, Work.Do, v => v.Set(Work.Milliseconds, -1)));
        Assert.AreEqual("0 handles 0, 0 disposed, 1 handles 1, 1 disposed, 2 handles -1, 2 disposed", string.Join(", ", installation.Events), "disposed also after a refusal");
    }

    [TestMethod]
    public async Task A_service_that_fails_runs_again_after_a_delay_that_doubles_and_stops_nothing_else()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time };
        var runs = new Runs(time);
        await installation.SetUpAsync();
        await using var app = installation.Build(s => s.AddWork().Run<Failing>(), services: s => s.AddSingleton(runs));
        await app.StartAsync();

        // it fails at once: when it runs again, in seconds after the failure
        foreach (var delay in new[] { 1, 2, 4, 8, 16, 32, 60, 60 })
            await FailsAndRunsAfterAsync(delay);
        time.Now += TimeSpan.FromSeconds(60);   // it runs for a minute, and no longer
        await FailsAndRunsAfterAsync(60);
        time.Now += TimeSpan.FromSeconds(61);
        await FailsAndRunsAfterAsync(1);
        await FailsAndRunsAfterAsync(2);

        await using (await ConnectAsync(app))   // clients are not affected
        {
        }
        Assert.HasCount(runs.Instances.Count, runs.Instances.Distinct());
        Assert.HasCount(11, installation.Log.Where(l => l.Level == LogLevel.Error && l.Text.Contains("The service Failing failed", StringComparison.Ordinal)));
        await app.StopAsync();

        async Task FailsAndRunsAfterAsync(int seconds)
        {
            var (count, faults) = (runs.Instances.Count, installation.Log.Count(IsFault));
            runs.Fail();
            await UntilAsync(() => installation.Log.Count(IsFault) > faults && time.HasTimerAt(time.Now + TimeSpan.FromSeconds(seconds)), $"a failure, and a delay of {seconds} s");
            Assert.HasCount(count, runs.Instances);
            time.Now += TimeSpan.FromSeconds(seconds);
            await UntilAsync(() => runs.Instances.Count > count, "the next run");
        }

        static bool IsFault((LogLevel Level, string Text) entry) => entry.Text.Contains("The service Failing failed", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task A_service_that_cannot_be_created_fails_like_any_other()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        await using var app = installation.Build(s => s.AddWork().Run<Failing>());   // the container has no Runs
        await app.StartAsync();
        await using var client = await ConnectAsync(app);
        await UntilAsync(() => installation.Log.Any(l => l.Level == LogLevel.Error && l.Text.Contains("The service Failing failed", StringComparison.Ordinal)), "its failure is logged");
    }

    [TestMethod]
    public async Task What_is_broken_or_lost_is_in_the_log()
    {
        using var installation = new Installation();
        await using (var app = await installation.StartAsync(s => s.AddWork().AddCctv()))
        {
            await EngineOf(app).DoAsync(TestServer.Fill);
            await app.StopAsync();
        }
        var stricter = new Property<int>("Work.Number") { Initial = 0, Min = 1 };
        var module = new Module("Work") { Permissions = [Work.Use], Extensions = [new Extension(Core.Root) { Read = Work.Use, Manage = Work.Use, Properties = [stricter] }] };
        using (var db = Folder.Open(installation.Database))   // as a disk would damage it
            Folder.Scalar(db, "UPDATE Facts SET Sealed = zeroblob(length(Sealed)) WHERE Property = 'Strom.Password' AND Node = (SELECT Node FROM Facts WHERE Property = 'Strom.Login' AND Json = '\"olga\"')");
        await using (var app = await installation.StartAsync(s => s.Load(module)))
            await app.StopAsync();
        Assert.IsTrue(installation.Log.Any(l => l.Level == LogLevel.Warning && l.Text.Contains("broken on 1 nodes (Work.Number)", StringComparison.Ordinal)));
        Assert.IsTrue(installation.Log.Any(l => l.Level == LogLevel.Warning && l.Text.Contains($"Strom.Password of node {TestServer.Id("olga")} is lost", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task An_application_has_one_server_whose_engine_is_there_once_it_has_started()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        await using var app = installation.Build(services: s => Assert.IsFalse(s.Any(d => d.ServiceType == typeof(Engine))));
        Assert.ThrowsExactly<InvalidOperationException>(() => EngineOf(app));
        await app.StartAsync();
        Assert.AreSame(EngineOf(app), EngineOf(app));

        var builder = WebApplication.CreateSlimBuilder();
        builder.AddStrom(installation.Settings);
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddStrom(installation.Settings));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    // ---- services and handlers that tell what happens to them ----

    private sealed class Telling : IService, IAsyncDisposable
    {
        private readonly ConcurrentQueue<string> _events;

        public Telling(ConcurrentQueue<string> events, Engine engine)
        {
            _events = events;
            Assert.IsNotNull(engine.Read().Find(Core.RootId));
            _events.Enqueue("service created");
        }

        public async Task RunAsync(CancellationToken stopping)
        {
            _events.Enqueue("service runs");
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping).ContinueWith(_ => { }, TaskScheduler.Default);
            _events.Enqueue("service ends");
        }

        public ValueTask DisposeAsync()
        {
            _events.Enqueue("service disposed");
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Takes a while to create.</summary>
    private sealed class Slow : IService
    {
        public Slow(ConcurrentQueue<string> events)
        {
            Thread.Sleep(300);
            events.Enqueue("slow created");
        }

        public Task RunAsync(CancellationToken stopping) => Task.CompletedTask;
    }

    private sealed class Second : IService
    {
        private readonly ConcurrentQueue<string> _events;

        public Second(ConcurrentQueue<string> events)
        {
            _events = events;
            SpinWait.SpinUntil(() => events.Contains("service runs"), TimeSpan.FromSeconds(10));
            events.Enqueue("second created");
        }

        public Task RunAsync(CancellationToken stopping)
        {
            _events.Enqueue("second returns");
            return Task.CompletedTask;
        }
    }

    private sealed class Blocking(ManualResetEventSlim release) : IService
    {
        public Task RunAsync(CancellationToken stopping)
        {
            release.Wait(CancellationToken.None);
            return Task.CompletedTask;
        }
    }

    private sealed record Address(string Url);

    /// <summary>A hosted service of .NET, which starts and stops between the server's services and the ports.</summary>
    private sealed class Asking(ConcurrentQueue<string> events, Address address) : IHostedService
    {
        public Task StartAsync(CancellationToken cancelled) => AskAsync();
        public Task StopAsync(CancellationToken cancelled) => AskAsync();

        private async Task AskAsync()
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            try
            {
                events.Enqueue($"ports open: {(await http.GetAsync(address.Url + "/health")).StatusCode}");
            }
            catch (HttpRequestException)
            {
                events.Enqueue("ports closed");
            }
        }
    }

    private sealed class Scoped
    {
        private static int _count = -1;
        public int Number { get; } = Interlocked.Increment(ref _count);
    }

    private sealed class Scoping(ConcurrentQueue<string> events, Scoped scoped, Scoped same) : IActionHandler, IAsyncDisposable
    {
        public Task HandleAsync(ActionContext context)
        {
            Assert.AreSame(scoped, same);
            var given = context.Arguments.Get(Work.Milliseconds);
            events.Enqueue($"{scoped.Number} handles {given}");
            return given >= 0 ? Task.CompletedTask : throw new Refused(Why.NotNow, "Work.Later", "Not now.");
        }

        public ValueTask DisposeAsync()
        {
            events.Enqueue($"{scoped.Number} disposed");
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The runs of <see cref="Failing"/>, the last of which a test makes fail.</summary>
    private sealed class Runs(TestTime time)
    {
        private TaskCompletionSource _failing = new();

        public ConcurrentQueue<Failing> Instances { get; } = [];
        public TestTime Time => time;

        public Task Begin(Failing instance)
        {
            var failing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _failing, failing);
            Instances.Enqueue(instance);
            return failing.Task;
        }

        public void Fail() => Volatile.Read(ref _failing).SetException(new InvalidOperationException("The device broke."));
    }

    private sealed class Failing(Runs runs) : IService
    {
        public Task RunAsync(CancellationToken stopping) => runs.Begin(this).WaitAsync(stopping);
    }
}
