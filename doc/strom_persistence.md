# Strom 5: persistence

## What this is

The [core](strom_core_reference.md) keeps the world in memory, and gives each commit that keeps something to an `IStore`, which keeps it on disk before anyone sees it (S3). This document says how Strom's store does that: in one SQLite file for each server, with the record of each commit for the audit log in the same transaction, with secrets sealed, and with copies for backup. It adds to the core and changes nothing in it. Facts are kept as the [values and names](strom_values_and_names.md) document writes them (W11, W12).

It is written for those who build the store and the documents that use it, Hosting and Audit, and for those who run servers: who back them up, restore them, and keep their keys.

Its decisions are confirmed, and the store is built, with the tests of [Testing the laws](#testing-the-laws) in `Strom.Sqlite.Tests`, the token key that [Sign-in](strom_sign_in.md) added (its L4) among them. The measurements come from the store under the kernel, built for release, on an NVMe SSD (Samsung 980) under Windows 11 that other programs used meanwhile; times are medians of several runs. **The example world** is the core's: 1 000 recorders with 20 channels each, 88 000 facts, of which 67 000 are kept. **The larger world** has ten times as many of each.

### How to read it

As in the core: the numbered statements (P1, P2, ...) are the laws, and the text and tables around them define their words. What stands under *What follows* are consequences.

---

## The file

**P1.** A server keeps everything in **one SQLite database**, a file that only it uses: a second server that opens the file does not start. The file holds the facts, the record of each commit, and values of the store's own, and nothing but the store writes it.

**P2.** The file's **layout** has a version. The store creates the file where there is none, brings an older layout up to its own at the start, step by step and each step in one transaction, and refuses a newer one, so that the server does not start. Facts need no such step (F3, W8): only the store's own tables change.

| Table | A row for | Columns |
|---|---|---|
| `Facts` | Each cell that holds a fact | `Node`, the node's id as 16 bytes (W5); `Property`, the name; `Key`, the key, or `''` where there is none, which no key can be; `Json`, or `NULL` for nothing; `Sealed`, a sealed secret (P5). Keyed by `(Node, Property, Key)`, without a rowid. |
| `Commits` | Each commit kept | `Number`; `Time`, as W7 writes a `DateTimeOffset`, in UTC, so that times sort as text; `Account`, or `NULL` for the server itself; `AsServer`; `Action` and `ActionNode`, the action whose handler made it and the node it was invoked on. Keyed by `Number`, with an index on `Time`. |
| `Changes` | Each cell that a kept commit wrote or took out | `Number`, `Node`, `Property` and `Key` as in `Facts`; `Before` and `After`, what the cell held, as JSON (P4). Keyed by `(Number, Node, Property, Key)`, without a rowid, and with an index on `Node`. |
| `Store` | Each value of the store's own | The number of the last commit kept, a check value for each key (P6), and the token key, sealed (Sign-in's L4). Keyed by `Name`. |

The layout's version is in `PRAGMA user_version`. Every connection sets:

- `journal_mode = WAL`, so that a backup and a look at the log read while commits go on;
- `synchronous = FULL`, so that a commit is on disk when it has been kept (S3);
- `secure_delete = ON`, so that what is replaced or taken out does not stay in free pages (P7).

There are no foreign keys: facts name nodes that may not exist (N3), and records outlive what they name. For as long as it runs, the store holds a lock file next to the database, which is how a second server finds that the file is taken.

The store is `SqliteStore`, in an assembly of its own, `Strom.Sqlite`, so that the kernel depends on nothing but .NET:

| `SqliteStore` | |
|---|---|
| `OpenAsync(path, keys, forgetLost, endSessions)` | Takes the file (P1), creates it or brings its layout up (P2), checks the keys (P6), and makes a token key where there is none, or a new one with `endSessions` (Sign-in's L4). The program that starts the server then gives it to `new Server(store)`, with its token key. |
| `LoadAsync`, `SaveAsync` | The core's `IStore` (P3) |
| `Lost` | The facts given as nothing since the store was opened, as their secrets are lost (P5, P6). The program that starts the server reports them. |
| `TokenKey` | The key that signs tokens (Sign-in's L4) |
| `BackupAsync(path)` | A copy (P8), which the program that runs the server makes now and then |
| `DisposeAsync()` | Lets the file go |

### What follows

- **A copy of the file is all of a server's data,** but for what is `Memory`, and for the keys.
- **The store reads facts once,** at the start, as the world is in memory. While the server runs, only a backup and the Audit document's way of reading the log read the file.

---

## Keeping commits

**P3.** `SaveAsync` keeps a commit in **one transaction**: the facts it writes take the place of what their cells held, those it takes out are deleted, its record is added (P4), and its number becomes that of the last commit kept. It returns when the transaction is on disk. A commit whose number is not greater than that of the last one kept is refused. `LoadAsync` gives every fact as it was kept last, opened where it is sealed (P5), and that number.

### What follows

- **A commit costs one write to the disk,** whatever it holds. A commit that sets one port took 2.5 ms in the example world and 3 ms in the larger one, against 0.35 ms in either with `synchronous = NORMAL`. Most of it is waiting for the disk to sync, which depends on what else writes to the disk: batches of such commits took from 0.9 to 4.2 ms a commit. The commit lock is held meanwhile (S3), so a server keeps at most about 400 commits a second, and 330 in the larger world.
- **What keeps nothing costs no disk.** `Memory` writes, signals and actions that write nothing are never given to the store, so drivers that report states every second wait for no disk.
- **A commit that the disk failed to confirm holds up those after it.** If the disk fails while a transaction ends, the store throws, and for everyone the commit has not happened (S3), but it may be on disk all the same. Then the next commit gets the same number and is refused, and so is every one after it, until the server starts again and reads the commit with the rest. If it is not on disk, the next commit is kept as if nothing had happened. So no commit is kept on top of a world that lacks one the disk has.
- **A caller whose commit was not kept gets the store's exception.** The commit has not happened. The Gateway answers as it answers any fault of the server, and the program that runs the server restarts it if commits keep failing (Hosting).
- **The store needs no lock of its own for commits,** as the kernel gives it one at a time, in the order of their numbers. Whatever else writes the file, such as the deletion of old records (Audit), shares its connection, behind a lock of the store's.
- **The last number survives the log.** It is kept apart from the records, so deleting old records never takes numbers back.
- **A start is mostly the kernel's.** The example world started in 0.5 s, of which reading the file took 0.07 s, and the larger world in 6.6 s, of which 0.7 s. The rest is the kernel's own start (M3): building the world from the facts, writing initial values, among them those of `Memory` properties, and checking every rule.

---

## The record of a commit

**P4.** Each commit that is kept **has its record**, in the same transaction. In `Commits` it says who made it, when, and by which action on which node; in `Changes`, for each cell the commit wrote or took out, what the cell held before, as the store is told (the core's [Modules](strom_core_reference.md#modules)), and what it holds after. A cell whose row was sealed, or whose property the commit names in `Secrets`, has `true` in the record where a secret was set, before or after, and never the secret.

### What follows

- **The log shows that a secret was set, changed or cleared,** never its value, as the core decides. The store knows from its own row whether one was set before.
- **A record has no old value where the store was not told one:** of a property that no loaded module declares, such as those that a delete or forgetting a module takes out.
- **A record outlives what it names.** No foreign key ties it to a node or an account, so the log tells of nodes long taken out.
- **The log is the larger part of the file** until old records are deleted (Audit). A fact takes about 50 bytes, and a change in the log about 110: the example world took 3.3 MB, and 10.5 MB with the record of its creation.

---

## Secrets

**P5.** A fact that **holds a secret**, of a property that the commit names in `Secrets`, is kept **sealed**: encrypted with AES-256-GCM under the newest key the server has, and bound to its cell, so that it opens nowhere else. `LoadAsync` gives it open. A sealed fact stays sealed until its cell is written again, whatever modules are loaded meanwhile. A sealed value that does not open, as it was changed or copied to another cell, is given as nothing, and the start reports its cell.

**P6.** The server has one or more **keys** of 256 bits, which the program that starts it gives the store, the newest first. The file holds a check value for each key that has sealed something in it, and the start fails, before any fact is given, if one of these keys is not among the server's. At the start, the store seals again with the newest key what an older one sealed, and drops the older one's check value, after which that key can be removed. A store opened with `forgetLost` instead turns into nothing what a missing key sealed, and drops that key's check value: the secrets are then entered again.

| A sealed value | |
|---|---|
| Key | The first 4 bytes of the key's SHA-256 |
| Nonce | 12 random bytes |
| Sealed | The secret's JSON in UTF-8, encrypted |
| Tag | 16 bytes |
| Bound to | The node's 16 bytes, the property's name and the key |

### What follows

- **A secret is in clear only in memory,** and in what a follower for the server is sent (as values and names says under Facts).
- **A copy of the file holds no secret without the keys,** a backup included. So the keys are kept, and backed up, apart from the file, and as safely.
- **A key is replaced with one restart:** the server starts with the new key and the old one, which seals everything again, and from then on with the new one alone. A backup made before still needs the old one.
- **A secret of a module that is not loaded stays sealed on disk.** It is given open at the start, and the kernel keeps it as a fact that no declaration speaks of (W12).
- **Forgetting what a lost key sealed is no commit,** and has no record: the program that starts the server reports it.
- **The token key is sealed like a secret,** and sealed again with the rest. So every file has a check value, and a server starts only with a key that sealed something in its file, even where the file holds no secret. Where a missing key sealed the token key, `forgetLost` makes a new one, and every session ends (Sign-in's L4).

---

## What is taken out, and backups

**P7.** What a commit **replaces or takes out** is overwritten in the file (`secure_delete`): it does not stay in free pages, where a copy of the file could find it.

**P8.** A **backup** is a copy of the file as it was after one commit, but without the token key (Sign-in's L4). `BackupAsync` makes it with `VACUUM INTO` while commits go on, and returns when the copy is on disk. It has no free pages. A backup is **restored** while the server is stopped: the copy takes the place of the file, and the file's `-wal` and `-shm` files are deleted, as they belong to the file that was there.

### What follows

- **What is taken out stays in older backups and in the log,** until they are deleted: in the records of the commits that wrote it, and in that of the commit that took it out (P4). The write-ahead log may hold older pages until SQLite uses it again after a checkpoint, so a copy of the file made other than by `BackupAsync` may hold them. What the file system or the disk keeps of overwritten blocks is beyond the store.
- **A backup stops nothing.** The 33 MB of the larger world without its records were copied in 0.3 s.
- **Restoring a backup takes back the numbers of commits,** so clients begin anew, as they do after every lost connection (the Gateway's G11), **and the log,** whose records since the backup are gone. It ends every session too, as the store makes a new token key, so no token revoked since the backup is valid again (Sign-in's L4).
- **Deletes and forgetting a module are commits like any other.** What they take out is deleted, and their records name its cells.

---

## Testing the laws

The store is tested against the statements, like the kernel, in `Strom.Sqlite.Tests`:

| Test | Checks |
|---|---|
| A server in another process commits without pause, and is killed at random moments, hundreds of times. | After each start, every commit whose answer came back is there, whole and with its record, none that was refused is, and numbers go on from the last one kept (P3, P4) |
| The disk fails at random points of a transaction: before it ends, while it ends, and after. | A commit that its caller was told had not happened is not there after the start, unless the disk had it, and then no commit after it was kept (P3) |
| Random commits of every shape (values, secrets, nothing, deletes, elements taken out) are kept, and the server starts again. | The world is the one before, but for `Memory` (P3, P5) |
| Commits are made for an account, by the server, by an action that acts as the server, by a delete and by forgetting a module, of values and of secrets, also of a property that has become a secret. | Each record says who made the commit, when, by which action on which node, and what each cell held before and after, with `true` where a secret was set, and no old value where the store was not told one (P4) |
| Random secrets are written, changed and cleared, and the file, its write-ahead log and a backup are searched byte by byte. | No secret is in any of them in clear, the records included (P4, P5) |
| A sealed value is changed in the file, or copied to another cell. | It is given as nothing, and its cell is reported; the others open (P5) |
| A server starts without the module of a secret, commits, and starts again with it. | The secret is given open, stays sealed on disk as it was, and opens again (P5) |
| The server starts with a new key and the old one, then with the new one alone, then with another one. | The first start seals everything again with the new key, the second starts, and the third does not, before any fact is given, nor does one without a key of 256 bits (P6) |
| The server starts with `forgetLost`, without the key that sealed its secrets. | What that key sealed is given as nothing and reported, with no commit and no record, and the next start does not need the key (P6) |
| A key's check value is changed in the file. | The key is as missing: the start fails, and with `forgetLost` what it sealed is nothing, the token key included, and the key has a check value again, as it seals the new token key (P6) |
| A file is created, one of a newer layout is opened, and, once there are older layouts, a file of each. | The new file has the layout, the newer one is refused, and the older ones are brought up, with their facts as they were (P2) |
| A backup is made while commits go on, and restored. | It holds exactly the commits up to one number, each whole, no free pages, and no token key (P8) |
| Nodes are deleted, the write-ahead log is checkpointed, and the file is searched byte by byte. | What was taken out is in no page but those of records (P7) |
| A second server opens the file. | It does not start (P1) |
| The example world and the larger one are kept, and the server starts. | A start and a commit take at most three times what this document states, and a fact and a change in the log within 15 % of the room it states |
| Statements are taken out of the store, one at a time. | At least one test fails for each, but for those that guard against what no test here brings about |

Of 83 statements taken out of the store or changed, one at a time, each made at least one test fail but eight. Three did nothing that anyone could see, and are no longer in the store. Five guard against what no test here brings about: another build of SQLite, whose default may not be `synchronous = FULL`; a power failure just after `BackupAsync` returns, which is why it flushes the copy to the disk; and keys left in memory until the garbage collector frees them. Sign-in's document counts those that it added to the store for the token key.

---

## Decisions

All are confirmed. Those that keep what Strom 4 decided say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **SQLite, one file for each server,** as in Strom 4. | No database server to install, run or update. A transaction is on disk when it ends, readers do not wait for the writer, and a backup is a file. | One writer at a time, which the commit lock makes so anyway. A server on several machines would need another `IStore`, which the core allows. |
| **A row for each cell.** Strom 4 keeps a node's properties as one JSON document. | A commit writes the cells it changes and nothing more, whatever the size of the node, and facts are kept as they are written and sent (W11). | About 50 bytes a fact, and a node is many rows. |
| **`synchronous = FULL`,** as in Strom 4. | What a client was told is kept is on disk (S3). With `NORMAL`, a power failure can take back the last commits, which clients have seen. | 2 to 3 ms more a commit, under the commit lock, which is most of what a commit costs. `NORMAL` is a setting away. |
| **The record of a commit is in two tables,** with an index on time and one on nodes. | The log is searched by time, account and node, as in Strom 4, and a record is as long as its commit. | Each change is written twice, as a fact and in the log, and each index costs every commit a little. |
| **The log is in the same file.** | A commit and its record in one transaction (core). SQLite's transactions over two files are not atomic in WAL mode. | A restored backup takes the log back with it. |
| **A secret is sealed in its cell,** with AES-256-GCM, as in Strom 4. | A copy of the file, a backup included, holds no secret without the keys, and a sealed value moved to another cell does not open. | The keys live outside the file, and are backed up apart. A lost key loses the secrets, which are entered again. |
| **A sealed value that does not open is given as nothing,** and reported. A missing key stops the start, as in Strom 4. | One damaged value stops no server, and a wrong key is found at once, rather than as every secret missing. | A changed value is lost, but for the report. Refusing to start instead would let one damaged value stop the server. |
| **A commit whose number is not greater than that of the last one kept is refused.** | One statement covers every way in which a disk can fail at the end of a transaction: a commit kept against what its caller was told holds up those after it, rather than being built upon as if it were not there. | After such a failure, no commit is kept until the server starts again. |
| **Backups are whole copies, made with `VACUUM INTO`.** | A copy as it was after one commit, made while commits go on, without free pages, so it holds nothing that was taken out before. | Each backup writes the whole file: 33 MB in 0.3 s. SQLite's backup API would copy free pages too, and backups of only what changed need another tool. |

---

## Open questions

1. **Numbers that never go back.** Strom 4 took commit numbers in blocks, and recorded the end of each block before using it, so that numbers never went back over a restart. Strom 5 gives the numbers of commits that kept nothing again after a restart. Settled by the [Gateway](strom_gateway.md) (2026-12-08): this need not change, because a client follows anew after every lost connection (G11), so a commit's number means nothing beyond one connection.
2. **The records of calls,** which the Gateway and Sign-in make: whether they are kept in this file, in a table of their own, and whether they are written in batches, as in Strom 4, so that a crash may lose the last ones. This is for the Audit document.

---

## Not in this document

| What | Where |
|---|---|
| Where the keys are kept. Strom 4 generates its key at installation, and keeps it outside the database, readable only by the server's account. | Hosting |
| When backups are made, and how many are kept | Hosting, and those who run servers |
| What the records of calls hold; reading the log, who may, and how long records are kept | Audit |
| How `Strom.Password` holds a hash, and what tokens are | [Sign-in](strom_sign_in.md) |

---

## Where Strom 4's persistence went

| Strom 4 | Strom 5 |
|---|---|
| `INodeRepository`, `INodeTransaction` | The core's `IStore`: `LoadAsync` and `SaveAsync` (P3) |
| `Nodes`, with a node's properties as one JSON document | `Facts`, a row for each cell |
| `Relations`, the index of references | None: the kernel indexes references in memory |
| `Credentials`: password hashes and credential stamps | `Strom.Password`, which holds a hash, sealed like any secret; there is no stamp (Sign-in) |
| `Audit`, a record for each call | `Commits` and `Changes`, the record of each commit (P4); records of calls are for Audit |
| The `Strom` table: `SchemaVersion`, the blocks of the commit sequence, check values of keys | `PRAGMA user_version` (P2); `Store`: the last commit kept and check values (P6) |
| `foreign_keys`, `journal_mode = WAL`, `synchronous = FULL`, `secure_delete` | The same, without foreign keys |
| Deletes that cascade through foreign keys, and referrers loaded for `OnDelete` | None: the kernel finds what a delete takes out (N4), and the store takes out its cells like those of any commit |
| `[Sensitive]` values as `{ "$secret": "<key id>.<base64>" }` in the properties, AES-256-GCM, bound to the node and the key | Sealed in a column of their own, bound to the node, the property and the key (P5) |
| Several secrets keys, check values, sealing again at the start, clearing what a lost key sealed | The same (P6) |
| Upgrading Strom's schema step by step, and refusing a newer one | The same, for the store's own tables only (P2) |
| Restoring a backup takes back the commit sequence and the credential stamps, and administrators replace the signing key | The numbers and the log go back, clients begin anew, and every session ends, as a backup holds no token key (P8) |
| Hidden records, and purging them | None: a fact that no declaration speaks of is kept as it is (W12), and `ForgetAsync` takes out what a module has left (N6) |
