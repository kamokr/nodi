# Nodi: running a server

## What this is

The [core](nodi_core_reference.md) specifies a server as the program that starts it sees it: the program loads modules, passes a store to `new Server(store)`, and calls `StartAsync`. [Persistence](nodi_persistence.md), [Sign-in](nodi_sign_in.md) and the [Gateway](nodi_gateway.md) each leave something to that program: the keys, the first administrator, backups, the order in which the parts start and stop, and what to do when commits can no longer be stored. This document specifies how Nodi does all of this, so that programs do not each have to do it themselves.

The **program** is the application that runs the server. It is an ASP.NET Core application, and it uses an assembly of its own for this, `Nodi.Hosting`, which is built on the kernel, `Nodi.Sqlite` and `Nodi.Gateway`. The assembly uses only their public API. A program that needs something else, such as a test, can still use the kernel, the store and the Gateway directly.

It is written for those who build `Nodi.Hosting`; for authors of programs and modules; and for those who operate servers: who set them up, back them up and recover them.

Its decisions are confirmed (2026-12-21), and it is built, in `Nodi.Hosting`, with the tests listed under [Testing the laws](#testing-the-laws) in `Nodi.Hosting.Tests`. It changed the store, as [Persistence](nodi_persistence.md) describes: a commit that the disk stored but reported as failed blocks every commit after it, the store tells this refusal apart from other failures, and a store that is being closed finishes its commit and refuses later ones (P3). [Audit](nodi_audit.md) added to it: the server passes the records of requests and sign-ins to the store, deletes old ones, and makes a backup before it upgrades the layout of its database.

### How to read it

As in the core, the numbered statements (H1, H2, ...) are the laws, and the text and tables around them define their terms. The items under *What follows* are consequences of the laws.

```csharp
var builder = WebApplication.CreateBuilder(args);            // ports, TLS and logging are ASP.NET Core's settings
builder.AddNodi(new RunSettings
    {
        Database = "/var/lib/vms/data/vms.db",
        KeyFile = "/var/lib/vms/keys/vms.key",
        Backups = new("/mnt/backup/vms"),
    })
    .Load(Cctv.Module)
    .Handle<Identifying>(Cctv.Identify)
    .Run<Recorders>();
var app = builder.Build();

if (args is ["set-up", var login])                           // once, before the server first starts
{
    Console.Write("Password, or nothing to generate one: ");
    var typed = Console.ReadLine();
    var administrator = await app.SetUpServerAsync(login, string.IsNullOrEmpty(typed) ? null : typed);
    Console.WriteLine($"{administrator.Login}: {administrator.Password}");
    return;
}

app.MapNodi();                                               // the Gateway's endpoints
await app.RunAsync();
```

---

## Setting up

**H1.** A server has a **database**, which is the store's file (P1), and a **key file**, which holds the server's keys (P6). A server whose database or key file does not exist does not start, because only setting up a server creates them (H2). (If a key file was lost, [`ForgetLostKeysAsync`](#settings) creates a new one.) The key file is in neither the folder of the database nor the folder of the backups, nor in a folder under either of them; otherwise the server does not start.

The key file is a text file with one key on each line, newest first, in base64. When it is created, only the account of the operating system that created it can read it and write to it; on Windows, so can `SYSTEM` and the group of administrators. A program that stores its keys elsewhere, such as in a key vault, passes them in `Keys` instead. Such a server has no key file.

**H2.** One method **sets up** a server, with its first administrator, and another **recovers** an administrator who cannot sign in. Both run while the server is stopped. They start the kernel as H3 specifies, but start no services and admit no clients. They make one commit, for the server, and then close the store.

| Method | |
|---|---|
| `SetUpServerAsync(login, password)` | Creates the server's files where they do not exist: if there is neither a database nor a key file, it generates a key and creates both; if there is only the key file, or if the program passes `Keys`, it creates the database with those keys; if there is only the database, it fails. In the commit, it creates an account directly under the root, with this login and password, and a role for it that grants `*` on the root. It fails, and commits nothing, if the database already contains an account. |
| `RecoverAdministratorAsync(login, password)` | Gives the account with this login the new password, and enables the account. It fails, and commits nothing, unless the account is directly under the root and has a role that grants `*` on the root. The failure names the logins of the accounts that do. |

Both methods convert the login to lower case, as at sign-in (L2), and return the account, its login and the password. The password can be left out: the method then generates one with 125 random bits, written as 25 characters in five groups separated by hyphens, in lower-case letters and digits, without `i`, `l`, `o` and `u`. A password that is passed has 15 to 1024 characters (L1); otherwise the method fails before it creates or changes anything. Nodi does not log the password, and stores only its hash (L1).

### What follows

- **A server without an administrator never admits a client** (H4), so no visitor can claim a new server before its owner does.
- **Setting up a server twice changes nothing,** because the second time fails. A setup that was interrupted, for example after it created the files, is completed by running it again.
- **Neither method can grant anyone more than before,** except for the first administrator: recovering only gives a new password to someone who already is an administrator, and a mistyped login fails.
- **Recovering an administrator ends the account's sessions** (L3).
- **Whoever can run the program with the server's files** can recover an administrator, and needs no password for it. They can already read and change everything in those files.
- **Neither method can run beside the server,** because the server has the database open (P1). It fails after 10 seconds.
- **The audit log shows both,** as commits of the server, with `true` in place of the password's hash (P4).
- **An installer can ask for the password,** or show the generated one. An installer that passes a password on a command line leaves it in the process list and possibly in logs, so it is better read from a prompt or from standard input.
- **A wrong path does not start an empty server.** If the disk that holds the database is not mounted, the server does not start, because only setting up creates a database.
- **The server's own account of the operating system has to be able to read the key file.** The setup is therefore run as that account, or that account is given read access to the file afterwards. Otherwise the server does not start.
- **A copy of the database's folder, or of the backups, does not contain the keys.** The key file is backed up separately, once, and again whenever a key is replaced (P6). Without it, every secret in the database and in its backups is lost.

---

## Starting

**H3.** A server **starts** in this order:

1. It checks the settings (H1).
2. It checks the modules. If one does not fit (M3), the server does not start, unless `StartWithout` names that module.
3. It reads the keys (H1), opens the store (P1, P2, P6), for which it makes a backup if the store upgrades the layout of the database (H9), and starts the kernel in the order that the core specifies ([Modules](nodi_core_reference.md#modules)).
4. It checks that someone can sign in as the server's administrator (H4).
5. It starts the services (H6).
6. It opens its ports, and the Gateway admits clients (G1).

If a step fails, the server closes what it has opened, within the time limit of H8, and `RunAsync` throws an exception that says why.

**H4.** A server on which A4 does not hold does not start.

### What follows

- **The kernel still accepts what is broken** (R2), including A4: refusing to start is the behaviour of `Nodi.Hosting`. No commit can break A4 while the server runs, so checking it once is enough.
- **A4 can be broken in an existing database** if the key that sealed the administrators' passwords was lost and what it sealed was cleared (P6), or if a sealed password was damaged (P5). Recovering an administrator repairs it.
- **Until the server is ready, its ports are closed.** A probe of `GET /health` is therefore refused a connection for as long as the kernel takes to start, which is 0.5 s in the example world and 6.6 s in the larger one (Persistence), and for as long as listing the broken rules takes (H10), which is up to 0.1 s in the example world. It receives 503 only between the opening of the ports and the admission of clients (G1).
- **A module that does not fit stops the server by default,** because running without it can lose data: while it is not loaded, deleting an ambit also deletes the module's nodes there (N3, and the core's Decisions).
- **A module that the program does not load is not checked.** The program decides which modules to load, for example by what is licensed. Nodi itself knows nothing of licences.
- **If an exception from `RunAsync` is not caught, the process ends with an exit code other than 0,** by which service managers recognize a failure.

---

## Handlers and services

**H5.** The program can give an action a **handler class**, which implements `IActionHandler`. For each invocation, the server creates an instance from the application's container, in a dependency injection scope of its own, and disposes that scope when the handler has finished.

**H6.** A **service** is a class that implements `IService`. The server creates each service from the container and calls its `RunAsync`, in the order in which the program added the services, without waiting for them to do anything. If `RunAsync` throws, the fault is reported to the log (H9), and the server creates a new instance and runs it after a delay. The delay is 1 second, and doubles with each further failure up to 1 minute. It starts again at 1 second after a run that lasted longer than 1 minute. If `RunAsync` returns, the service has finished, and is not run again until the server restarts.

```csharp
public interface IActionHandler
{
    Task HandleAsync(ActionContext context);
}

public interface IService
{
    Task RunAsync(CancellationToken stopping);
}

public sealed class Recorders(Engine engine, IDevices devices) : IService
{
    public async Task RunAsync(CancellationToken stopping)
    {
        var follower = engine.Follow(null);
        await foreach (var _ in follower.ReadAllAsync(stopping))
            await devices.MatchAsync(engine.Read().OfType(Cctv.Recorder), stopping);
    }
}
```

The container holds the `Engine`, as a singleton, once the kernel has started.

### What follows

- **A failing service stops nothing else,** like any other fault of a module (core, [Errors](nodi_core_reference.md#errors)). Clients stay connected, and the states that the service last reported remain until it runs again.
- **A new instance has none of the old one's memory.** The core's recipe for services needs none, because such a service compares what runs with what is there.
- **Clients can connect before a service has reported anything.** Until then, they see the initial values of its states, such as `Unknown`.
- **A job that is done once,** such as turning one node into several after an upgrade, is a service that returns. It runs at every startup, so it first checks whether there is anything left to do.
- **Hosted services of .NET** (`IHostedService`) are created before the kernel starts, so one that takes the `Engine` in its constructor cannot be created. Whatever needs the engine is an `IService`.
- **A module provides one method that adds all its parts,** so that a program adds the module with one line:

```csharp
public static NodiBuilder AddCctv(this NodiBuilder nodi) => nodi
    .Load(Cctv.Module)
    .Handle<Identifying>(Cctv.Identify)
    .Run<Recorders>();
```

---

## When commits cannot be stored

**H7.** When the store refuses a commit because the file holds a commit that the server does not have (P3), the server stops as H8 specifies, and `RunAsync` throws. If the server runs as a Windows service, it reports to Windows that it stopped with error 1. After any other failure to store a commit, the server continues.

### What follows

- **Only a restart can help in the first case.** The disk stored a commit but reported a failure, so the world in memory lacks a commit that the file has. The store detects this at the next commit that stores something, and refuses it and every commit after it. The next startup reads the commit that was lacking with the rest.
- **The program does not restart itself.** The service manager restarts it, if it is configured to: `Restart=on-failure` under systemd, recovery actions for a Windows service, or a restart policy for a container.
- **A Windows service needs a second setting to be restarted.** .NET completes its shutdown and then reports the stop to Windows, so for Windows the service has stopped with an error, and has not crashed. Windows runs the recovery actions after such a stop only if they are turned on for it ([Recipes](#recipes)). Without that setting, the server stays stopped.
- **A full disk does not stop the server.** Commits that store something fail, each caller receives an error, and reading, `Memory` data and signals continue to work. Once there is space, commits are stored again.
- **A disk that fails permanently stops the server at the latest when it is restarted,** because a server whose database cannot be opened does not start.

---

## Stopping

**H8.** A server stops when its process is asked to stop, by the service manager, by Ctrl+C or by the program, or because of H7. It **stops** in this order:

1. The Gateway stops admitting clients, and closes every connection with 1001, as G11 specifies. It also cancels the uploads and downloads that are running.
2. The server closes its ports.
3. It cancels `stopping` for every service, and waits until each `RunAsync` has ended, a backup that is being made is complete, and the deletion of old records of the audit log (Audit's E10) has stopped.
4. It closes the store, which finishes the commit that it is storing, writes the records of requests and sign-ins that are waiting (Audit's E4), and refuses every later commit.

If this takes longer than the time limit, the server closes the store without waiting for what is still running, and the process ends. The limit is ASP.NET Core's `HostOptions.ShutdownTimeout`, 30 seconds by default.

### What follows

- **The order is that of starting, reversed.** Services run until the last client has been disconnected, so a handler can use them until the end.
- **Ending the process early loses no stored commit.** A server that is killed at any moment starts again with every commit whose answer was returned (P3). Stopping in order only gives clients their answers, and services the time to finish.
- **Some container runtimes kill a process 10 seconds after asking it to stop.** Closing the connections alone can take that long (G11), so operators either allow more time or accept that some clients do not receive their last answers.

---

## Backups

**H9.** While it runs, the server ensures that the folder of its backups contains a **backup** (P8) made within the last 24 hours. After each new backup, it deletes all but the 7 newest. Both numbers are settings. If a backup fails, the failure is reported to the log, nothing is deleted, and the server tries again after 1 hour.

Before the store upgrades the layout of the database (P2), the server also makes a backup, which has the old layout, whatever the age of the newest one. If it fails, the database is not upgraded, and the server does not start.

The folder has to exist: the server does not create it, and a missing folder is a backup that fails. A backup is named after the time at which it was started, in UTC, such as `nodi-20261221T143000Z.db`. While it is being made, `.partial` is added to its name, and it does not count as a backup. The next backup first deletes any such file that an interrupted one has left behind. The server deletes no file whose name does not have one of these two forms.

A backup also contains the files that its facts name (P8). They are in the folder `files` in the folder of the backups, which all the backups there share. The backup receives its name only when all of its files are on disk. After the server has deleted an old backup, it deletes from `files` those that none of the retained backups names. Every other database in the folder counts as a retained backup here, whatever its name is. If the server cannot read one of these backups, it deletes no files. It reports this to the log, as it does a file that it cannot delete, and tries again after it has deleted the next old backup. It deletes nothing there whose name does not have one of the forms that P9 specifies.

`Backups` has to be set. A server that is backed up in another way sets it to `null`, and its program calls `app.BackupAsync(path)` when it needs a copy. Such a server makes no backup before an upgrade either.

### What follows

- **A server that is started after more than a day makes a backup at once,** and so does a new server. The time of day of later backups follows from the first one, which does not matter, because a backup blocks nothing and takes 0.3 s in the larger world (P8).
- **A backup in the folder is always complete,** because it receives its name only when the copy is on disk.
- **Files take space once on the server and once in the folder of the backups,** however many backups are retained. A backup is copied to another place together with `files`.
- **A backup that an operator renames, so that the server does not delete it, keeps its files.** So does a copy that the program makes in the same folder with `app.BackupAsync`.
- **A backup on the disk of the database is lost with that disk.** The folder therefore belongs on another disk or another machine.
- **A backup disk that is not connected does not stop the server,** unless the layout of the database is to be upgraded. The log reports it every hour, and the server makes the backup once the folder is there. If the server created the folder, the backups could end up on the wrong disk without anyone noticing.
- **Each server needs a folder of its own,** because it counts every file whose name has this form as its own backup.
- **No other program can make a backup while the server runs** except by copying the file, and such a copy contains the token key and possibly removed data (L4, P7).
- **An upgrade can be undone.** A server of the older version refuses a database that a newer one has upgraded (P2), and starts with the backup that was made before the upgrade. What was committed since is lost.
- **Backups contain no key** (P6), and restoring one takes the key file as it was when the backup was made, or one that still contains that key.

---

## The log

**H10.** The server writes what operators need to know to .NET's logging (`ILogger`):

| What | Level |
|---|---|
| Faults of modules (`OnFault`), a service that failed and when it runs again, and requests that failed (the Gateway's `OnFault`) | Error |
| A backup that failed; why the server does not start, or why it stops (H7) | Error |
| That records of requests and sign-ins cannot be written, and how many were dropped (Audit's E4); that old records could not be deleted (E10) | Error |
| Files that could not be written or deleted (P9), also those of old backups (H9) | Error |
| Modules named in `StartWithout` that were not loaded, and why; cells whose secrets were lost (P5, P6); each rule that is broken after startup, with the number of nodes on which it is broken; that the layout of the database is upgraded without a backup | Warning |
| Facts that name a file that is not in the folder (P9) | Warning |
| That the server has started, with the number of its last commit, and that it has stopped; each backup; that records of requests and sign-ins can be written again | Information |

Nodi puts no secret, password or token in these messages. An exception thrown by a module is logged as it is.

### What follows

- **This log is not the audit log.** It is for operators, and it can be lost or turned off. Who did what is in the [audit log](nodi_audit.md).
- **Sign-ins refused because too many are waiting** are not recorded for the audit log (L7). They appear in ASP.NET Core's own request log, as `POST /sign-in` answered with 503, if its level is `Information`.
- **An exception should not contain a secret.** A module author who puts one in an exception's message puts it in the log.

---

## Settings

| `RunSettings` | |
|---|---|
| `Database` | The path of the database (H1). Required. |
| `KeyFile` or `Keys` | The path of the key file, or the keys themselves, newest first (H1). Exactly one of the two is required. |
| `Backups` | The folder, `Every` (24 hours) and `Retained` (7); or `null` (H9). Required. |
| `StartWithout` | The names of modules without which the server may start (H3). Empty by default. |
| `SignIn` | Sign-in's settings. The server fills in `TokenKey` from the store (L4). |
| `Gateway` | The Gateway's settings, such as trusted proxies and limits (G2, G10) |
| `Files` | The limits on uploads for each account, and the time after which an unused file is deleted ([Files](nodi_files.md), B4) |
| `AuditRetention` | How long the audit log retains its records (Audit's E10): 90 days by default, or forever with `null` |
| `Time`, `LogLength` | As in the core's `Server` |

| Method | |
|---|---|
| `builder.AddNodi(settings)` | Returns a `NodiBuilder`, with `Load(module)`, `Handle<THandler>(action)`, `Handle(action, handler)` and `Run<TService>()` |
| `app.MapNodi()` | Maps the Gateway's endpoints (G1) |
| `app.SetUpServerAsync(login, password)`, `app.RecoverAdministratorAsync(login, password)` | Set up the server, and recover an administrator (H2). The password is optional. |
| `app.ForgetLostKeysAsync()` | Opens the store with `forgetLost` (P6) and closes it, and returns the cells whose secrets were cleared. It creates the key file, with a new key, if the file does not exist. |
| `app.EndSessionsAsync()` | Opens the store with `endSessions` (L4) and closes it |
| `app.BackupAsync(path)` | Makes a backup while the server runs (P8) |

`ForgetLostKeysAsync` and `EndSessionsAsync` run while the server is stopped, like the methods of H2. They are methods and not settings, because a setting that is left in place would take effect at every startup: every restart would end all sessions, and a key that is missing by mistake would clear the secrets.

**What ASP.NET Core already does** is configured there, and Nodi adds no settings of its own for it:

- ports and TLS certificates (Kestrel's endpoints);
- the origins from which browsers may call `POST /sign-in` (CORS), and those from which they may upload and download files, with the header `Authorization`;
- a limit on all connections together (Kestrel's `MaxConcurrentConnections` and `MaxConcurrentUpgradedConnections`, both unlimited by default);
- where logs go, and at which level;
- running as a Windows service or under systemd (`UseWindowsService`, `UseSystemd`).

---

## Recipes

**Setting up a server.** As the operating system's account that the server will run as, run the program's set-up command, enter a password or note the generated one, and back up the key file. Then start the server.

**Recovering an administrator.** Stop the server, run the program's command for recovery with the administrator's login, and start the server.

**Restarting a Windows service.** As an administrator, set the recovery actions of the service, and turn them on for stops with errors, for a service named `Nodi`:

```powershell
sc.exe failure Nodi reset= 86400 actions= restart/5000/restart/5000/restart/60000
sc.exe failureflag Nodi 1
```

The second command is the setting "Enable actions for stops with errors" in the properties of the service. The event log of Windows calls error 1 "Incorrect function"; why the server stopped is in its own log (H10).

**Replacing the key.** Add a new key as the first line of the key file, for example one generated with `openssl rand -base64 32`, and restart the server, which reseals everything with it (P6). Then remove the old line, and back up the key file. Retain the old key for as long as there are backups made before the change.

**Restoring a backup.** Stop the server, replace the database with the backup, delete the database's `-wal` and `-shm` files (P8), and start the server. Everyone signs in again.

Before the server starts, also replace the folder of the server's files, which has the name of the database followed by `-files` (P9), with a copy of the backups' folder `files`. Move the old folder elsewhere together with the old database, and do not leave it in place: the startup deletes every file that the restored facts do not name, among them those that were uploaded since the backup.

**Uploading through a reverse proxy.** A proxy can limit the size of a request, and can receive the whole request before it passes it on. An upload that the server would refuse is then received in full first. For nginx, set `client_max_body_size`, which is 1 MiB by default, to at least the largest `MaxSize` of the loaded modules, and `proxy_request_buffering` to `off` for `/files/`.

**After losing the key file.** Restore it from its own backup. If there is none, run `ForgetLostKeysAsync`, recover an administrator, start the server, and enter the other secrets again: device passwords, and the passwords of all other accounts.

**Licensed modules.** The program loads a module only if it is licensed. The data of the others stay in the database, but are not there for anyone (N3), and a delete of an ambit removes them with it. A module that uses the declarations of an unlicensed one does not fit, so the program does not load it either.

```csharp
if (licence.Includes("Cctv"))
    nodi.AddCctv();
```

A limit on a number, such as the number of recorders, is checked by an action ([core](nodi_core_reference.md#recipes)).

---

## Testing the laws

The laws are tested in `Nodi.Hosting.Tests`:

| Test | Checks |
|---|---|
| A server is set up in empty folders, with a key file that exists, with `Keys`, with a database but no key file, and with a key file in the folder of the database or of the backups, or under one of them. | The files are created, or the setup fails and creates nothing, as H1 and H2 specify; no one but the accounts of H1 can read the key file |
| Servers are set up with and without a password, with a login that has capital letters, twice, after an interrupted setup, and with a password that is too short. | The administrator can sign in with the returned password and may do everything; the second setup, and the one with the short password, fail and change nothing (H2) |
| Recovery is run for an administrator, for a disabled one, for one whose password was cleared with a lost key, for an account without the role, for an account of an ambit, and for a login that no account has. | The first three can sign in with the new password, their old sessions have ended, and nothing else has changed; for the others, the method fails and commits nothing (H2) |
| The database, its log, the program's log and the backups are searched for the password. | None of them contains it (H2, H10) |
| Servers start without a database, without a key file, without an administrator, with a module that does not fit, named in `StartWithout` and not, and with a port that is taken, once with a service that ignores its cancellation. A start is cancelled. | Each starts or fails as H3 and H4 specify, without waiting for the service that ignores its cancellation; after a failure, the file can be opened again at once, and no client was admitted |
| Handlers and services record when they are created, run and disposed. | The order is that of H3, H5, H6 and H8 |
| Services throw at once, after a while and again and again, and return, with a clock that the test advances. | They run again after the delays of H6, or not, and nothing else stops |
| The disk stores a commit and reports a failure, with and without `Memory` commits before the next one that stores something. | No later commit is stored, the server stops, `RunAsync` throws, and the next startup has the commit (H7, P3) |
| The disk is full for a while. | Commits fail, and are stored again once there is space; the server does not stop (H7) |
| A server is asked to stop while clients write, handlers run and services commit, including a handler and a service that ignore their cancellation. | Clients receive their answers and 1001; the server stops without waiting for the handler and the service that ignore their cancellation; the file is not in use afterwards, and contains exactly the commits whose callers were told so, or whose outcome they do not know (H8) |
| A server runs for weeks by a clock that the test advances, with backups that fail or are interrupted, and with other files in the folder. | The folder contains what H9 specifies, each backup can be restored, and the other files are untouched |
| Files are uploaded, replaced and removed for weeks by a clock that the test advances, while old backups are deleted, one is renamed, the program makes one itself, and one cannot be read. | The folder `files` contains exactly what the databases in the folder name, or more while one cannot be read. Each backup, restored with a copy of `files`, has every file that its facts name (H9, P8) |
| A server is asked to stop while clients upload and download, including an upload from a client that sends nothing more. | It stops, and nothing remains of the uploads that did not complete (H8) |
| Servers start with a fact whose file is not there, with a file that cannot be deleted, and without the folder of their files. | The first two start and report it, and the third does not start (P9, H10) |
| A page of another origin uploads and downloads, with the program's settings for CORS and without them. | The browser may make the requests only with the settings |
| A server in another process is asked to stop, and has to stop because of H7. | The exit code is 0 only in the first case |
| The same, in an application whose host is a Windows service, except that Windows did not start it. | The service has the exit code 0 in the first case and 1 in the second (H7) |
| Clients write, are refused and sign in, while the store cannot write records for a while and the server then stops. | The audit log contains their records, the program's own `Recorded` functions receive them too, and the server's own log says that records could not be written (Audit's E3 and E4, H8, H10) |
| A server runs for months by a clock that the test advances. | The records older than `AuditRetention` are deleted every hour (Audit's E10) |
| Servers start with a database of an older layout, with backups, without them, and with a folder of backups that is missing. | The first has a backup of the old layout, from which a server starts; the second warns; the third does not start, and leaves the database as it was (H3, H9) |
| Statements are removed from the code of `Nodi.Hosting`, one at a time (mutation testing). | At least one test fails for each, except for statements that guard against conditions that no test here can produce |

Of 108 statements removed from the code of `Nodi.Hosting` or changed, one at a time, all but two made at least one test fail. Both protect the key file against conditions that no test here can produce: a power failure just after the file is created, which is why the file is flushed to disk before anything is sealed with its key; and a Windows that also gives the file the permissions of its folder, as Microsoft's documentation describes, which the Windows used here does not do.

Restarting was checked by hand, on 2026-12-21, in Debian: under systemd with `Restart=on-failure`, and in a Podman container with the restart policy `on-failure`. In both, the server was restarted each time it stopped because of H7, and stopped without being restarted when it was asked to stop. Only its owner could read and write its key file. With a Windows service, the script `Check-WindowsService.ps1` in `Nodi.Hosting.Tests` checks the same, and needs administrator rights. On the same day, under Windows 11, Windows restarted the server after H7 with the setting that the recipe turns on. Without that setting, and after an ordinary stop, the server stayed stopped.

---

## Decisions

These decisions are confirmed (2026-12-21).

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **A document and an assembly of its own,** not a part of the Gateway. | Most of it concerns the store, the keys and the administrator, and the Gateway remains usable without it. | One more assembly. It is the only one that depends on both the store and the Gateway. |
| **The document is called "running a server", and the assembly `Nodi.Hosting`.** | Operators also read the document, and to them "hosting" means web hosting. .NET developers look for exactly this under the name `Hosting`. | Two names for one subject. |
| **Nodi knows nothing of licences.** | The program already decides which modules to load, and actions can count (core). A licence format would tie Nodi to one way of selling. | Each product checks its own licences. |
| **A server without an administrator does not start** (H4). | A server that no one can administer is noticed at once. No first visitor becomes the administrator. | One more step at installation. The kernel does not check it, so a program that uses the kernel directly has to. |
| **Setting up a server and recovering an administrator are two methods** (H2). | A mistyped login fails instead of creating another administrator, and neither method can make an administrator of an existing account. | One more method to build, test and document. |
| **Whoever sets up the server can choose the password.** If they do not, a random one is generated. | An installer can ask for the password. A script that sets up a server without anyone present needs no password in its text. | A password that is chosen can be a weak or a shared one, within the 15 characters that every password has at least (L1). |
| **Only setting up creates a database** (H1). The store itself creates one whenever the file does not exist (P2). | A wrong path or a disk that is not mounted stops the server, rather than starting an empty one. | A program cannot be started without having been set up, also during development. |
| **The key file is outside the folders of the database and the backups** (H1). | Copying either folder does not copy the keys with the secrets that they seal. | Two places to configure and to back up. |
| **The server makes its backups itself:** every 24 hours, 7 retained (H9). | Only the running server can make a backup that contains no token key and no removed data. Backups exist without anyone having to arrange them. | The folder has to be named, or backups turned off explicitly. Longer schedules, such as one backup for each month, are left to other tools that copy the folder. |
| **The server makes a backup before it upgrades the layout of its database** (H9). | An upgrade can be undone. | An upgrade takes longer, by the time that the backup takes. |
| **If that backup fails, the server does not start** (H9). | Otherwise, the upgrade could be the one that cannot be undone, and only the log would say so. | A backup disk that is not connected keeps the server from starting after an upgrade of the program, until the disk is there or `Backups` is `null`. |
| **A module that does not fit stops the server,** unless the program names it (H3). M3 leaves the choice to the program. | A mistake in a module is found when it is deployed. Running without the module can lose its data. | One faulty module keeps the whole server from starting until the program names it. |
| **The server ends its process rather than starting again within it** (H7). | A new process has no remains of the old one, and service managers already restart programs, with their own delays and limits. | Without a service manager that restarts it, the server stays stopped. |
| **As a Windows service, the server reports an error to Windows** (H7), rather than ending its process before .NET can report the stop. | .NET completes its shutdown: the program's own code after `RunAsync` runs, and loggers write their last lines. | The operator has to turn on the recovery actions for stops with errors. If they forget, the server stays stopped. |
| **A failed service is run again,** with a delay of up to 1 minute (H6). By default, .NET stops the program when a background service fails. | A fault of one module stops nothing else, as in the core. | A service that fails every time does so once a minute, and shows only in the log. |
| **ASP.NET Core's container, settings and logging,** with an interface for handlers and one for services (H5, H6, H10). | Programs configure ports, TLS and logs as in any ASP.NET Core application. | `Nodi.Hosting` depends on ASP.NET Core, as the Gateway does already. |

---

## Open questions

1. **Reporting problems to people:** whether failed backups, failing services and modules that were not loaded should also be visible to administrators in a client, as facts on the root, and not only in the log.
2. **Preparing an upgrade:** whether the server should make a backup before it upgrades the layout of its database (P2), or starts with other modules than before. Settled for the layout (2026-12-21): it does (H9). A start with other modules changes only facts, which the daily backup covers, so the question remains open for it.

---

## Not in this document

| What | Where |
|---|---|
| How the records of requests and sign-ins are stored, who reads the audit log, and why records are deleted after 90 days | [Audit](nodi_audit.md) |
| How keys seal secrets, how a backup is made, and what restoring one changes | [Persistence](nodi_persistence.md) |
| Passwords, tokens and sessions | [Sign-in](nodi_sign_in.md) |
| Who may upload and download files, and when they are deleted | [Files](nodi_files.md) |
| Licences, installers, and updating the program | The program |

