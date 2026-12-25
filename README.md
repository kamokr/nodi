![image](doc/logo.svg)

# Nodi

**Nodi** (Latin for "nodes") is a .NET framework for systems that are modelled as a tree of typed nodes. A module declares the types of nodes, their properties, permissions, rules and actions. The server holds the whole tree in memory, stores in SQLite what each commit changes, except `Memory` facts, and decides for each account what it sees and what it may do. Clients connect over a secure WebSocket and hold a copy of their account's view, which the server brings up to date after every commit.

This is version 0.3.0. Until 1.0, a minor version can change the public API. The [release history](https://github.com/kamokr/nodi/blob/master/doc/release_history.md) says what each version changes, and how to upgrade.

## Packages

| Package | Reference it to |
|---|---|
| `Nodi.Hosting` | Run a server in an ASP.NET Core application. It brings in the three packages below it. |
| `Nodi` | Write a module: its declarations, handlers and services. This is the kernel. |
| `Nodi.Sqlite` | Store the server's facts, commits and audit log in one SQLite file, and the bytes of files in a folder next to it. |
| `Nodi.Gateway` | Serve sign-in, client connections, and the upload and download of files. |
| `Nodi.Client` | Connect to a server from a .NET application, and upload and download files. |
| `Nodi.Uuid` | Pass on Nodi's ids without referencing the rest of Nodi. |

All packages target .NET 10.

`Nodi.GuiConsole` is released on its own, with a version of its own. It is a generic console for any Nodi server, and consists of WinUI 3 views that a Windows application embeds. Its [README](https://github.com/kamokr/nodi/blob/master/Nodi.GuiConsole/README.md) describes it. [Nodi.GuiConsole.App](https://github.com/kamokr/nodi/tree/master/Nodi.GuiConsole.App) is an application, `NodiConsole`, that shows the console in a window of its own.

## Installing

The packages are on nuget.org. Reference the one you need:

```shell
dotnet add package Nodi.Hosting
```

### Upgrading from 0.1.1

The first start of a server with 0.2.0 upgrades the layout of its database, and 0.1.1 cannot open the database after that. If the server makes backups, it makes one before the upgrade, from which 0.1.1 can still start. If the server does not make backups, stop it and copy the database before you upgrade.

From 0.2.0 on, the bytes of files are in a folder next to the database. The folder has the name of the database followed by `-files`, such as `cctv.db-files`. Back up, move and restore the two together. [Running a server](https://github.com/kamokr/nodi/blob/master/doc/nodi_running.md#recipes) describes how to restore a backup.

Before the server loads a module that declares a property or an argument that holds files, upgrade every client to `Nodi.Client` 0.2.0, and every application that embeds the console to `Nodi.GuiConsole` 0.3.0. Earlier versions cannot read the description of such a module, and so cannot connect.

## A first module, server and client

A module is a set of declarations. The name of each declaration starts with the module's name:

```csharp
public static class Cctv
{
    public static readonly Permission LiveView = new("Cctv.LiveView");
    public static readonly Permission Management = new("Cctv.Management", LiveView);   // an account that holds it also holds LiveView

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
builder.AddNodi(new RunSettings
    {
        Database = "/var/lib/cctv/data/cctv.db",
        KeyFile = "/var/lib/cctv/keys/cctv.key",   // not in the folder of the database or of the backups
        Backups = new("/var/lib/cctv/backups"),
    })
    .Load(Cctv.Module);
var app = builder.Build();

if (args is ["set-up", var login])                  // once: creates the database, the key file and the first administrator
{
    var administrator = await app.SetUpServerAsync(login);
    Console.WriteLine($"{administrator.Login}: {administrator.Password}");
    return;
}

app.MapNodi();                                       // POST /sign-in, GET /health and /connect, and /files/..., over HTTPS
await app.RunAsync();
```

A client signs in, connects, and reads its copy like a view. Writes and actions use the same declarations:

```csharp
var server = new NodiServer(new Uri("https://localhost:5001"));
var signedIn = await NodiClient.SignInAsync(server, login, password);
await using var connection = await NodiClient.ConnectAsync(server, signedIn.Token);

foreach (var recorder in connection.Copy.OfType(Cctv.Recorder))
    Console.WriteLine($"{recorder.Get(Core.Name)} at {recorder.Get(Cctv.Host)}");

Uuid site = ...;                                    // the id of an ambit that the account manages
await connection.WriteAsync(w => w.Create(Cctv.Recorder, site, v => v.Set(Core.Name, "Recorder 1").Set(Cctv.Host, "10.0.0.8")));
```

## Examples

The folder [examples](https://github.com/kamokr/nodi/tree/master/examples) contains a complete module, server and client, which build with the rest of the solution:

- [Cctv.Module](https://github.com/kamokr/nodi/blob/master/examples/Cctv.Module/Cctv.cs) declares recorders and their channels, with permissions, a secret, a property that only the server writes, a `Memory` property, and an action.
- [Cctv.Server](https://github.com/kamokr/nodi/blob/master/examples/Cctv.Server/Program.cs) runs a server with the module. It has a handler for the action, and a service that follows the whole world and sets the state of each recorder. For each invocation, the server creates an instance of the handler from the application's container.
- [Cctv.Client](https://github.com/kamokr/nodi/blob/master/examples/Cctv.Client/Program.cs) signs in, creates an ambit, a recorder and its channels in one commit, invokes the action, and prints the states as the server sets them.

The server listens on `https://localhost:5001` with the ASP.NET Core development certificate (`dotnet dev-certs https --trust`), and stores its database, its key file and its backups in the folder `nodi-example`. To try the examples:

```shell
cd examples/Cctv.Server
dotnet run -- set-up admin    # once; if you enter no password for the administrator, it generates one and prints it
dotnet run

cd examples/Cctv.Client       # in another terminal
dotnet run -- https://localhost:5001 admin
```

On Windows, the console shows the same server: run `dotnet run --project Nodi.GuiConsole.App` from the repository's root, and sign in to the server `localhost` on port 5001.

## Documentation

The documents in [doc](https://github.com/kamokr/nodi/tree/master/doc) are the specification: the kernel implements what they say, and the tests check their laws.

| Document | What it specifies |
|---|---|
| [Core reference](https://github.com/kamokr/nodi/blob/master/doc/nodi_core_reference.md) | Facts, nodes, views, rules, scopes, followers, roles and accounts, actions and signals, and modules |
| [Values and names](https://github.com/kamokr/nodi/blob/master/doc/nodi_values_and_names.md) | How names, ids and values are serialized and compared |
| [Persistence](https://github.com/kamokr/nodi/blob/master/doc/nodi_persistence.md) | The SQLite store, secrets on disk, and backups |
| [Sign-in](https://github.com/kamokr/nodi/blob/master/doc/nodi_sign_in.md) | Passwords, tokens and throttling |
| [Gateway](https://github.com/kamokr/nodi/blob/master/doc/nodi_gateway.md) | The protocol between clients and the server, and `Nodi.Client` |
| [Type descriptions](https://github.com/kamokr/nodi/blob/master/doc/nodi_type_descriptions.md) | How a client learns what the server's modules declare |
| [Running a server](https://github.com/kamokr/nodi/blob/master/doc/nodi_running.md) | Setting up, starting and stopping a server, handlers and services, and backups |
| [Audit](https://github.com/kamokr/nodi/blob/master/doc/nodi_audit.md) | The audit log, and who reads it |
| [Files](https://github.com/kamokr/nodi/blob/master/doc/nodi_files.md) | Pictures, documents and other files: uploading, downloading, storing and deleting them |

The [roadmap](https://github.com/kamokr/nodi/blob/master/doc/docs_roadmap.md) records what is still open, and the [style guide](https://github.com/kamokr/nodi/blob/master/doc/nodi_style_guide.md) says how the documents are written.

## Building and testing

The solution builds on Windows only, because the console and its app use WinUI 3.

```shell
dotnet build Nodi.slnx
dotnet test Nodi.slnx --filter "TestCategory!=Benchmark"
```

The benchmark of followers runs with `--filter TestCategory=Benchmark`, and takes about four minutes. Some tests measure times that the documents state. On a slow disk, set the environment variable `NODI_SLOW_DISK`: those tests then report the times without checking them. On a machine that is slower or busier than the one on which the times in the documents were measured, set `NODI_TIME_FACTOR` to how many times slower it may be, such as 5 on CI. The tests that depend on the machine's speed then wait longer, allow more time and take more samples, but they check the same things.

The access laws are also stated and proved in Isabelle/HOL, in [proof/Nodi_Access.thy](https://github.com/kamokr/nodi/blob/master/proof/Nodi_Access.thy). With Isabelle2026 installed, `isabelle build -D proof` checks the proofs.

## Releasing

When a tag is pushed, the workflow [publish.yml](https://github.com/kamokr/nodi/blob/master/.github/workflows/publish.yml) publishes packages to nuget.org once the tests pass:

- `v0.1.1` publishes the six Nodi packages, whose version is in [Directory.Build.props](https://github.com/kamokr/nodi/blob/master/Directory.Build.props).
- `console-v0.1.1` publishes `Nodi.GuiConsole`, whose version is in [its project file](https://github.com/kamokr/nodi/blob/master/Nodi.GuiConsole/Nodi.GuiConsole.csproj). It depends on the version of `Nodi.Client` in the same commit, so publish that version first.

Before you tag a version, add it to the [release history](https://github.com/kamokr/nodi/blob/master/doc/release_history.md): what it adds, changes and fixes, and what to do when upgrading to it.

If the tag's version is not the version that the projects state, nothing is published. A published version cannot be replaced: a change needs a new version.

The workflow signs in to nuget.org with trusted publishing, so no API key is stored. The repository secret `NUGET_USER` holds the name of the nuget.org account that publishes, and that account has a trusted publishing policy for the repository `kamokr/nodi` and the workflow file `publish.yml`.

## License

Nodi is released under the [MIT License](https://github.com/kamokr/nodi/blob/master/LICENSE).
