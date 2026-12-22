# Strom

**Strom** ("tree" in Czech) is a .NET framework for systems that are modelled as a tree of typed nodes. A module declares the types of nodes, their properties, permissions, rules and actions. The server holds the whole tree in memory, stores every commit in SQLite, and decides for each account what it sees and what it may do. Clients connect over a secure WebSocket and keep a copy of their account's view, which the server keeps up to date after every commit.

This is version 0.1.0, the first release. Until 1.0, a minor version can change the public API.

## Packages

| Package | Reference it to |
|---|---|
| `Strom.Hosting` | Run a server in an ASP.NET Core application. It brings in the three below it. |
| `Strom` | Write a module: its declarations, handlers and services. This is the kernel. |
| `Strom.Sqlite` | Store the server's facts, commits and audit log in one SQLite file. |
| `Strom.Gateway` | Serve sign-in and client connections. |
| `Strom.Client` | Connect to a server from a .NET application. |
| `Strom.Uuid` | Pass Strom's ids without referencing anything else of Strom. |

All packages target .NET 10.

`Strom.GuiConsole` is released on its own, with a version of its own. It is a generic console for any Strom server, as WinUI 3 views that a Windows application embeds, and its [README](Strom.GuiConsole/README.md) describes it. [Strom.GuiConsole.App](Strom.GuiConsole.App) shows the console in a window of its own, `StromConsole`.

## Installing

The packages are published to GitHub Packages, which needs a personal access token (classic) with the `read:packages` scope, even to read them. Add the feed once:

```shell
dotnet nuget add source https://nuget.pkg.github.com/kamokr/index.json --name strom --username <your GitHub login> --password <the token> --store-password-in-clear-text
```

Then reference a package as usual:

```shell
dotnet add package Strom.Hosting --version 0.1.0
```

A package on nuget.org could have the same name as one of Strom's. To take Strom's packages from this feed only, map them to it in a `nuget.config`, next to the solution or in your user profile:

```xml
<packageSourceMapping>
  <packageSource key="strom">
    <package pattern="Strom" />
    <package pattern="Strom.*" />
  </packageSource>
  <packageSource key="nuget.org">
    <package pattern="*" />
  </packageSource>
</packageSourceMapping>
```

## A first module, server and client

A module is a set of declarations. Each name starts with the module's name:

```csharp
public static class Cctv
{
    public static readonly Permission LiveView = new("Cctv.LiveView");
    public static readonly Permission Management = new("Cctv.Management", LiveView);   // whoever holds it holds LiveView too

    public static readonly Property<string> Host = new("Cctv.Host") { Required = true, MaxLength = 255 };

    public static readonly NodeType Recorder = new("Cctv.Recorder")
    {
        Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Host],
    };

    public static readonly Module Module = new("Cctv") { Permissions = [LiveView, Management], Types = [Recorder] };
}
```

A server is an ASP.NET Core application that loads modules:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddStrom(new RunSettings
    {
        Database = "/var/lib/cctv/data/cctv.db",
        KeyFile = "/var/lib/cctv/keys/cctv.key",   // not in the folder of the database or of the backups
        Backups = new("/var/lib/cctv/backups"),
    })
    .Load(Cctv.Module);
var app = builder.Build();

if (args is ["set-up", var login])                  // once: creates the files and the first administrator
{
    var administrator = await app.SetUpServerAsync(login);
    Console.WriteLine($"{administrator.Login}: {administrator.Password}");
    return;
}

app.MapStrom();                                      // POST /sign-in, GET /health and /connect, over HTTPS
await app.RunAsync();
```

A client signs in, connects, and reads its copy like a view. Writes and actions use the same declarations:

```csharp
var server = new StromServer(new Uri("https://localhost:5001"));
var signedIn = await StromClient.SignInAsync(server, login, password);
await using var connection = await StromClient.ConnectAsync(server, signedIn.Token);

foreach (var recorder in connection.Copy.OfType(Cctv.Recorder))
    Console.WriteLine($"{recorder.Get(Core.Name)} at {recorder.Get(Cctv.Host)}");

Uuid site = ...;                                    // the id of an ambit that the account manages
await connection.WriteAsync(w => w.Create(Cctv.Recorder, site, v => v.Set(Core.Name, "Recorder 1").Set(Cctv.Host, "10.0.0.8")));
```

## Examples

The folder [examples](examples) holds a complete module, server and client, which build with the rest of the solution:

- [Cctv.Module](examples/Cctv.Module/Cctv.cs) declares recorders and their channels, with permissions, a secret, a property that only the server writes, a property held in memory, and an action.
- [Cctv.Server](examples/Cctv.Server/Program.cs) runs a server with the module. It has a handler for the action, created from the container for each invocation, and a service that follows the whole world and sets the state of each recorder.
- [Cctv.Client](examples/Cctv.Client/Program.cs) signs in, creates an ambit, a recorder and its channels in one commit, invokes the action, and prints the states as the server sets them.

The server listens on `https://localhost:5001` with the ASP.NET Core development certificate (`dotnet dev-certs https --trust`), and keeps its files in the folder `strom-example`. To try them:

```shell
cd examples/Cctv.Server
dotnet run -- set-up admin    # once; prints the administrator's password if you leave it empty
dotnet run

cd examples/Cctv.Client       # in another terminal
dotnet run -- https://localhost:5001 admin
```

On Windows, the console shows the same server: run `dotnet run --project Strom.GuiConsole.App` from the repository's root, and sign in to `https://localhost:5001`.

## Documentation

The documents in [doc](doc) are the specification: the kernel implements what they say, and the tests check their laws.

| Document | What it specifies |
|---|---|
| [Core reference](doc/strom_core_reference.md) | Facts, nodes, views, rules, scopes, followers, roles and accounts, actions and signals, and modules |
| [Values and names](doc/strom_values_and_names.md) | How names, ids and values are serialized and compared |
| [Persistence](doc/strom_persistence.md) | The SQLite store, secrets on disk, and backups |
| [Sign-in](doc/strom_sign_in.md) | Passwords, tokens and throttling |
| [Gateway](doc/strom_gateway.md) | The protocol between clients and the server, and `Strom.Client` |
| [Type descriptions](doc/strom_type_descriptions.md) | How a client learns what the server's modules declare |
| [Running a server](doc/strom_running.md) | Setting up, starting and stopping a server, handlers and services, and backups |
| [Audit](doc/strom_audit.md) | The audit log, and who reads it |

The [roadmap](doc/docs_roadmap.md) records what is still open, and the [style guide](doc/strom_style_guide.md) says how the documents are written.

## Building and testing

The solution builds on Windows only, because the console and its app use WinUI 3.

```shell
dotnet build Strom.slnx
dotnet test Strom.slnx --filter "TestCategory!=Benchmark"
```

The benchmark of followers runs with `--filter TestCategory=Benchmark`, and takes about four minutes. Some tests measure times that the documents state; on a slow disk, set the environment variable `STROM_SLOW_DISK`.

The access laws are also stated and proved in Isabelle/HOL, in [proof/Strom_Access.thy](proof/Strom_Access.thy). With Isabelle2026 installed, `isabelle build -D proof` checks the proofs.

## Releasing

A tag publishes packages to GitHub Packages, through the workflow [publish.yml](.github/workflows/publish.yml), once the tests pass:

- `v0.1.0` publishes the six Strom packages, whose version is in [Directory.Build.props](Directory.Build.props).
- `console-v0.1.0` publishes `Strom.GuiConsole`, whose version is in [its project file](Strom.GuiConsole/Strom.GuiConsole.csproj). It depends on the version of `Strom.Client` in the same commit, so that version is published first.

If the tag's version is not the version that the projects state, nothing is published. A published version cannot be replaced: a change needs a new version.
