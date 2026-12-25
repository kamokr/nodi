# Nodi: persistence

## What this is

In the [core](nodi_core_reference.md), the whole world is in memory, and each commit that stores something is passed to an `IStore`, which writes it to disk before anyone sees it (S3). This document specifies how Nodi's store does that: in one SQLite file for each server, with each commit's audit record in the same transaction, with secrets sealed, and with copies for backup. It builds on the core. Facts are stored in the form that [values and names](nodi_values_and_names.md) specifies (W11, W12).

It is written for those who build the store and the documents that use it ([Running a server](nodi_running.md) and [Audit](nodi_audit.md)), and for those who operate servers: who back them up, restore them, and manage their keys.

Its decisions are confirmed, and the store is built, including the token key that [Sign-in](nodi_sign_in.md) added (its L4) and the records of requests and sign-ins that [Audit](nodi_audit.md) added (its E3), with the tests listed under [Testing the laws](#testing-the-laws) in `Nodi.Sqlite.Tests`. The measurements were taken with the store under the kernel, built for release, on an NVMe SSD (Samsung 980) under Windows 11, while other programs were also using the disk; times are medians of several runs. **The example world** is the core's: 1 000 recorders with 20 channels each, 88 000 facts, of which 67 000 are stored. **The larger world** has ten times as many of each.

### How to read it

As in the core, the numbered statements (P1, P2, ...) are the laws, and the text and tables around them define the terms that the laws use. The items under *What follows* are consequences of the laws.

---

## The file

**P1.** A server stores everything in **one SQLite database**, a file that only that server uses: a second server that opens the file does not start while the first one runs. A server that starts waits up to 10 seconds for another process to release the file, because the operating system can release the files of a killed server shortly after its process has ended. The file contains the facts, the record of each commit, the records of requests and sign-ins ([Audit](nodi_audit.md), E3), and the store's own values, and only the store writes to it. The bytes of files are not in it: they are in a folder next to it (P9).

**P2.** The file's **layout** has a version. The store creates the file if it does not exist, upgrades an older layout to its own at startup, step by step and each step in one transaction, and refuses a newer layout, so that the server does not start. Facts need no such step (F3, W8): only the store's own tables change. The program can have the store make a backup before it upgrades a file (H9).

| Table | A row for | Columns |
|---|---|---|
| `Facts` | Each cell that holds a fact | `Node`, the node's id as 16 bytes (W5); `Property`, the name; `Key`, the key, or `''` where there is none, which no real key can be; `Json`, or `NULL` where the cell holds nothing; `Sealed`, a sealed secret (P5). `File`, the id of the file that the cell names, as 16 bytes, or `NULL` (P9), with an index. Primary key `(Node, Property, Key)`, without a rowid. |
| `Commits` | Each stored commit | `Number`; `Time`, serialized as W7 specifies for a `DateTimeOffset`, in UTC, so that times sort as text; `Account`, or `NULL` for the server itself; `AsServer`; `Action` and `ActionNode`, the action whose handler made the commit and the node it was invoked on; `Request`, the id of the record of the request that made the commit, or `NULL`. Primary key `Number`, with indexes on `Time`, `Account`, `ActionNode` and `Request`. |
| `Changes` | Each cell that a stored commit wrote or removed | `Number`, `Node`, `Property` and `Key` as in `Facts`; `Before` and `After`, what the cell held before and after, as JSON (P4). Primary key `(Number, Node, Property, Key)`, without a rowid, with an index on `Node`, and two on the changes of `Nodi.Parent`, which show where deleted nodes were (E7). |
| `Records` | Each recorded request and sign-in, and each gap (Audit's E1) | `Id`, a number that grows with each record; `Kind`: `request`, `sign_in` or `gap`; `Time`, as in `Commits`; `Last`, the number of the last stored commit at that time; the members of the record, each in a column (E5); and for a request that made a stored commit, that commit's `Number`. Primary key `Id`, with indexes on `Time`, `Account` and `Number`, and one on the `Time` of those that were refused. |
| `RecordNodes` | Each node that a recorded request writes, invokes an action on, or searches the log for | `Node` and `Record`. Primary key `(Node, Record)`, without a rowid, with an index on `Record`. |
| `Store` | Each of the store's own values | The number of the last stored commit, a check value for each key (P6), and the token key, sealed (Sign-in's L4). Primary key `Name`. |

The layout's version is in `PRAGMA user_version`. Every connection sets:

- `journal_mode = WAL`, so that a backup or a query of the log can read while commits continue;
- `synchronous = FULL`, so that a commit is on disk once it is stored (S3);
- `secure_delete = ON`, so that replaced or removed data do not remain in free pages (P7).

There are no foreign keys: facts can belong to nodes that do not exist (N3), and records outlive what they refer to. While it runs, the store holds a lock file next to the database, which is how a second server detects that the file is in use.

The store is `SqliteStore`, in an assembly of its own, `Nodi.Sqlite`, so that the kernel depends only on .NET:

| `SqliteStore` | |
|---|---|
| `OpenAsync(path, keys, forgetLost, endSessions, beforeUpgrade)` | Locks the file (P1), creates it or upgrades its layout (P2), checks the keys (P6), and generates a token key if there is none, or a new one with `endSessions` (Sign-in's L4). Before it upgrades the layout of a file, it calls `beforeUpgrade`, which can make a backup. If that fails, the file is not upgraded, and opening it fails. The program that starts the server then passes the store to `new Server(store)`, with its token key. |
| `LoadAsync`, `SaveAsync` | The core's `IStore` (P3) |
| `Add`, `Read` | The core's `IAuditLog`: accepts the records of requests and sign-ins, and reads the audit log ([Audit](nodi_audit.md), E3, E4 and E9) |
| `DeleteRecordsAsync(before)` | Deletes the records of commits, requests and sign-ins that were made before a time, in small transactions (E10); the program that runs the server calls it periodically |
| `RecordsWaiting`, `RecordsDropped` | Report that records of requests and sign-ins could not be written, that they could be again, and how many were dropped (E4), for the server's own log |
| `Lost` | The facts returned as holding nothing since the store was opened, because their secrets are lost (P5, P6). The program that starts the server reports them. |
| `TokenKey` | The key that signs tokens (Sign-in's L4) |
| `BackupAsync(path)` | Makes a copy (P8); the program that runs the server calls it periodically |
| `DeleteFilesOfOldBackups(folder, backups, notDeleted)` | Deletes from the folder `files`, which the backups in a folder share (P8), the files that none of the given backups names. If one of these backups cannot be read, it deletes nothing. The program that runs the server calls it after it has deleted a backup (H9). |
| `CreateAsync`, `Open`, `Delete` | The core's `IFileStore`: writes a file, opens it for reading, and deletes an unused one (P9) |
| `MissingFiles` | The facts that name a file that was not in the folder when the store was opened (P9). The program that starts the server reports them. |
| `FileNotDeleted` | Reports that a file could not be deleted, and why (P9), for the server's own log |
| `DisposeAsync()` | Finishes the commit that is being stored, writes the records that are waiting, gives up the files that are being created and the backup that is being made, and releases the database. Later commits are refused with `ObjectDisposedException`, and later records are dropped. |

### What follows

- **A copy of the file contains all of a server's data,** except `Memory` data and the keys. It does not contain the bytes of files either.
- **The store reads the facts once,** at startup, because the world is in memory. While the server runs, only backups and readers of the audit log (E9) read the file, each on a connection of its own.

---

## Storing commits

**P3.** `SaveAsync` stores a commit in **one transaction**: the facts it writes replace what their cells held, the cells it removes are deleted, its record is added (P4), and its number becomes the number of the last stored commit. It returns when the transaction is on disk. A commit whose number is not greater than that of the last stored commit is refused. So is every commit, with `RestartNeededException`, once the last commit in the file is one that the store did not confirm, because the disk stored it but reported a failure. The records of requests and sign-ins are not commits, and are still written then (Audit's E4). When the store is closed, it finishes the commit that it is storing, writes the records that are waiting, and refuses every later commit. `LoadAsync` returns every fact as it was last stored, unsealed where it is sealed (P5), together with that number.

### What follows

- **A commit costs one disk write,** whatever it contains. A commit that sets one port took 2.5 ms in the example world and 3 ms in the larger one, compared with 0.35 ms in either with `synchronous = NORMAL`. Most of that time is spent waiting for the disk to sync, which depends on what else is writing to the disk: batches of such commits took from 0.9 to 4.2 ms per commit. The commit lock is held meanwhile (S3), so a server stores at most about 400 commits a second, and 330 in the larger world.
- **What stores nothing costs no disk access.** `Memory` writes, signals and actions that write nothing are never passed to the store, so a service that reports states every second never waits for the disk.
- **A commit that the disk failed to confirm blocks the commits after it.** If the disk fails while a transaction is ending, the store throws, and for everyone the commit has not happened (S3), but it may be on disk all the same. In that case every commit after it is refused, until the server restarts and reads that commit with the rest. The numbers alone would not ensure this: a commit that stores nothing has a number too, so the next commit that stores something can have a greater number than the one that failed. If the commit is not on disk, the next commit is stored as if nothing had happened. No commit is therefore stored on top of a world that lacks a commit the disk has.
- **A caller whose commit was not stored receives the store's exception.** The commit has not happened. The Gateway answers as it answers any server fault. After a `RestartNeededException`, the server stops, so that it can be restarted ([Running a server](nodi_running.md), H7).
- **The store does not order commits itself,** because the kernel passes it one commit at a time, in the order of their numbers. A lock of the store's own protects its connection from whatever else uses it: writing the records of requests and sign-ins, deleting old records (Audit's E3 and E10), and closing the store.
- **The last commit number survives the log.** It is stored separately from the records, so deleting old records never makes numbers go back.
- **Startup time is mostly the kernel's.** The example world started in 0.5 s, of which reading the file took 0.07 s, and the larger world in 6.6 s, of which reading took 0.7 s. The rest is the kernel's own startup (M3): building the world from the facts, writing initial values, including those of `Memory` properties, and checking every rule.

---

## The record of a commit

**P4.** Each stored commit **has a record**, written in the same transaction. In `Commits`, the record says who made the commit, when, and by which action on which node; in `Changes`, for each cell that the commit wrote or removed, it says what the cell held before, as the store is told (the core's [Modules](nodi_core_reference.md#modules)), and what it holds after. For a cell whose row was sealed, or whose property the commit names in `Secrets`, the record has `true` where a secret was set, before or after, and never the secret.

### What follows

- **The log shows that a secret was set, changed or cleared,** never its value, as the core decides. The store knows from its own row whether a secret was set before.
- **A record has no old value where the store was not told one:** for a property that no loaded module declares, such as the cells that a delete or forgetting a module removes.
- **A record outlives what it refers to.** No foreign key ties it to a node or an account, so the log describes nodes that were removed long ago.
- **The log takes up most of the file** until old records are deleted (Audit's E10). A fact takes about 50 bytes, and a change in the log about 130: the example world took 3.5 MB, or 12.5 MB including the record of its creation.

---

## Secrets

**P5.** A fact that **holds a secret**, of a property that the commit names in `Secrets`, is stored **sealed**: encrypted with AES-256-GCM under the server's newest key, and bound to its cell, so that it can be unsealed nowhere else. `LoadAsync` returns it unsealed. A sealed fact stays sealed until its cell is written again, whatever modules are loaded in the meantime. A sealed value that cannot be unsealed, because it was changed or copied to another cell, is returned as holding nothing, and startup reports its cell.

**P6.** The server has one or more 256-bit **keys**, which the program that starts it passes to the store, newest first. The file contains a check value for each key that has sealed something in it, and startup fails, before any fact is returned, if one of these keys is not among the server's keys. At startup, the store reseals with the newest key whatever an older key sealed, and drops the older key's check value, after which that key can be removed. A store opened with `forgetLost` instead clears whatever a missing key sealed, and drops that key's check value: the secrets are then entered again.

| A sealed value | |
|---|---|
| Key | The first 4 bytes of the key's SHA-256 hash |
| Nonce | 12 random bytes |
| Sealed | The secret's JSON text in UTF-8, encrypted |
| Tag | 16 bytes |
| Bound to | The node's 16 bytes, the property's name and the key |

### What follows

- **A secret is in clear text only in memory,** and in the messages of a follower for the server (as values and names says under Facts).
- **A copy of the file, including a backup, reveals no secret without the keys.** The keys are therefore stored, and backed up, separately from the file, and just as securely.
- **A key is replaced in one restart:** the server starts with both the new key and the old one, which reseals everything, and from then on starts with the new key alone. A backup made before the change still needs the old key.
- **A secret of a module that is not loaded stays sealed on disk.** It is returned unsealed at startup, and the kernel holds it as a fact that no declaration mentions (W12).
- **Clearing what a lost key sealed is not a commit,** and has no record: the program that starts the server reports it.
- **The token key is sealed like a secret,** and resealed with the rest. Every file therefore has a check value, and a server starts only with a key that sealed something in its file, even if the file contains no secret. If a missing key sealed the token key, `forgetLost` generates a new token key, and every session ends (Sign-in's L4).

---

## Backups and removed data

**P7.** What a commit **replaces or removes** is overwritten in the file (`secure_delete`): it does not remain in free pages, where a copy of the file could reveal it.

**P8.** A **backup** is a copy of the file as it was after one commit, but without the token key (Sign-in's L4). `BackupAsync` makes it with `VACUUM INTO` while commits continue, and returns when the copy is on disk. A backup has no free pages. A backup is **restored** while the server is stopped: the copy replaces the file, and the file's `-wal` and `-shm` files are deleted, because they belong to the file that was replaced.

A backup also contains the **files** that its facts name (P9). `BackupAsync` copies them into the folder `files` next to the copy of the database, except for those that are already there, and returns when all of them are on disk. A file that is not in the folder of the server's files is left out. When a backup is restored, a copy of that folder replaces the folder of the server's files (P9).

### What follows

- **Removed data remain in older backups and in the log** until those are deleted: in the records of the commits that wrote the data, and in the record of the commit that removed them (P4). The write-ahead log can contain older pages until SQLite reuses it after a checkpoint, so a copy of the file made by any means other than `BackupAsync` can contain them. What the file system or the disk retains of overwritten blocks is beyond the store's control.
- **A backup blocks nothing.** The 33 MB of the larger world, without its records, were copied in 0.3 s.
- **Restoring a backup rolls back the commit numbers,** so clients start anew, as they do after every lost connection (the Gateway's G11), **and the log,** whose records since the backup are lost. It also ends every session, because the store generates a new token key, so no token invalidated since the backup becomes valid again (Sign-in's L4).
- **Deletes and forgetting a module are commits like any other.** What they remove is deleted from the file, and their records list its cells.
- **Backups in the same folder share their files.** A file never changes, so it is copied once, for the first backup that names it.
- **Restoring can copy more files than the backup names,** because other backups share the folder. The startup deletes those that no fact names (P9).

---

## Files

[Files](nodi_files.md) specifies what a file is, and when it is deleted (B7, B8). This section specifies how the store holds the bytes.

**P9.** The bytes of files are in a **folder next to the database**, which has the name of the database followed by `-files`, such as `vms.db-files`, and to which only the store writes. The name of each file is its id as 32 hexadecimal digits in lower case (W5), in a subfolder whose name is the first two of them. The store writes a file with `.partial` added to its name, flushes it to disk, and then gives it its own name.

The store deletes a file when no row of `Facts` has its id in `File` any more, once the transaction that removed the last one is on disk. It deletes nothing while a backup is being made (P8). After it has failed to store a commit, it deletes nothing until it has stored a later one or the server has restarted, because the commit may be on disk all the same (P3). If a file cannot be deleted, the store reports it, and tries again when it deletes the next one and when it is opened. Such a file does not prevent the store from opening, and is then reported only if the next attempt also fails.

When the store is opened, it deletes every file in the folder that no row names, and reports the facts whose file is not there. If a row names a file that still has `.partial` added to its name, the store gives it its own name. If the folder does not exist, the store creates it, unless a fact names a file: then opening the store fails. Opening it also fails if the database is new and the folder already holds files. It never deletes a file whose name does not have one of the two forms above.

### What follows

- **The name of a file on disk is not the 22 characters of its id,** because the file systems of Windows and macOS usually do not distinguish upper and lower case.
- **The column `File` stays as it is until its cell is written again,** whatever modules are loaded in the meantime, like a sealed secret (P5). The store therefore does not delete the files of a module that is not loaded.
- **A file that is not there loses nothing else.** Its `FileRef` remains, a download fails, and once the file is copied back into the folder, it can be downloaded again.
- **A folder that is not there stops the server,** for example because it is on a disk that is not mounted.
- **A power failure can undo the renaming of a file, but not lose the file.** Its bytes were on disk before it was renamed, and a row names it only after that, so a file that a row names is complete, whichever of the two names it has.
- **A new database does not delete the files of another one.** If a server is started without its database by mistake, it does not start, and the files remain until the database is restored or the folder is moved.
- **A file system that lacks space refuses an upload, not a commit** that names a file, because the bytes are on disk before the commit is made (B7).

---

## Testing the laws

The store is tested against the laws, like the kernel, in `Nodi.Sqlite.Tests`:

| Test | Checks |
|---|---|
| A server in another process commits continuously, and is killed at random moments, hundreds of times. | After each startup, every commit whose answer was returned is present, complete and with its record, no refused commit is present, and numbers continue from the last stored commit (P3, P4) |
| The disk fails at random points of a transaction: before it ends, while it is ending, and after. | A commit that its caller was told had not happened is absent after startup, unless the disk had it, in which case no commit after it was stored, even if commits that store nothing were made in between (P3) |
| The store is closed while a commit is being stored, and commits are made after that. | The commit that was being stored is complete, the later ones are refused, and the file contains exactly the commits whose callers were told so (P3) |
| Commits are passed to the store with the number of the last stored commit, and with smaller ones. | They are refused, and the next one with a greater number is stored (P3) |
| Random commits of every shape (values, secrets, nothing, deletes, removed elements) are stored, and the server restarts. | The world is the same as before, except for `Memory` data (P3, P5) |
| Commits are made for an account, by the server, by an action that acts as the server, by a delete and by forgetting a module, of values and of secrets, including a property that has become a secret. | Each record says who made the commit, when, by which action on which node, and what each cell held before and after, with `true` where a secret was set, and no old value where the store was not told one (P4) |
| Random secrets are written, changed and cleared, and the file, its write-ahead log and a backup are searched byte by byte. | None of them contains a secret in clear text, including the records (P4, P5) |
| A sealed value is changed in the file, or copied to another cell. | It is returned as holding nothing, and its cell is reported; the other values are unsealed (P5) |
| A server starts without the module of a secret, commits, and starts again with it. | The secret is returned unsealed, stays sealed on disk as it was, and is unsealed again (P5) |
| The server starts with a new key and the old one, then with the new key alone, then with a different key. | The first startup reseals everything with the new key, the second succeeds, and the third fails before any fact is returned, as does a startup without a 256-bit key (P6) |
| The server starts with `forgetLost`, without the key that sealed its secrets. | What that key sealed is returned as holding nothing and reported, with no commit and no record, and the next startup does not need the key (P6) |
| A key's check value is changed in the file. | The key counts as missing: startup fails, and with `forgetLost` what it sealed is cleared, including the token key, and the key gets a check value again, because it seals the new token key (P6) |
| A file is created, a file with a newer layout is opened, and a file of each older layout, with and without a backup before the upgrade, and with a backup that fails. | The new file has the current layout, the newer one is refused, and the older ones are upgraded, with their facts and records unchanged. The backup has the old layout, and without it, if it was asked for, the file is not upgraded (P2) |
| A backup is made while commits continue, and restored. | It contains exactly the commits up to one number, each complete, no free pages, and no token key (P8) |
| Nodes are deleted, the write-ahead log is checkpointed, and the file is searched byte by byte. | Removed data are in no page other than those of records (P7) |
| A second server opens the file. | It does not start, and fails after 10 seconds (P1) |
| A server starts while another process still has the lock file open or the `-shm` file mapped, and releases it within 10 seconds. | It starts, with every stored commit (P1, P3) |
| Files are created, named, shared and removed while the disk fails, a backup is made or the store is closed, and the folder is changed while the server is stopped. | The tests of P8 and P9 that [Files](nodi_files.md#testing-the-laws) lists. In addition: no file whose name has another form is deleted, a file that is not there is reported, one that lost its new name receives it, one that cannot be deleted is deleted later, and a store that is closed leaves no part of a file behind (P9) |
| The example world and the larger one are stored, and the server starts. | Startup and a commit take at most three times what this document states, and a fact and a change in the log take up space within 15 % of what it states. The times are checked only on a disk comparable to the one measured. |
| Statements are removed from the store's code, one at a time (mutation testing). | At least one test fails for each, except for statements that guard against conditions that no test here can produce |

Of 83 statements removed from the store's code or changed, one at a time, all but eight made at least one test fail. Three had no observable effect, and have been removed from the store. Five guard against conditions that no test here can produce: another build of SQLite, whose default may not be `synchronous = FULL`; a power failure just after `BackupAsync` returns, which is why it flushes the copy to disk; and keys left in memory until the garbage collector frees them. Sign-in's document counts the statements that it added to the store for the token key. The statements added on 2026-12-21, for refusing commits until a restart and for closing the store (P3), were checked in the same way, and at least one test fails for each.

The code that holds files was checked in the same way (2026-12-24): of 80 changes, all but five made at least one test fail. Four of those statements had no observable effect, and have been removed from the store. The fifth flushes a file to disk before the file gets its own name, which guards against a power failure.

---

## Decisions

All of these decisions are confirmed.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **SQLite, one file for each server.** | No database server to install, run or update. A transaction is on disk when it ends, readers do not wait for the writer, and a backup is a file. | One writer at a time, which the commit lock enforces anyway. A server on several machines would need another `IStore`, which the core allows. |
| **A server that starts waits up to 10 seconds for the file.** | A server that is restarted immediately after a crash starts, rather than failing because of files that the operating system has not yet released. | A second server started by mistake fails after 10 seconds instead of at once. Changing the time takes only a constant. |
| **A row for each cell.** | A commit writes the cells it changes and nothing more, whatever the size of the node, and facts are stored in the same form in which they are sent (W11). | About 50 bytes per fact, and a node takes many rows. |
| **`synchronous = FULL`.** | What a client was told is stored is on disk (S3). With `NORMAL`, a power failure can roll back the last commits, which clients have already seen. | 2 to 3 ms more per commit, under the commit lock, which is most of what a commit costs. Switching to `NORMAL` would take only a setting. |
| **The record of a commit is in two tables,** with an index on time and one on nodes. | The log is searched by time, account and node, and a record is as long as its commit. | Each change is written twice, as a fact and in the log, and each index adds a little to the cost of every commit. |
| **The log is in the same file.** | A commit and its record are written in one transaction (core). SQLite's transactions across two files are not atomic in WAL mode. | Restoring a backup also rolls back the log. |
| **A secret is sealed in its cell,** with AES-256-GCM. | A copy of the file, including a backup, reveals no secret without the keys, and a sealed value moved to another cell cannot be unsealed. | The keys are outside the file, and are backed up separately. A lost key loses the secrets, which are then entered again. |
| **A sealed value that cannot be unsealed is returned as holding nothing,** and reported. A missing key stops startup. | One damaged value does not stop a server, and a wrong key is detected at once, rather than showing up as every secret missing. | A changed value is lost, except for the report. Refusing to start instead would let one damaged value stop the server. |
| **A commit that was stored although its caller was told otherwise blocks the commits after it** (P3; changed and confirmed again on 2026-12-21). Until then, the store compared only the numbers of commits, and a commit that stores nothing could use up the number of the one that failed. | One law covers every way in which a disk can fail at the end of a transaction. No commit is built upon a world that lacks one that the disk has. | After such a failure, no commit is stored until the server restarts. |
| **Backups are whole copies, made with `VACUUM INTO`.** | A copy as of one commit, made while commits continue, without free pages, so it contains nothing that was removed before. | Each backup writes the whole file: 33 MB in 0.3 s. SQLite's backup API would also copy free pages, and incremental backups need another tool. |

---

## Open questions

1. **Numbers that never go back.** After a restart, the server reuses the numbers of commits that stored nothing, so a number can go back across a restart. Settled by the [Gateway](nodi_gateway.md) (2026-12-08): this does not need to change, because a client follows anew after every lost connection (G11), so a commit's number has no meaning beyond one connection.
2. **The records of calls,** which the Gateway and Sign-in make: whether they are stored in this file, in a table of their own, and whether they are written in batches, so that a crash can lose the last ones. Settled by [Audit](nodi_audit.md) (2026-12-21): they are stored in this file, in a table of their own, and written in batches (E3).

---

## Not in this document

| What | Where |
|---|---|
| Where the keys are stored. | [Running a server](nodi_running.md) |
| When backups are made, and how many are retained | [Running a server](nodi_running.md), and those who operate servers |
| What a file is, who may upload and download it, and when it is deleted | [Files](nodi_files.md) (written, built in the kernel and the store) |
| What the records of requests and sign-ins contain | [Gateway](nodi_gateway.md) (G12) and [Sign-in](nodi_sign_in.md) (L7) |
| Reading the log, and who may read it; how long records are retained | [Audit](nodi_audit.md) |
| How `Nodi.Password` holds a hash, and what tokens are | [Sign-in](nodi_sign_in.md) |

