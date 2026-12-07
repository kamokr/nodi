# Strom 5: roadmap of the specification

The [core reference](strom_core_reference.md#not-in-the-core) lists the documents that add to the core, each without changing anything in it: Sign-in, Gateway, Hosting, Persistence, Audit and Type descriptions. Drivers belong to the VMS server, not to Strom. This page says where each document stands, what has to be decided before it, and in what order to write them.

## Where things stand

| Document | State |
|---|---|
| [Core](strom_core_reference.md) | Written, and implemented in the kernel. Its laws are checked by the tests in `Strom.Tests`. |
| [Values and names](strom_values_and_names.md) | Written, and implemented. Four of its nine decisions are confirmed: capitals in names, flat translation keys, kept values read as their type at start, and refusing what would not come back as it was (W10). The other five are open. |
| [Persistence](strom_persistence.md) | Written, and built in `Strom.Sqlite`. Its laws are checked by the tests in `Strom.Sqlite.Tests`, crash recovery among them: a server in another process that commits without pause, killed 200 times at random moments, and a disk that fails at random points of a transaction. Its nine decisions are confirmed (2026-12-07). Its two open questions go with the core's open question 3 and with Audit. Its costs were measured with the store: the core's example world starts in 0.5 s, and one ten times as large in 6.6 s, mostly in the kernel rather than in reading the file, and a commit takes 2.5 to 3 ms, mostly waiting for the disk to sync. |
| Sign-in, Gateway, Type descriptions, Hosting, Audit | Not started |

## Decide these first

1. **Coming back after a lost connection** (the core's open question 3). Can a follower go on from a commit number, or does it start again? This decides the Gateway's reconnect protocol, and connects to `LogLength`, which is already a server setting. A number does not name the same commit across a restart. The server goes on from the last commit the store kept, so the numbers of commits that kept nothing, such as `Memory` writes and signals, are given out again, and what was in `Memory` is gone. The protocol has to tell a restart apart. Strom 4 kept numbers from going back by recording blocks of them ahead (Persistence's open question 1).
2. **Many followers of the same thing** (the core's open question 4). Whether followers share the work when their accounts may do the same matters for the Gateway's cost per connection. It needs no answer before the Gateway is written, but the Gateway should not rule it out.
3. **The open decisions of Values and names.** Two of them shape the Gateway: whether what clients send is read strictly (unknown members are ignored now), and how JSON from outside comes in (W9 and the document's open question 1). The others (values equal by their JSON, no normalization of text, no ids derived from names, 64-bit integers as JSON numbers) only need confirming.

**Settled: the audit log** (2026-12-06). With each commit, the store is told when it was made, for whom and whether as the server, by the handler of which action on which node, what its cells held before, and which properties hold secrets (`StoredCommit`, in the core's [Modules](strom_core_reference.md#modules)). Persistence keeps a commit and its record in one transaction. A commit that keeps nothing has no record. The log keeps no secret, only that one changed: the store is never given what a secret held before, nor an old value whose property no loaded module declares. Calls that make no commit, refused ones included, are recorded by the Gateway and Sign-in. This also answered how the log is read, which was the core's open question 5: through an operation of its own, as the log is not in the world.

**Settled: deletes are final** (2026-12-06), as in Strom 4. A delete takes out, in its own commit, the node, what cannot exist without it and the references to all of it, and its record holds what it took out, secrets aside, like that of any change. Nothing stays on the disk that no one sees, and there is no cleanup, so the question of what the record of a cleanup holds, which was Persistence's first open question, is gone. Restoring, `Restorable`, `KeepDeleted` and `CleanUpAsync` are gone too, and the id of a deleted node is free again. A3 now also judges the roles and accounts that a delete takes out: who deletes an ambit needs all that they can do, and is told only that data they cannot see are in the way where they do not see them.

## Suggested order

| # | Document | Why at this point | What it depends on |
|---|---|---|---|
| 1 | **Persistence** (written, built) | The one part of the core's contract that had no tests: an `IStore` that keeps facts in memory stood in for a database. The document covers SQLite with a row for each cell, the record of each commit in the same transaction, sealed secrets and their keys, what is taken out, and backups. Its decisions are confirmed, and the store, `Strom.Sqlite`, is built and tested against it, crash recovery first. | Values and names |
| 2 | **Sign-in** | The Gateway needs tokens. It has to say how `Strom.Password` (a `Secret`) holds a hash, and where a credential stamp for revoking tokens lives: probably a fact on the account that only the server writes. Most of Strom 4's throttling text carries over. It records each attempt to sign in for the audit log, refused ones included, never with a password, and says what a restored backup does to tokens, which Persistence leaves to it. | Core A3 and A4 |
| 3 | **Gateway** (with the client library) | This is what makes Strom 5 usable from outside. It defines one kind of message for follower changes, writes as lists of writes and expectations, forms, `InvokeAsync`, the way in for JSON (W9), and answers that wait until the copy reaches the commit. It records the calls it receives for the audit log, refused ones included, without secrets. Much of Strom 4's text is no longer needed (resync, coalescing, "Reads and events"). | Values and names, Sign-in, points 1 to 3 above |
| 4 | **Type descriptions** | Generic clients need it. It has to say how declarations are sent, where the translation keys of record and enum members are made (values and names), and what a client does with `InitialFrom` and rules it cannot run: a round trip to the server through `FormOf` and `Problems()`. | Values and names, Gateway |
| 5 | **Hosting** | Short. The start order is already in M3, so this covers dependency injection for handlers and services, stopping the server, and where licences come in. Persistence leaves it where the keys of secrets are kept, when backups run, and restarting a server whose commits keep failing. It could be folded into the Gateway document. | Gateway |
| 6 | **Audit** | Comes last, as the others write what it reads: Persistence keeps the record of each commit, and the Gateway and Sign-in record the calls they receive. It says how the log is read through its own operation, who may read it, how long records are kept, and whether the records of calls go into the store's file (Persistence's open question 2). | Persistence, Sign-in, Gateway |

## How to write them

- **Keep the same style.** Each document gets numbered laws, *What follows*, Decisions with what each costs, and a section showing where the Strom 4 material went.
- **Each needs a "Testing the laws" table**, checked by tests: crash recovery for Persistence, a client copy that matches a server follower's after reconnecting for the Gateway, and timing for Sign-in.
- **Change the document first, then the kernel**, and confirm each decision before treating it as settled.
- **Mine Strom 4 for content, not structure.** Its reference already holds most of the detail for Sign-in (throttling, tokens, keys), Persistence (SQLite settings, encrypting secrets) and the Gateway (limits, close codes). These sections can be cut down rather than written from scratch.

## Next step

Write Sign-in. Settle the reconnect question (point 1) before the Gateway.
