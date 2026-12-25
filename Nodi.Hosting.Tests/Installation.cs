using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nodi.Tests;

/// <summary>Where a server is installed: a folder each for the database, the key file and the backups. A program, as an operator runs it, is built anew for each run.</summary>
internal sealed class Installation : IDisposable
{
    private const string Passphrase = TestServer.Passphrase;

    private readonly Folder _folder = new();

    public Installation()
    {
        foreach (var name in new[] { "data", "keys", "backups" })
            Directory.CreateDirectory(_folder.File(name));
        Settings = SettingsIn(_folder.Path);
    }

    public string Database => Settings.Database;
    public string KeyFile => Path.Combine(_folder.Path, "keys", "test.key");
    public string Backups => Path.Combine(_folder.Path, "backups");
    public string Root => _folder.Path;

    public RunSettings Settings { get; set; }

    /// <summary>Everything that the programs have logged, at every level.</summary>
    public ConcurrentQueue<(LogLevel Level, string Text)> Log { get; } = [];

    /// <summary>Called with each text that is logged, before what logs it continues.</summary>
    public Action<string>? Logged { get; set; }

    /// <summary>What services, handlers and what they use have done, in its order.</summary>
    public ConcurrentQueue<string> Events { get; } = [];

    public static RunSettings SettingsIn(string folder) => new()
    {
        Database = Path.Combine(folder, "data", "test.db"), KeyFile = Path.Combine(folder, "keys", "test.key"), Backups = null, SignIn = TestServer.Quick,
        Gateway = new() { TrustedProxies = [IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("::1/128")] },   // which terminate TLS, as far as the Gateway knows
    };

    /// <param name="setup">What the server loads. Null: the module <see cref="Work"/>.</param>
    /// <param name="stopIn">The time limit of a stop.</param>
    public WebApplication Build(Action<NodiBuilder>? setup = null, TimeSpan? stopIn = null, string url = "http://127.0.0.1:0", Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(url);
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(new Logs(this));
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = stopIn ?? TimeSpan.FromSeconds(30));
        builder.Services.AddSingleton(Events);
        services?.Invoke(builder.Services);
        var nodi = builder.AddNodi(Settings);
        (setup ?? (s => s.AddWork()))(nodi);
        var app = builder.Build();
        app.MapNodi();
        return app;
    }

    public async Task<Administrator> SetUpAsync(string login = "admin", string? password = Passphrase)
    {
        await using var app = Build();
        return await app.SetUpServerAsync(login, password);
    }

    /// <summary>A server that has been set up, and runs.</summary>
    public async Task<WebApplication> StartAsync(Action<NodiBuilder>? setup = null, TimeSpan? stopIn = null, Action<SqliteStore>? opened = null, CancellationToken cancelled = default)
    {
        if (!File.Exists(Database))
            await SetUpAsync();
        var app = Build(setup, stopIn);
        app.Services.GetRequiredService<RunningServer>().Opened = opened;
        await app.StartAsync(cancelled);
        return app;
    }

    public static NodiServer ServerAt(WebApplication app)
        => new(new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First())) { ReconnectDelay = TimeSpan.FromMilliseconds(20) };

    public static async Task<NodiConnection> ConnectAsync(WebApplication app, string login = "admin", string password = Passphrase)
        => await NodiClient.ConnectAsync(ServerAt(app), (await NodiClient.SignInAsync(ServerAt(app), login, password)).Token);

    public static Engine EngineOf(IHost app) => app.Services.GetRequiredService<Engine>();

    /// <summary>What the database contains, read without the server, which has released it.</summary>
    public object? InDatabase(string sql)
    {
        using var db = Folder.Open(Database);
        return Folder.Scalar(db, sql);
    }

    /// <summary>All the files under a folder, with their contents.</summary>
    public Dictionary<string, byte[]> Files() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(Root, f), File.ReadAllBytes);

    /// <summary>Waits until something that happens in the background has happened.</summary>
    public static async Task UntilAsync(Func<bool> happened, string what)
    {
        for (var i = 0; !happened(); i++)
        {
            if (i > Machine.More(1500))
                Assert.Fail($"It did not happen within {Machine.More(15.0):F0} s: {what}");
            await Task.Delay(10);
        }
    }

    public void Dispose() => _folder.Dispose();

    private sealed class Logs(Installation installation) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = $"{formatter(state, exception)} {exception}";
            installation.Log.Enqueue((logLevel, text));
            installation.Logged?.Invoke(text);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A module that adds to the root a number, which clients write, a state, pictures, and an action whose handler takes a while.</summary>
internal static class Work
{
    public static readonly Permission Use = new("Work.Use");
    public static readonly Property<int> Number = new("Work.Number") { Initial = 0 };
    public static readonly Property<int> Done = new("Work.Done") { Initial = 0 };
    public static readonly Property<int> Now = new("Work.Now") { Memory = true, Initial = 0 };
    public static readonly Property<FileRef> Picture = new("Work.Picture") { AuditDownloads = true };
    public static readonly Map<FileRef> Pictures = new("Work.Pictures");
    public static readonly Property<int> Milliseconds = new("Work.Milliseconds") { Required = true };

    /// <summary>Whether the handler ignores that it is cancelled.</summary>
    public static readonly Property<bool> Stubborn = new("Work.Stubborn") { Initial = false };
    public static readonly NodeAction Do = new("Work.Do", Use) { Arguments = [Milliseconds, Stubborn] };

    public static readonly Module Module = new("Work")
    {
        Permissions = [Use], Extensions = [new Extension(Core.Root) { Read = Use, Manage = Use, Properties = [Number, Done, Now, Picture, Pictures], Actions = [Do] }],
    };

    /// <summary>One line for a program, as the document recommends to the authors of modules.</summary>
    public static NodiBuilder AddWork(this NodiBuilder nodi) => nodi.Load(Module).Handle<Doing>(Do);

    /// <summary>The kernel's sample module, whose tree has accounts in ambits. No test here invokes its actions.</summary>
    public static NodiBuilder AddCctv(this NodiBuilder nodi)
    {
        nodi.Load(Cctv.Module);
        foreach (var action in new[] { Cctv.GetDeviceInfo, Cctv.Export, Cctv.Identify, Cctv.Move })
            nodi.Handle(action, _ => Task.CompletedTask);
        return nodi;
    }
}

/// <summary>Uses what the container gives it, and tells what happens to it.</summary>
internal sealed class Doing(ConcurrentQueue<string> events, Engine engine) : IActionHandler, IDisposable
{
    public async Task HandleAsync(ActionContext context)
    {
        events.Enqueue("handler runs");
        await Task.Delay(context.Arguments.Get(Work.Milliseconds), context.Arguments.Get(Work.Stubborn) ? CancellationToken.None : context.Cancelled);
        context.Renew();
        context.Scope.Set(Core.RootId, Work.Done, engine.Read().Get(Core.RootId).Get(Work.Done) + 1);
    }

    public void Dispose() => events.Enqueue("handler disposed");
}
