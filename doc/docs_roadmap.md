# Strom 5: roadmap of the specification

The [core reference](strom_core_reference.md#not-in-the-core) lists the documents that add to the core, each without changing anything in it: Sign-in, Gateway, Hosting, Persistence, Audit and Type descriptions. Drivers belong to the VMS server, not to Strom. This page says where each document stands, what has to be decided before it, and in what order to write them.

## Where things stand

| Document | State |
|---|---|
| [Core](strom_core_reference.md) | Written, and implemented in the kernel. Its laws are checked by the tests in `Strom.Tests`. It has changed twice since: the change from Sign-in (no account writes `Strom.Password`) is built, and the one from the Gateway (a follower follows a list of parts) is not built yet. |
| [Values and names](strom_values_and_names.md) | Written, and implemented. Four of its nine decisions are confirmed: capitals in names, flat translation keys, kept values read as their type at start, and refusing what would not come back as it was (W10). The other five are open. The Gateway answered its first open question (2026-12-08): what clients send is read strictly. |
| [Persistence](strom_persistence.md) | Written, and built in `Strom.Sqlite`. Its laws are checked by the tests in `Strom.Sqlite.Tests`, crash recovery among them: a server in another process that commits without pause, killed 200 times at random moments, and a disk that fails at random points of a transaction. Its nine decisions are confirmed (2026-12-07). The Gateway answered its first open question (2026-12-08); the second goes with Audit. Its costs were measured with the store: the core's example world starts in 0.5 s, and one ten times as large in 6.6 s, mostly in the kernel rather than in reading the file, and a commit takes 2.5 to 3 ms, mostly waiting for the disk to sync. The token key that Sign-in added is built too. |
| [Sign-in](strom_sign_in.md) | Written, and built in the kernel and the store. Its laws are checked by the tests in `Strom.Tests` and `Strom.Sqlite.Tests`, timing among them: every kind of attempt takes as long as the others, and of 300 sign-ins at once two are hashed at a time and the others wait or are refused. Its nine decisions are confirmed (2026-12-07). It changed the core, where no account writes `Strom.Password` any more and two actions hash it, and Persistence, where the store keeps a token key that backups leave out. Its three open questions (a second factor, a list of refused passwords, accounts of another system) need no answer before the Gateway. |
| [Gateway](strom_gateway.md) | Written, not built. Its twelve decisions are confirmed (2026-12-08). It changes the kernel's API in two places: `Following` becomes a list of parts, and the kernel gets a public way in for JSON that reads strictly. |
| Type descriptions, Hosting, Audit | Not started |

## Decide these first

1. **Many followers of the same thing** (the core's open question 4). Whether followers share the work when their accounts may do the same matters for the Gateway's cost per connection. The Gateway does not rule it out, and its protocol does not depend on the answer.
2. **The open decisions of Values and names** that only need confirming: values equal by their JSON, no normalization of text, no ids derived from names, and 64-bit integers as JSON numbers.

**Settled: coming back after a lost connection** (2026-12-08). A client that connects again follows anew, and the first change message holds everything that it follows (the Gateway's G11). This answered the core's open question 3 and Persistence's open question 1: a commit's number means nothing beyond one connection, so a restart needs no handling of its own, and the numbers of commits that kept nothing may be given out again.

**Settled: what clients send is read strictly** (2026-12-08), as in Strom 4 (the Gateway's G9). The Gateway hands values to the kernel as JSON, through a public way in that refuses unknown and repeated members, while stored values are still read leniently. This answered Values and names' open question 1.

**Settled: one copy for each connection, made of parts** (2026-12-08). A connection has one follower, which follows a list of parts, each a node with its own depth and properties (the Gateway's G5).

**Settled: the audit log** (2026-12-06). With each commit, the store is told when it was made, for whom and whether as the server, by the handler of which action on which node, what its cells held before, and which properties hold secrets (`StoredCommit`, in the core's [Modules](strom_core_reference.md#modules)). Persistence keeps a commit and its record in one transaction. A commit that keeps nothing has no record. The log keeps no secret, only that one changed: the store is never given what a secret held before, nor an old value whose property no loaded module declares. Calls that make no commit, refused ones included, are recorded by the Gateway and Sign-in. This also answered how the log is read, which was the core's open question 5: through an operation of its own, as the log is not in the world.

**Settled: deletes are final** (2026-12-06), as in Strom 4. A delete takes out, in its own commit, the node, what cannot exist without it and the references to all of it, and its record holds what it took out, secrets aside, like that of any change. Nothing stays on the disk that no one sees, and there is no cleanup, so the question of what the record of a cleanup holds, which was Persistence's first open question, is gone. Restoring, `Restorable`, `KeepDeleted` and `CleanUpAsync` are gone too, and the id of a deleted node is free again. A3 now also judges the roles and accounts that a delete takes out: who deletes an ambit needs all that they can do, and is told only that data they cannot see are in the way where they do not see them.

## Suggested order

| # | Document | Why at this point | What it depends on |
|---|---|---|---|
| 1 | **Persistence** (written, built) | The one part of the core's contract that had no tests: an `IStore` that keeps facts in memory stood in for a database. The document covers SQLite with a row for each cell, the record of each commit in the same transaction, sealed secrets and their keys, what is taken out, and backups. Its decisions are confirmed, and the store, `Strom.Sqlite`, is built and tested against it, crash recovery first. | Values and names |
| 2 | **Sign-in** (written, built) | The Gateway needs tokens. The document says how `Strom.Password` holds a hash, which only the server writes, through two actions; that a token is signed together with that hash, so that a new password ends the sessions without a credential stamp; that the store keeps the token key and backups leave it out, so that a restored backup ends every session; how attempts are limited, as in Strom 4; and which attempts are recorded, never with a password. Its decisions are confirmed, and it is built, in the kernel and in the store, tested against it, timing first. | Core A3 and A4 |
| 3 | **Gateway** (with the client library; written) | This is what makes Strom 5 usable from outside. It defines one kind of message for follower changes, writes as lists of writes and expectations, forms, `InvokeAsync`, the way in for JSON (W9), and answers that wait until the copy reaches the commit. It records the calls it receives for the audit log, refused ones included, without secrets. Much of Strom 4's text is no longer needed (resync, coalescing, "Reads and events"). From Sign-in it takes how a client signs in, gives and renews its token, and is closed once the token is not valid, and how the client's address is found. | Values and names, Sign-in, points 1 to 3 above |
| 4 | **Type descriptions** | Generic clients need it. It has to say how declarations are sent, where the translation keys of record and enum members are made (values and names), and what a client does with `InitialFrom` and rules it cannot run: a round trip to the server through `FormOf` and `Problems()`. | Values and names, Gateway |
| 5 | **Hosting** | Short. The start order is already in M3, so this covers dependency injection for handlers and services, stopping the server, and where licences come in. Persistence leaves it where the keys of secrets are kept, when backups run, and restarting a server whose commits keep failing. Sign-in leaves it setting up the first administrator, and recovering a forgotten password. It could be folded into the Gateway document. | Gateway |
| 6 | **Audit** | Comes last, as the others write what it reads: Persistence keeps the record of each commit, and the Gateway and Sign-in record the calls they receive. It says how the log is read through its own operation, who may read it, how long records are kept, and whether the records of calls go into the store's file (Persistence's open question 2). | Persistence, Sign-in, Gateway |

## How to write them

- **Keep the same style.** Each document gets numbered laws, *What follows*, Decisions with what each costs, and a section showing where the Strom 4 material went.
- **Each needs a "Testing the laws" table**, checked by tests: crash recovery for Persistence, a client copy that matches a server follower's after reconnecting for the Gateway, and timing for Sign-in.
- **Change the document first, then the kernel**, and confirm each decision before treating it as settled.
- **Mine Strom 4 for content, not structure.** Its reference already holds most of the detail for Sign-in (throttling, tokens, keys), Persistence (SQLite settings, encrypting secrets) and the Gateway (limits, close codes). These sections can be cut down rather than written from scratch.

## Next step

Build the Gateway and `Strom.Client`, with the test that a client's copy matches the view after random reconnects first. The kernel comes first: a follower that follows a list of parts, as the core's examples now show, and a public way in for JSON that reads strictly.
