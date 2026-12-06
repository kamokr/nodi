# Strom 5: roadmap of the specification

The [core reference](strom_core_reference.md#not-in-the-core) lists the documents that add to the core, each without changing anything in it: Sign-in, Gateway, Hosting, Persistence, Audit and Type descriptions. Drivers belong to the VMS server, not to Strom. This page says where each document stands, what has to be decided before it, and in what order to write them.

## Where things stand

| Document | State |
|---|---|
| [Core](strom_core_reference.md) | Written, and implemented in the kernel. Its laws are checked by the tests in `Strom.Tests`. |
| [Values and names](strom_values_and_names.md) | Written, and implemented. It was not in the core's list, which should name it. Four of its nine decisions are confirmed: capitals in names, flat translation keys, kept values read as their type at start, and refusing what would not come back as it was (W10). The other five are open. |
| Persistence, Sign-in, Gateway, Type descriptions, Hosting, Audit | Not started |

## Decide these first

1. **The audit log doesn't fit the store as it stands.** The core says the Audit document covers "who, when, which facts from what to what". But `StoredCommit` in [IStore.cs](../Strom/Engine/IStore.cs) carries only `Number`, `Written` and `TakenOut`: no account, no time and no old values. Either the core exposes a commit's author and time (in `StoredCommit` or in a hook on commits), or Audit cannot add to the core without changing it. This is better settled before Persistence, which implements the store.
2. **Coming back after a lost connection** (the core's open question 3). Can a follower go on from a commit number, or does it start again? This decides the Gateway's reconnect protocol, and connects to `LogLength`, which is already a server setting.
3. **Many followers of the same thing** (the core's open question 4). Whether followers share the work when their accounts may do the same matters for the Gateway's cost per connection. It needs no answer before the Gateway is written, but the Gateway should not rule it out.
4. **The open decisions of Values and names.** Two of them shape the Gateway: whether what clients send is read strictly (unknown members are ignored now), and how JSON from outside comes in (W9 and the document's open question 1). The others (values equal by their JSON, no normalization of text, no ids derived from names, 64-bit integers as JSON numbers) only need confirming.

## Suggested order

| # | Document | Why at this point | What it depends on |
|---|---|---|---|
| 1 | **Persistence** | The one part of the core's contract with no tests yet: an `IStore` that keeps facts in memory stands in for a database. It also tests keeping the whole world in memory against real start-up times. It covers SQLite for facts, the 30-day undo period for deletes, `ForgetAsync`, encrypting secrets on disk (values and names: secrets are in clear text in facts), and backup. | Values and names, and point 1 above if Audit's records go through the store |
| 2 | **Sign-in** | The Gateway needs tokens. It has to say how `Strom.Password` (a `Secret`) holds a hash, and where a credential stamp for revoking tokens lives: probably a fact on the account that only the server writes. Most of Strom 4's throttling text carries over. | Core A3 and A4 |
| 3 | **Gateway** (with the client library) | This is what makes Strom 5 usable from outside. It defines one kind of message for follower changes, writes as lists of writes and expectations, forms, `InvokeAsync`, the way in for JSON (W9), and answers that wait until the copy reaches the commit. Much of Strom 4's text is no longer needed (resync, coalescing, "Reads and events"). | Values and names, Sign-in, points 2 to 4 above |
| 4 | **Type descriptions** | Generic clients need it. It has to say how declarations are sent, where the translation keys of record and enum members are made (values and names), and what a client does with `InitialFrom` and rules it cannot run: a round trip to the server through `FormOf` and `Problems()`. | Values and names, Gateway |
| 5 | **Hosting** | Short. The start order is already in M3, so this covers dependency injection for handlers and services, stopping the server, and where licences come in. It could be folded into the Gateway document. | Gateway |
| 6 | **Audit** | Comes last. It needs point 1 above settled and an answer to the core's open question 5 (reading the audit log as nodes, or through an operation of its own). | Persistence, point 1 |

## How to write them

- **Keep the same style.** Each document gets numbered laws, *What follows*, Decisions with what each costs, and a section showing where the Strom 4 material went.
- **Each needs a "Testing the laws" table**, checked by tests in the kernel: crash recovery for Persistence, a client copy that matches a server follower's after reconnecting for the Gateway, and timing for Sign-in.
- **Change the document first, then the kernel**, and confirm each decision before treating it as settled.
- **Mine Strom 4 for content, not structure.** Its reference already holds most of the detail for Sign-in (throttling, tokens, keys), Persistence (SQLite settings, encrypting secrets) and the Gateway (limits, close codes). These sections can be cut down rather than written from scratch.

## Next step

Settle the audit question (point 1), then write Persistence.
