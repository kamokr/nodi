# Strom 5: audit

## What this is

The **audit log** shows who did what on a server, when, and from where: every change, every request that was refused, and every sign-in. Other documents specify what is recorded: [Persistence](strom_persistence.md) the record of each stored commit (P4), the [Gateway](strom_gateway.md) the records of requests (G12), and [Sign-in](strom_sign_in.md) the records of sign-ins (L7). This document specifies the rest: which invocations are not recorded, where the records of requests and sign-ins are stored, who reads the log and how, and how long records are retained.

It is written for those who build the kernel, the store, the Gateway and `Strom.Hosting`; for authors of modules, who decide which actions are not recorded; for authors of clients that show the log; and for those who operate servers, who decide how long records are retained.

Its decisions are confirmed (2026-12-21), and it is built, with the tests listed under [Testing the laws](#testing-the-laws): in the kernel, `Strom.Sqlite`, `Strom.Gateway`, `Strom.Client` and `Strom.Hosting`. It changed the [core](strom_core_reference.md), where the permission `Strom.Audit` reads everything on its nodes (V3); [Persistence](strom_persistence.md), where the file has a new layout (P2); the [Gateway](strom_gateway.md), which has the operation `log`; and [Running a server](strom_running.md), where the server deletes old records and makes a backup before an upgrade (H9). The times and sizes were measured with the store under the kernel, built for release, on the disk that Persistence was measured on, in a log of 2 million commits of one change each and 2 million requests that stored nothing.

### How to read it

As in the core, the numbered statements (E1, E2, ...) are the laws, and the text and tables around them define their terms. The names of fields and members in tables and examples are part of the Gateway's protocol. The items under *What follows* are consequences of the laws.

In this document, **the log** is the audit log. The log that operators read (H10) is called the server's own log. A **record** is what is stored, and an **entry** is what a reader of the log receives.

---

## What is recorded

**E1.** The log consists of the records of stored commits (P4), of requests (G12), of sign-ins (L7) and of gaps (E4). It is not part of the world: no node, view or follower contains it.

**E2.** An action can be declared with **`Audit = false`**. The Gateway makes no record of its invocations, whether they succeed or are refused. A commit that its handler stores has its record like every other commit (P4). The invocations of all other actions are recorded, including those that change nothing in Strom.

```csharp
public static readonly NodeAction Move = new("Cctv.Move", LiveView)              // a joystick sends many each second
    { Arguments = [Pan, Tilt, Zoom], Audit = false };
public static readonly NodeAction Export = new("Cctv.Export", ExportVideo)       // recorded, although it writes nothing
    { Arguments = [From, To], Results = [Download] };
```

### What follows

- **An action is recorded unless its module says otherwise,** so an action whose author did not think about the log is recorded.
- **An invocation that writes nothing appears in the log through its request alone:** who invoked which action on which node, with which arguments, when, from where, and whether it was refused. For an export of video, this shows the channel and the period.
- **What the handler returned is not recorded.** What the log has to show about an invocation is therefore an argument, or a fact that the handler writes.
- **A request is recorded when it ends.** If the server is killed while a handler runs, the log lacks that invocation. An action that takes long, such as a large export, can store a node for the job and return, and a service then does the work: the commit that creates the node is in the log before the work starts.
- **An action with `Audit = false` that stores something** appears in the log as a commit without its request, and so without the address and the arguments.
- **What the server does itself is recorded only if it stores something** (P4), such as what a service writes. An entry for such a commit names no account.

---

## Storing the records of requests and sign-ins

**E3.** The records of requests and sign-ins are stored **in the store's file** (P1), in a table of their own. The store writes them in batches: every second, it writes the records made since the last batch, in transactions of at most 100 records. Nothing waits for them: neither the answer to a request nor the answer to a sign-in.

**E4.** While the store cannot write these records, the server continues, and the records wait in memory. The store tries again every second, and never stores a record twice. If more than 64 MiB of records are waiting, new ones are dropped. As soon as the store can write again, it adds a record of the **gap**: how many records were dropped, and the times of the first and the last of them. The store also writes these records while it refuses commits until a restart (P3), because they do not depend on the world. When the store is closed, it writes the records that are waiting, and drops those that arrive later.

`Strom.Hosting` passes the records from the Gateway and from sign-in to the store. If the program has set `Recorded` in the settings of either, that function receives each record too.

### What follows

- **A crash can lose the records of the last second,** and of the requests that are running. It loses no record of a stored commit, because that is in the commit's own transaction (P4). Such a commit then appears in the log without its request.
- **Refused requests hardly slow down commits.** A commit waits for at most one transaction of 100 records, which took 5 ms (the median; the slowest of 40 took 44 ms). Writing each record as it is made would take 2 ms for each, under the store's lock.
- **A full disk does not stop the server** (H7). What can be lost while the disk is full is refused requests, sign-ins and invocations that store nothing, because no commit is stored then.
- **If the server is killed before the store can write again,** the records that were waiting are lost, and the log does not show the gap. The server's own log shows that records could not be written (H10).
- **A server that stops writes its last records** just before the store closes (H8), also when it stops because of H7 or has reached its time limit.
- **The records take space in the file and in every backup.** A record of a short invocation takes about 350 bytes. If moves of a camera were recorded, one operator who steers for an hour a day, with 10 moves a second, would add 1.1 GB in 90 days, which is why E2 exists. A backup of 848 MB takes 10 s, during which commits continue (P8).

---

## Entries

**E5.** A reader of the log receives **entries**. Each stored commit is one entry, together with the record of the request that made it. Each request that stored no commit is an entry, and so are each sign-in and each gap.

To make this possible, the Gateway gives each record a random id, and the kernel passes the id to the store together with the commit that the request makes.

An entry is a JSON object. A member that does not apply to the entry is left out, and so is one that the reader may not read (E6):

| Member | Of | Holds |
|---|---|---|
| `kind` | Every entry | `commit`, `request`, `sign_in` or `gap` |
| `time` | Every entry | When the commit was made, the request ended, the sign-in was attempted, or the first record of the gap was made |
| `account` | A commit, a request, a sign-in | The id of the account that it was made for. `null`: the server itself, or a login that no account has. |
| `sequence` | A commit | Its number. No other stored commit has the same one. |
| `as_server` | A commit | Whether it was made as the server (P4) |
| `action`, `node` | A commit made by the handler of an action | The action, and the node it was invoked on (P4) |
| `changes` | A commit | For each cell that it changed, an array: the node, the property, the key or `null`, what the cell held before, and what it held after |
| `arrived` | A commit made by a request, a request | When the request arrived |
| `address` | A commit made by a request, a request, a sign-in | The client's IP address (G2) |
| `request`, `size` | A commit made by a request, a request | The request as its record holds it (G12), and its size in bytes as it arrived |
| `refused` | A refused request | An object with the `why` and `name` of the refusal |
| `login` | A sign-in with a login that an account has | The login |
| `outcome` | A sign-in | How the attempt ended (L7): `signed_in`, `no_such_login`, `no_password`, `disabled`, `wrong_password` or `throttled` |
| `count` | A throttled sign-in | The count that throttled it (L5): `login_and_address`, `address` or `login` |
| `until`, `lost` | A gap | When the last dropped record was made, and how many were dropped |
| `more` | Every entry | `true` if the entry holds more than the reader may read (E6) |

A commit has the members of its request only if the record of that request is in the log. A secret is `true`, wherever one was set (P4, G12). `account` is always there where it applies, also where it is `null`.

```json
{"kind": "commit", "time": "2026-12-21T09:14:03.118+00:00", "account": "Efukg2CwkMQxCmpCFebUKo",
 "sequence": 1048577, "as_server": false,
 "changes": [["9uWm4pJLbwV2FUbnYtaFPv", "Cctv.Host", null, "10.0.0.8", "10.0.0.9"],
             ["9uWm4pJLbwV2FUbnYtaFPv", "Cctv.Password", null, true, true]],
 "arrived": "2026-12-21T09:14:03.112+00:00", "address": "10.1.4.22",
 "request": {"id": 17, "op": "write", "writes": […]}, "size": 312, "more": false}

{"kind": "request", "time": "2026-12-21T09:20:43.271+00:00", "account": "Efukg2CwkMQxCmpCFebUKo",
 "arrived": "2026-12-21T09:20:41.506+00:00", "address": "10.1.4.22",
 "request": {"id": 18, "op": "invoke", "node": "391QTqBZuD17UcRvG7Gb6m", "action": "Cctv.Export",
             "arguments": {"Cctv.From": "2026-12-20T22:00:00+01:00", "Cctv.To": "2026-12-20T22:15:00+01:00"}},
 "size": 182, "more": false}

{"kind": "sign_in", "time": "2026-12-21T09:31:10.020+00:00", "account": "Efukg2CwkMQxCmpCFebUKo", "address": "203.0.113.7",
 "login": "tom", "outcome": "wrong_password", "more": false}
```

### What follows

- **A change appears once,** although the log has two records of it, that of the commit and that of its request.
- **A request is not matched to a commit by the commit's number.** The answer to a request that changes nothing names the last commit, which someone else may have made (G7), and after a restart the server reuses the numbers of commits that stored nothing (Persistence's open question 1).
- **A commit is in the log at once, and its request up to a second later** (E3). Until then, the commit appears without its request.
- **A request appears in the log once it has ended,** with the time at which it ended. An invocation that ran for ten minutes is therefore among the newest entries when it appears, and `arrived` shows when it began.

---

## Who reads the log

The permission **`Strom.Audit`** is one of Strom's own, and roles grant it on nodes like any other. An account that holds it on a node sees the node, and reads every property of it, as if it held each property's `Read` permission. Of a secret, it reads only whether it is set, and it does not read a property whose `Read` is `Permission.Nobody`. `Strom.Audit` does nothing else: it writes nothing, invokes no action, and receives no signal.

**E6.** An account reads the log **about the nodes on which it holds `Strom.Audit`** when it reads. An entry **concerns** these nodes:

| Entry | Concerns |
|---|---|
| A commit | The account that it was made for, the nodes that it changed, the node of its action, and what its request concerns |
| A request | The account that made it, and the nodes that it writes, invokes an action on, or searches the log for |
| A sign-in | The account |
| A gap, and a sign-in with a login that no account has | The root |

An entry that concerns none of the account's nodes is not there for the account. Otherwise, the account reads the entry. Of the changes, writes, invocations and searches in it, it reads only those that belong to its own nodes, and `more` says whether others were left out. A write to a node that the same request creates belongs to the parent of that node.

**E7.** A node that is no longer there is judged by **where it was:** an account holds on it what it holds on the nearest node above it that is still there. If its id has been used again since, the entry still concerns the node that had the id at the time. If the log does not say where a node was, the node counts as one directly under the root. This is so for a node that never existed, and for a node of a `Memory` type, unless a node that was stored had the same id before.

**E8.** An entry holds the value of a property only if a loaded module declares the property now, and no type has it with `Permission.Nobody` as its `Read`. Otherwise, a change consists only of the node, the property and the key, and a value in a request is `true`. The type and the parent of a node are always shown. If the property is declared as a secret now, its values are `true`, even if it was not a secret when they were recorded.

### What follows

- **An auditor needs one permission,** also for modules that are loaded later. The auditor of an ambit holds `Strom.Audit` on the ambit, and reads the ambit's log and nothing else.
- **Auditors read what no one else reads,** such as the personal nodes under an account. The permission is granted accordingly. As with every permission, no one can grant it without holding it (A3).
- **`*` includes `Strom.Audit`** (V4), and `Strom.ManageAccess` does not.
- **A client knows where to offer the log,** because `Strom.May` lists `Strom.Audit` on every node on which the account holds it (V5).
- **Auditors see attempts from outside.** If an account of Site B tries to write a recorder of Site A, the auditor of Site A reads the attempt, with the id of an account that is not in their copy.
- **An id is all that an entry reveals of a node that the reader does not see,** such as the account that made a commit, or a node that a value refers to. An administrator of the server can look it up.
- **The log knows where every deleted node was,** as long as it holds an entry from the time when the node was there. The parent of a node never changes (N1), and the record of a delete holds the parent of each node that it removed (P4). That record is newer than every such entry, so it is still in the log when they are. An attempt to write to a node that was deleted longer ago than records are retained concerns the root.
- **The auditor of an ambit does not read about `Memory` nodes there,** because nothing about these nodes is stored. Only an auditor of the root reads what was invoked on them.
- **Whoever creates a node with the id of a deleted one** does not read the log of the deleted one.

---

## Reading the log

**E9.** A client reads the log with the request **`log`**, which the kernel answers for the connection's account. A request that names no search starts one. Its answer holds a **page** of entries, newest first, and, if there can be more, the id of the search, which the Gateway generates. A request with that id returns the next page. The Gateway records each request that starts a search, like a `write` (G12). It refuses a request that names a search it does not know, and records it too. It does not record the requests that continue a search. A `log` request is refused as `Forbidden` if the account holds `Strom.Audit` on no node.

```json
{"id": 21, "op": "log", "node": "Ba7UANom3Auhs3vGtwoa2W", "from": "2026-12-20T00:00:00+01:00", "refused": true}
{"id": 21, "entries": […], "search": "5RoJ5mPcn2HfT8XgKsEuVD", "removed": […]}
{"id": 22, "op": "log", "search": "5RoJ5mPcn2HfT8XgKsEuVD"}
```

A request has either the field `search` alone, or any of the others. An entry has to match all of those that are given:

| Field | Holds |
|---|---|
| `search` | The id of a search, to read its next page |
| `from`, `to` | Finds the entries whose `time` is not before `from`, and is before `to` |
| `account` | Finds the entries that were made for this account |
| `node` | Finds the entries that concern this node or a node under it. The node can be one that is no longer there. |
| `refused` | If `true`, finds only refused requests and refused sign-ins |
| `limit` | The largest number of entries on a page, from 1 to 1 000. The default is 100. |

| Answer | Holds |
|---|---|
| `entries` | The entries of the page |
| `search` | The id of the search, or `null` if there is nothing more |
| `removed` | For each node in the entries that is no longer there: its type, its parent and its name, as they were when it was deleted (for a node that was deleted several times, the last of these times), and the same for the nodes above it that are no longer there either. They have the form of the `facts` of a change message (G6). |

The server ends a page once it has examined 10 000 records, where each change of a commit counts as one. A page holds at most 1 MiB of entries. It can therefore hold fewer entries than `limit`, or none, although `search` is not `null`. A commit that does not fit on a page of its own is divided: the next page continues it, with an entry that has the same `sequence` and holds the next `changes`.

A search belongs to its connection. The Gateway holds what the search looks for and how far it has come, for at most 16 searches on each connection (G10). When a client starts another, the Gateway forgets the one that was used least recently.

In the kernel, `engine.ReadLogAsync(account, search, after)` returns a page and where the next one starts. Without an account, it reads everything, for the server. It refuses (`Strom.NoLog`) if the store does not hold a log. In `Strom.Client`, `connection.ReadLogAsync(search)` returns the pages one after another, and requests each only when the application asks for it:

```csharp
await foreach (var page in connection.ReadLogAsync(new LogSearch { Node = recorder, From = yesterday }))
    Show(page.Entries, page.Removed);
```

### What follows

- **Reading the log does not delay commits,** because the store reads on a connection of its own. A commit took 2 ms, both alone and while three others read the log without a pause.
- **No answer reveals a hidden node.** A search for a node or an account that the reader may not read about finds nothing, exactly like a search for an id that never existed. Records that the reader may not read can only affect how the entries are divided into pages, because the server examines them too.
- **A search for one node or one account is fast,** because it uses indexes: finding the newest 100 of a node's 2 700 entries took 27 ms. A search for a node with more than 1 000 nodes under it, or with more than 10 000 matching records, reads the log from the newest entry backwards, and so does every other search. The newest 100 entries of the whole log took 2 ms. A rare entry can take several requests to find: reading 100 000 records took 0.5 s.
- **The log shows who read it,** once for each search. The entry of a `log` request concerns the account that made it, and the node and the account that it searched for.
- **A client cannot avoid the record.** Only the Gateway generates the ids of searches, and it records whatever does not continue one.
- **A search ends with its connection.** After a lost connection, `ReadLogAsync` fails, with `ConnectionLost` or `Strom.NoSearch`. The application then starts the search again, which is recorded again.
- **Entries that arrive during a search** are not on its later pages, unless their time is earlier than that of the last entry read. Those that the client has already received are never repeated.
- **A client shows the names of deleted nodes** from `removed`, and those of all others from its copy, because whoever holds `Strom.Audit` on a node sees it.
- **Nothing follows the log.** A client that shows it live searches again, and each search is recorded.

---

## Retaining records

**E10.** The server retains each record for **90 days**. The period is a setting of the program, `AuditRetention`, and `null` retains records forever. An older record is not there for any reader. Every hour, the server deletes the records that are too old, oldest first, in transactions of at most 100 rows. What it deletes is overwritten in the file (P7).

### What follows

- **No administrator can remove their traces.** Nothing that an account can do changes a record, deletes one, or shortens the period. Whoever has the server's files and its settings can do so.
- **Deleting hardly slows down commits.** A commit waits for at most one transaction. Deleting 100 rows took 3 to 5 ms (the medians of several runs; the slowest of 200 took 50 ms). Deleting 5 000 changes in one transaction took 0.6 s.
- **Old records remain in backups** until those are deleted: with the default settings, for about 7 more days (H9).
- **The file does not become smaller.** The store uses the free space for new records, and a backup contains no free space (P8).
- **Numbers never go back,** because the number of the last commit is stored separately from the records (P3).
- **Nothing limits the size of the log.** With such a limit, an account could push its traces out of the log by making many requests. An operator watches the free space on the disk, as for every database.
- **Restoring a backup also restores its log.** The records made since the backup are only in the file that was replaced.

---

## Recipes

**An auditor.** Create a role that lists `Strom.Audit` on the ambit, or on the root for the whole server, and an account with this role. The auditor sees everything there except secrets, changes nothing, and reads the log.

**An action whose invocations are not recorded** is one that a user invokes many times a minute, and about which no one will ask later who invoked it. Moving a camera is declared with `Audit = false`. Exporting video, opening a door and restarting a recorder are not, however little they change in Strom.

**An export that is always in the log.** The video does not pass through Strom, so the log shows an export only if no one can export without invoking an action. The handler of `Cctv.Export` returns the address of a download that works once, and the program serves downloads only at such addresses.

**Restoring a backup without losing the log.** Before the backup replaces the database, move the database, with its `-wal` file, to another folder. Its log can then still be read with SQLite.

---

## Testing the laws

The laws are tested in the test projects of the kernel, the store, the Gateway and `Strom.Hosting`:

| Test | Checks |
|---|---|
| Actions with and without `Audit = false` are invoked, refused and successful, storing something, nothing, and only `Memory` data. | The records are those of E2, and every stored commit has its own |
| A server in another process receives requests and sign-ins, and is killed at random moments, hundreds of times. | Every record made more than a second before is in the log, with a tolerance for the time that a batch takes, and none is there twice (E3) |
| The disk is full, or fails at random points of a batch, for a while; so does the end of a transaction that the disk stored. | No request fails because of it; every record is stored once; if more than 64 MiB were waiting, the gap has the right number and times (E4) |
| The store refuses commits until a restart, while requests and sign-ins continue; the server then stops. | The log contains their records (E4, H8) |
| A server is asked to stop while requests run, including one whose handler ignores its cancellation. | Every request that ended before the store closed has its record (E4) |
| Clients write, invoke and sign in at random; some requests change nothing, and the server restarts in between. | Each stored commit is one entry with exactly the request that made it, and every other request is an entry of its own (E5) |
| In random worlds, accounts with random roles read the whole log, while nodes are created, deleted and created again with the same ids, and ambits are deleted with everything in them. | Each account reads exactly what a simple model of E6 to E8 lets it read, and `more` is right |
| An account makes the same searches on two servers whose logs differ only in entries that concern nodes on which it does not hold `Strom.Audit`. | It receives the same entries (E6) |
| In random worlds, copies of accounts that hold `Strom.Audit` are compared with those of accounts that hold `*`, and they try to write and to invoke. | They read the same, including the personal nodes of others, and every write and invocation is refused (V2, V3) |
| A property becomes a secret, a module is no longer loaded, and a property has `Permission.Nobody` as its `Read`. | No entry holds their values (E8) |
| Searches with random fields and limits are read page by page, while new entries arrive, including commits that are larger than a page. | Together, the pages hold every matching entry that was in the log when the search started, once, in order, and no page exceeds its limits (E9) |
| Clients start searches, continue them, and name searches that are unknown, that belong to another connection, or that the Gateway has forgotten. | The requests that start a search and those that name an unknown one are recorded, and no others; the unknown ones are refused (E9) |
| Clients read while others commit. | Commits take as long as without the readers (E9) |
| A server runs for months by a clock that the test advances, with a commit of tens of thousands of changes among the records. | No record older than the period is read, all of them are deleted, a commit never waits for more than one transaction, and a search of the file finds nothing of them (E10) |
| Files with the layout before this document are opened. | They are upgraded, and their commits are entries without requests (P2) |
| Secrets are written, passed as arguments and used to sign in, and all entries are searched for them. | None is found |
| Statements are removed from the code written for this document, or changed, one at a time (mutation testing). | At least one test fails for each, except for statements that have no observable effect |

Of 174 statements removed or changed in this way, in the kernel, the store, the Gateway, `Strom.Client` and `Strom.Hosting`, all but one made at least one test fail. That one says that a write that names no node belongs to the root. Without it, E7 would judge the write in the same way. Statements that an earlier run showed to have no observable effect have been removed.

---

## Decisions

These decisions are confirmed (2026-12-21). Those that keep a decision of Strom 4 say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **The records of requests and sign-ins are stored in the store's file,** as in Strom 4 (E3). This answers Persistence's open question 2. | One file to back up, restore and read. | The file and every backup grow with the requests. A second file would have to be backed up and restored with the first one. |
| **They are written in batches,** every second, as in Strom 4 (E3). | A flood of refused requests does not slow down everyone's commits. | A crash loses the records of the last second. Writing each at once would take 2 ms under the store's lock. |
| **The server continues while records cannot be written** (E4). | A full disk does not stop the work that needs no disk, as H7 decides. | After a long outage, the log has a gap, which it shows. Refusing every request that cannot be recorded would leave no gap, but a full disk would then stop everything. |
| **Actions can be excluded from the log,** each by its declaration, with `Audit = false` (E2). Refused invocations of such an action are not recorded either. | Movements of a camera would fill the log: up to 1.1 GB in 90 days for one operator. An export of video changes nothing in Strom either, and has to be recorded, so the kernel cannot decide by what an action changes. | The module's author decides, not the operator. Attempts to move a camera without the permission leave no trace. Recording only the refused ones would show them, but a joystick in the wrong hands would fill the log just as fast. |
| **The log is read node by node** (E6). | The administrator of an ambit, such as a customer, can read the log of the ambit without reading that of others. Strom 4 left this open, with the same intention. | Every entry is judged when it is read, which is the largest part of the code and of its tests. Reading everything with a permission on the root would be one simple law, but an ambit's administrator would have no log. |
| **One permission, `Strom.Audit`, reads the log and everything else** on its nodes, except for secrets. | An auditor needs one permission, whatever modules are loaded. Entries contain no values that the reader could not also read in the tree, and clients show names from their copies. | It changes the core's V2 and V3. Whoever may read the log also reads everything else there, and has a copy as large as an administrator's. `Strom.May` lists the permission on every node, so an administrator's first message in the core's example world grew from 110 000 to 131 000 facts. It does not imply the `Read` permissions of modules, because these can also invoke actions: `Cctv.DeviceInfo` invokes `Cctv.Identify`. |
| **The permission is called `Strom.Audit`.** | The names of permissions say what one may do or see, without *Can* or *Permission*: `Strom.ManageRoles`, `Cctv.LiveView`. *Log* alone could be taken for the server's own log. | A name keeps its meaning forever (M1). `DisplayName` and translations can say more. |
| **A node that is no longer there is judged by where it was** (E7). | "Who deleted this recorder?" is a question that the auditor of its ambit has to be able to answer. | For each such node, the store looks up the record of its delete. |
| **Entries about `Memory` nodes concern the root** (E7). | Nothing about these nodes is stored, so the log cannot say where they were. | The auditor of an ambit reads of an invocation on such a node only if an account of the ambit made it, and then without the arguments. Otherwise, each record would have to contain the place of the node. |
| **A committed write is one entry,** in which the commit and its request are joined by an id (E5). | Each change appears once, with the address and the arguments. | The store is told one more thing about each commit: the id of the record of its request. |
| **The log is searched by time, account, node and refusals,** in pages (E9). | These are the questions that people ask of a log, and those that Strom 4 had in mind. | There is no search for text, properties or values. A rare entry can take several requests. |
| **Reading the log is recorded, once for each search,** which has an id that the server generates (E9). | The log shows what people did and from where, so it should also show who looked. Reading many pages does not fill it. A client cannot avoid the record, because an id that the server did not generate is recorded as well. | The Gateway holds the open searches of each connection. The log shows what someone searched for, but not how many pages they read. |
| **A connection has at most 16 open searches** (E9). | What a connection holds is bounded, as with the other limits of G10. | A client that has more searches open has to start the oldest one again. The number is a setting. |
| **The time of a request is when it ended** (E5). | New entries appear at the top of the log, where a reader looks for them. | When it arrived is a member of its own. A request that ran for long is found by when it ended. |
| **Records are retained for 90 days,** as in Strom 4, and the period is a setting of the program (E10). | If it were a property of the root, an administrator could shorten it to remove their traces. | Changing it takes a restart, and it is the same for all ambits and all kinds of records. |
| **Old records are deleted every hour, in small transactions** (E10). | A commit waits for one small transaction at most. | A large commit, such as the delete of an ambit with 88 000 facts, takes about 900 transactions to delete, or 4 s in total. |

---

## Open questions

1. **Changes to the file by others:** whether records should be chained by hashes, so that a change to the file by someone who has access to it can be detected. Strom 4 did not do this.
2. **Sending the log to another system,** such as one that collects the logs of many servers. Programs can already receive the records of requests and sign-ins with `Recorded`, but not those of commits.

---

## Not in this document

| What | Where |
|---|---|
| What the record of a commit contains | [Persistence](strom_persistence.md) (P4) |
| What the record of a request contains, and how large requests are shortened | [Gateway](strom_gateway.md) (G12) |
| Which sign-ins are recorded, and what their records contain | [Sign-in](strom_sign_in.md) (L7) |
| The server's own log, for operators | [Running a server](strom_running.md) (H10) |

---

## Where Strom 4's audit went

| Strom 4 | Strom 5 |
|---|---|
| A record for every action call and every `setProperties` call, with the time, user, node, action, params and outcome | A record for each `write` and `invoke` request (G12), except for actions with `Audit = false` (E2), for each search of the log (E9), and for each stored commit (P4) |
| The record of a call that writes to the database is written in the commit's transaction; the others in batches, which a crash may lose | The record of the commit is in its transaction, and that of the request in a batch (E3) |
| Only calls are recorded; what services write is not | Every stored commit has a record, also those of services (P4) |
| The params of Strom's own actions are stored whole, because who granted what must be complete | The record of the commit holds everything that it changed (P4), however large |
| Values are shortened to 64 KiB, or 4 KiB for calls refused before their handler runs; no `[Sensitive]` values | The same (G12) |
| Records of `POST /login`, `changePassword` and `endSessions` | Records of sign-ins (L7); setting or changing a password is a commit; there is no `endSessions` |
| The table `Audit`, with an index on time | `Commits` and `Changes`, and a table for the records of requests and sign-ins (Persistence) |
| Records older than 90 days are deleted in small batches | The same (E10) |
| Stopping the engine writes the queued records | Closing the store does (E4) |
| Reading the log: an open question, with its own permission, filters by time, user and node, and limited to nodes that the reader can see | `log` (E9), with `Strom.Audit` (E6) |
