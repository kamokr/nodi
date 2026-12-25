# Nodi: release history

This document lists the published versions of Nodi's packages, the newest first: what each version adds, changes and fixes, and what to do when upgrading to it. It is written for developers who use the packages, and for those who operate servers.

There are two series of versions:

- **The Nodi packages** (`Nodi.Hosting`, `Nodi`, `Nodi.Sqlite`, `Nodi.Gateway`, `Nodi.Client` and `Nodi.Uuid`) are released together, and always have the same version.
- **`Nodi.GuiConsole`** is released on its own, with a version of its own.

Until 1.0, a minor version can change the public API. The date of a version is the day on which its commit was tagged, for example with `v0.2.0` or `console-v0.3.0`.

## The Nodi packages

### Nodi 0.3.0 (2026-12-25)

From this version on, permissions on roles and accounts are granted for a whole ambit, not for individual roles or accounts ([Core](nodi_core_reference.md#roles-and-accounts), A1).

**Changed**

- A role can no longer list a role, an account, or a node under one of them. The new rule `Nodi.GrantableNodes` refuses such a role, whether an account or the server writes it. A role that lists an ambit still grants its permissions on the roles and accounts in the ambit.

**Upgrading from 0.2.0**

- **Roles that already list a role or an account** still grant their permissions there. The server logs a warning at each start that `Nodi.GrantableNodes` is broken, with the number of these roles, and `engine.Broken()` returns them. Once the role or account is removed from such a role, it cannot be added again. If someone is to manage only some of the accounts in an ambit, create an ambit for these accounts.
- **Code that creates or changes roles,** such as a program that sets up a server, has to be changed if it lists roles or accounts. Otherwise its commit is refused as `Invalid`.
- **The database and clients** need no changes. The layout of the database and the protocol are the same as in 0.2.0.

### Nodi 0.2.0 (2026-12-25)

This version adds files, such as pictures and documents. [Files](nodi_files.md) specifies them.

**Added**

- A property, or an argument of an action, can hold files, as values of the type `FileRef`. The settings `MaxSize` (16 MiB by default) and `Accept` restrict the files that it can hold. With `AuditDownloads`, downloads from a property are recorded in the audit log.
- The Gateway serves uploads and downloads under `/files/`. `MapNodi` maps these endpoints, and `RunSettings.Files` holds the limits on the uploads of each account.
- `NodiConnection` has the methods `UploadAsync` and `DownloadAsync`.
- A handler opens the files that it receives with `OpenFile`, and server code creates files with the method `CreateFileAsync` of a scope.
- The SQLite store writes the bytes of files to a folder next to the database, and a backup contains the files that its facts name. A server with a store of another kind refuses every upload, unless the store implements `IFileStore`.

**Changed**

- `StoredCommit` has a new parameter, `Files`, before `Request`. Code that creates or deconstructs a `StoredCommit`, such as a test of an `IStore` implementation, has to be changed. This is the only breaking change to the public API.

**Fixed**

- If a commit wrote a value to a node and also deleted that node, the value stayed in the database as a fact without a node. The delete now removes it.
- If a commit deleted a node, and also changed an essential reference to that node so that it referred to another one, the node with the reference was deleted too. It now stays.

**Upgrading from 0.1.0 or 0.1.1**

- **The database.** The first start with 0.2.0 upgrades the layout of the database. Earlier versions refuse the upgraded database, and do not start with it. If `Backups` is set, the server makes a backup before the upgrade. An earlier version can start with that backup, but what was committed since is lost. If `Backups` is `null`, stop the server and copy the database before you upgrade.
- **The folder of the files.** It has the name of the database followed by `-files`, such as `cctv.db-files`. Back up, move and restore it together with the database. [Running a server](nodi_running.md#recipes) describes how to restore a backup.
- **Clients.** Upgrade every client to `Nodi.Client` 0.2.0 before the server loads a module that declares a property or an argument that holds files. Earlier versions cannot read the description of such a module, so `ConnectAsync` throws an `InvalidOperationException`. An application that embeds `Nodi.GuiConsole` needs version 0.3.0 of it.
- **Reverse proxies.** A proxy in front of the server can limit the size of uploads. [Running a server](nodi_running.md#recipes) describes the settings for nginx.

### Nodi 0.1.1 (2026-12-22)

This is the first version on nuget.org. The code of the packages is the same as in 0.1.0.

**Changed**

- The packages are published to nuget.org instead of GitHub Packages.
- The packages state their license, the MIT License, and have an icon.

### Nodi 0.1.0 (2026-12-22)

This is the first release. It was published to GitHub Packages only. It contains:

- the kernel, with nodes, properties, permissions, rules, roles and accounts, actions, signals and followers ([Core](nodi_core_reference.md));
- the SQLite store, with encrypted secrets, and backups that are made while the server runs ([Persistence](nodi_persistence.md));
- sign-in with passwords and tokens ([Sign-in](nodi_sign_in.md));
- the Gateway and the client library ([Gateway](nodi_gateway.md)), and the description from which generic clients learn what the modules declare ([Type descriptions](nodi_type_descriptions.md));
- hosting in an ASP.NET Core application ([Running a server](nodi_running.md));
- the audit log ([Audit](nodi_audit.md)).

## Nodi.GuiConsole

### Nodi.GuiConsole 0.4.0 (2026-12-25)

This version requires `Nodi.Client` 0.3.0 or later.

**Added**

- `ConsoleView` shows the permissions of a role as a tree of check boxes, in which each permission is above those that it implies.
- When the user edits or creates a role, the nodes on which the role grants its permissions are a tree of check boxes too. What is under a ticked node is shown as ticked, because the role grants its permissions there as well.
- `TreeFilter` has the new value `Nodes`, which shows every node except roles, accounts and the nodes under them.
- `SignInView` has the new property `Icon`, for the icon of the application, which the view shows above its title.
- `SignInView` has the new property `ServerFor`, with which the application provides the `NodiServer` that the view signs in to. The view calls it before it sends the password, so the application can check the certificate of the server and ask the user about it. For example, it can accept a self-signed certificate that the user trusts. Without `ServerFor`, the operating system validates the certificate, as before.

**Changed**

- The user can no longer enter the name of a permission as text, and can add to a role only nodes that the role reaches. Roles, accounts and the nodes under them cannot be added, because Nodi 0.3.0 refuses them. What a role already lists is still shown, and can be removed.
- The filters `Roles` and `Accounts` also show the nodes under roles and accounts, such as the personal nodes of a module.
- When the user follows a link to a node that the filter hides, or creates such a node, `ConsoleView` sets `Filter` to the value that shows the node. Until now, it set `Filter` to `All`.

**Fixed**

- The console could crash when its filter was changed several times in quick succession.
- In the details of a node and in the form for editing it, names and their values are now aligned.

### Nodi.GuiConsole 0.3.0 (2026-12-25)

This version requires `Nodi.Client` 0.2.0 or later.

**Added**

- `ConsoleView` shows the name and the size of each file that a property holds, and the user can save the file. Windows treats a saved file as one that comes from the Internet.
- The user can choose a file for a property that the account may write, for a node that is being created, or for an argument of an action. The console uploads the file as soon as the user has chosen it.

### Nodi.GuiConsole 0.2.0 (2026-12-22)

This is the first version of the console on nuget.org. It requires `Nodi.Client` 0.1.1 or later.

**Changed**

- `SignInView` asks for the server's host name or IP address and its port, in separate fields, and connects to `https://host:port/`. The port is initially 5001. The user can no longer enter an address that starts with `http://` or that has a path.
- `ConsoleSession.AddressOf` takes the host and the port instead of one address. This is a breaking change: code that calls the method has to be changed.
- The package states its license, the MIT License, and has an icon.

### Nodi.GuiConsole 0.1.0 (2026-12-22)

This is the first release of the console: WinUI 3 views that an application embeds, and that work with any Nodi server. With them, a user signs in, sees the tree of nodes, edits properties, invokes actions, and creates and deletes nodes. It was published to GitHub Packages only, and requires `Nodi.Client` 0.1.0 or later.
