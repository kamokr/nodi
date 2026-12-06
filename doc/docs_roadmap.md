# Strom 5: roadmap of the specification

The [core reference](strom_core_reference.md#not-in-the-core) lists the documents that add to the core, each without changing anything in it: Sign-in, Gateway, Hosting, Persistence, Audit and Type descriptions. Drivers belong to the VMS server, not to Strom. This page says where each document stands, what has to be decided before it, and in what order to write them.

## Where things stand

| Document | State |
|---|---|
| [Core](strom_core_reference.md) | Written, and implemented in the kernel. Its laws are checked by the tests in `Strom.Tests`. |
| [Values and names](strom_values_and_names.md) | Written, and implemented. Four of its nine decisions are confirmed: capitals in names, flat translation keys, kept values read as their type at start, and refusing what would not come back as it was (W10). The other five are open. |
| Persistence, Sign-in, Gateway, Type descriptions, Hosting, Audit | Not started |

## Decide these first

1. **Coming back after a lost connection** (the core's open question 3). Can a follower go on from a commit number, or does it start again? This decides the Gateway's reconnect protocol, and connects to `LogLength`, which is already a server setting. A number does not name the same commit across a restart. The server goes on from the last commit the store kept, so the numbers of commits that kept nothing, such as `Memory` writes and signals, are given out again, and what was in `Memory` is gone. The protocol has to tell a restart apart.
2. **Many followers of the same thing** (the core's open question 4). Whether followers share the work when their accounts may do the same matters for the Gateway's cost per connection. It needs no answer before the Gateway is written, but the Gateway should not rule it out.
3. **The open decisions of Values and names.** Two of them shape the Gateway: whether what clients send is read strictly (unknown members are ignored now), and how JSON from outside comes in (W9 and the document's open question 1). The others (values equal by their JSON, no normalization of text, no ids derived from names, 64-bit integers as JSON numbers) only need confirming.

**Settled: the audit log** (2026-12-06). With each commit, the store is told when it was made, for whom and whether as the server, by the handler of which action on which node, what its cells held before, and which properties hold secrets (`StoredCommit`, in the core's [Modules](strom_core_reference.md#modules)). Persistence keeps a commit and its record in one transaction. A commit that keeps nothing has no record. The log keeps no secret, only that one changed: the store is never given what a secret held before, nor an old value whose property no loaded module declares. Calls that make no commit, refused ones included, are recorded by the Gateway and Sign-in. This also answered how the log is read, which was the core's open question 5: through an operation of its own, as the log is not in the world.

## Suggested order

| # | Document | Why at this point | What it depends on |
|---|---|---|---|
| 1 | **Persistence** | The one part of the core's contract with no tests yet: an `IStore` that keeps facts in memory stands in for a database. It also tests keeping the whole world in memory against real start-up times. It covers SQLite for facts, the record of each commit for the audit log in the same transaction, the 30-day undo period for deletes, `ForgetAsync`, encrypting secrets on disk (values and names: secrets are in clear text in facts), and backup. | Values and names |
| 2 | **Sign-in** | The Gateway needs tokens. It has to say how `Strom.Password` (a `Secret`) holds a hash, and where a credential stamp for revoking tokens lives: probably a fact on the account that only the server writes. Most of Strom 4's throttling text carries over. It records each attempt to sign in for the audit log, refused ones included, never with a password. | Core A3 and A4 |
| 3 | **Gateway** (with the client library) | This is what makes Strom 5 usable from outside. It defines one kind of message for follower changes, writes as lists of writes and expectations, forms, `InvokeAsync`, the way in for JSON (W9), and answers that wait until the copy reaches the commit. It records the calls it receives for the audit log, refused ones included, without secrets. Much of Strom 4's text is no longer needed (resync, coalescing, "Reads and events"). | Values and names, Sign-in, points 1 to 3 above |
| 4 | **Type descriptions** | Generic clients need it. It has to say how declarations are sent, where the translation keys of record and enum members are made (values and names), and what a client does with `InitialFrom` and rules it cannot run: a round trip to the server through `FormOf` and `Problems()`. | Values and names, Gateway |
| 5 | **Hosting** | Short. The start order is already in M3, so this covers dependency injection for handlers and services, stopping the server, and where licences come in. It could be folded into the Gateway document. | Gateway |
| 6 | **Audit** | Comes last, as the others write what it reads: Persistence keeps the record of each commit, and the Gateway and Sign-in record the calls they receive. It says how the log is read through its own operation, who may read it, and how long records are kept. | Persistence, Sign-in, Gateway |

## How to write them

- **Keep the same style.** Each document gets numbered laws, *What follows*, Decisions with what each costs, and a section showing where the Strom 4 material went.
- **Each needs a "Testing the laws" table**, checked by tests in the kernel: crash recovery for Persistence, a client copy that matches a server follower's after reconnecting for the Gateway, and timing for Sign-in.
- **Change the document first, then the kernel**, and confirm each decision before treating it as settled.
- **Mine Strom 4 for content, not structure.** Its reference already holds most of the detail for Sign-in (throttling, tokens, keys), Persistence (SQLite settings, encrypting secrets) and the Gateway (limits, close codes). These sections can be cut down rather than written from scratch.

## Next step

Write Persistence. Settle the reconnect question (point 1) before the Gateway.
