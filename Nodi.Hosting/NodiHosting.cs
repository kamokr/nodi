using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nodi;

/// <summary>Runs a server in an ASP.NET Core application (doc/nodi_running.md).</summary>
public static class NodiHosting
{
    /// <summary>Adds a server to the application, which starts and stops with it.</summary>
    /// <returns>To which the program adds modules, handlers and services.</returns>
    public static NodiBuilder AddNodi(this IHostApplicationBuilder builder, RunSettings settings)
    {
        if (builder.Services.Any(s => s.ServiceType == typeof(NodiBuilder)))
            throw new InvalidOperationException("The application already has a server.");
        var parts = new NodiBuilder();
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(parts);
        builder.Services.AddSingleton<RunningServer>();
        builder.Services.AddSingleton(container => container.GetRequiredService<RunningServer>().Engine);
        builder.Services.AddHostedService(container => container.GetRequiredService<RunningServer>());
        return parts;
    }

    /// <summary>Serves the Gateway's endpoints in the application (G1). The Gateway admits clients once the server has started.</summary>
    public static void MapNodi(this WebApplication app)
    {
        var server = ServerOf(app);
        app.UseWebSockets();
        app.MapPost("/sign-in", Serve((gateway, context) => gateway.SignInAsync(context)));
        app.MapGet("/health", Serve((gateway, context) => gateway.HealthAsync(context)));
        app.MapPost(Gateway.FilesRoute, Serve((gateway, context) => gateway.UploadAsync(context)));
        app.MapGet(Gateway.FilesRoute, Serve((gateway, context) => gateway.DownloadAsync(context)));
        app.Map("/connect", Serve((gateway, context) => gateway.ConnectAsync(context)));   // any method: over HTTP/2, an upgrade is a CONNECT

        RequestDelegate Serve(Func<Gateway, HttpContext, Task> endpoint) => context => endpoint(server.Gateway!, context);   // it is there before the ports are open
    }

    // ---- while the server is stopped ----

    /// <summary>Creates the server's files where they do not exist, and its first administrator (H2).</summary>
    /// <param name="password">15 to 1024 characters. Null: a random one is generated.</param>
    /// <exception cref="InvalidOperationException">The server has already been set up.</exception>
    public static Task<Administrator> SetUpServerAsync(this IHost app, string login, string? password = null) => Administrators.SetUpAsync(ServerOf(app), login, password);

    /// <summary>Gives an administrator of the server a new password, and enables their account (H2).</summary>
    /// <param name="password">15 to 1024 characters. Null: a random one is generated.</param>
    /// <exception cref="InvalidOperationException">No administrator of the server has the login.</exception>
    public static Task<Administrator> RecoverAdministratorAsync(this IHost app, string login, string? password = null) => Administrators.RecoverAsync(ServerOf(app), login, password);

    /// <summary>Clears the secrets that were sealed with keys that the server no longer has, so that it can start without those keys (P6). Creates a key file with a new key if there is none.</summary>
    /// <returns>The cells whose secrets were cleared.</returns>
    public static async Task<IReadOnlyList<Fact>> ForgetLostKeysAsync(this IHost app)
    {
        await using var store = await ServerOf(app).OpenStoreAsync(create: false, forgetLost: true).ConfigureAwait(false);
        return store.Lost;
    }

    /// <summary>Generates a new token key, so that everyone has to sign in again (L4).</summary>
    public static async Task EndSessionsAsync(this IHost app)
    {
        await using var store = await ServerOf(app).OpenStoreAsync(create: false, endSessions: true).ConfigureAwait(false);
    }

    // ---- while it runs ----

    /// <summary>Makes a backup of the running server (P8).</summary>
    public static Task BackupAsync(this IHost app, string path) => ServerOf(app).BackupAsync(path);

    private static RunningServer ServerOf(IHost app) => app.Services.GetRequiredService<RunningServer>();
}
