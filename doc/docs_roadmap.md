You're right to split it, and the core reference already lists the split in [strom_core_reference.md:602-614](doc/strom_core_reference.md#L602-L614): Sign-in, Gateway, Hosting, Persistence, Audit, Type descriptions, and Drivers, which belongs to the VMS. So the open question is less which documents to write than what order to write them in, and what has to be decided first.

## Decide these first

Some of these could change the core, so it's cheaper to settle them before writing more on top of it.

1. **The audit log doesn't fit the store as it stands.** The core says the Audit document covers "who, when, which facts from what to what". But `StoredCommit` in [IStore.cs:17](Strom/Engine/IStore.cs#L17) carries only `Number`, `Written` and `TakenOut`. It has no account, no time and no old values. Either the core exposes a commit's author and time (in `StoredCommit` or a commit hook), or "adds to the core and changes nothing in it" doesn't hold for Audit. This is better fixed now, while the core is fresh.
2. **Open question 3, reconnecting after a lost connection.** Can a follower resume from a commit number, or does it start again? This decides the Gateway's reconnect protocol. It also connects to `LogLength`, which is already a server setting.
3. **Open question 4, sharing work between followers.** This matters for the Gateway's per-connection cost, the way Strom 4's shared serialized messages did. It doesn't need an answer before the Gateway is written, but the Gateway shouldn't rule it out.
4. **A wire format for values.** Persistence, Gateway and Type descriptions all serialize values, and F1 compares two values by their JSON. The core doesn't define that JSON (naming policy, enums, dates, `Uuid`, `Secret`, `Refs` ranks), and neither does the planned list. The `Uuid` text form is in the same position: it was specified in Strom 4, and now exists only in code ([Strom.Uuid](Strom.Uuid/), [StromJson.cs](Strom/Values/StromJson.cs)). I'd add a short **Values and names** document, or an appendix to the core, that the other documents point to.

## Suggested order

| # | Document | Why at this point | What it depends on |
|---|---|---|---|
| 1 | **Values and names** (new) | Small, and everything else serializes values | The code that exists |
| 2 | **Persistence** | The one part of the core's contract with no tests yet (see "Not tested yet is a database"). It also tests the decision to keep the whole world in memory against real start-up times. It covers SQLite for facts, the 30-day undo period for deletes, `ForgetAsync`, encrypting secrets on disk, and backup. | 1, and point 1 above if Audit's records go through the store |
| 3 | **Sign-in** | The Gateway needs tokens. It has to say how `Strom.Password` (a `Secret`) holds a hash, and where a credential stamp for revoking tokens lives: probably a fact on the account that only the server writes. Most of Strom 4's throttling text carries over. | Core A3 and A4 |
| 4 | **Gateway** (with the client library) | This is what makes Strom 5 usable from outside. It defines one message type for follower changes, writes as lists of writes and expectations, forms, `InvokeAsync`, and answers that wait until the copy reaches the commit. Much of Strom 4's text is now unnecessary (resync, coalescing, "Reads and events"). | 1, 3, open questions 3 and 4 |
| 5 | **Type descriptions** | Generic clients need it. It has to say what a client does with `InitialFrom` and rules it can't run (a server round trip through `FormOf` and `Problems()`). | 1, 4 |
| 6 | **Hosting** | Short. Start order is already in M3, so this covers dependency injection for handlers and services, stopping the server, and where licences come in. It could be folded into the Gateway document. | 4 |
| 7 | **Audit** | Comes last. It needs point 1 resolved and an answer to open question 5. | 2, point 1 |

## How to write them

- **Keep the same style.** Each document gets numbered laws, *What follows*, and a section showing where the Strom 4 material went. This works well in the core.
- **Each needs a "Testing the laws" table.** The core's laws are checked by property tests, and for most documents that is straightforward: crash-recovery tests for Persistence, a client copy that matches a server follower's after reconnecting for the Gateway, and timing tests for Sign-in.
- **Mine Strom 4 for content, not structure.** The Strom 4 reference you attached already holds most of the detail for Sign-in (throttling, tokens, keys), Persistence (SQLite pragmas, encrypting secrets) and the Gateway (limits, close codes). These sections can be cut down rather than rewritten from scratch.

I'd start with the audit question (point 1) and the Values and names document, then Persistence. If you'd like, I can draft the Values and names document from the existing `StromJson`/`Uuid` code, or a Persistence outline.