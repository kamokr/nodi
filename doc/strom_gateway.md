# Strom 5: Gateway

## What this is

The Gateway is the component of the server that clients connect to. It serves three HTTPS endpoints: one to sign in, one for health checks, and one that opens a WebSocket connection. Over a connection, a client maintains a copy of its account's whole view, writes, asks for forms and invokes actions, as the core describes under [What a client can do](strom_core_reference.md#what-a-client-can-do). The Gateway authorizes nothing itself. It passes every request to the kernel for the connection's account, so access control stays in the views, scopes and actions of the core.

This document specifies the endpoints, how a connection is authenticated and maintained, the messages and their JSON, the limits for each connection, the records that the Gateway makes for the audit log, and the .NET client library, `Strom.Client`. It uses [values and names](strom_values_and_names.md) for the JSON of ids, names, values and facts, and [Sign-in](strom_sign_in.md) for passwords and tokens. No law of the core changes. The Gateway and `Strom.Client` use only the kernel's public API, as the [core](strom_core_reference.md) and Sign-in describe it. Among other things, the kernel accepts the names and JSON that clients send, and deserializes them strictly (G9).

It is written for those who build the Gateway and `Strom.Client`; for authors of clients in other languages, who use the messages directly; and for those who operate servers and configure TLS, proxies and limits.

Its decisions are confirmed (2026-12-08), and so are two later changes: followers follow their account's whole view (2026-12-10), and `Strom.Client` takes its schema from the description (2026-12-19). [Audit](strom_audit.md) added the operation `log` (2026-12-21). All of this is built, in `Strom.Gateway` and `Strom.Client`, and its laws are checked by the tests in `Strom.Gateway.Tests`. The sizes and times of first messages were measured with the kernel, built for release, in the core's example world, with .NET 10 on an AMD Ryzen 5 5500.

### How to read it

As in the core, the numbered statements (G1, G2, ...) are the laws, and the text and tables around them define their terms. The names of fields, the codes, and the shapes of messages in tables and examples are part of the protocol. The items under *What follows* are consequences of the laws.

---

## Endpoints

**G1.** The Gateway serves its endpoints only over HTTPS, and connections only as secure WebSockets (`wss://`), because passwords and tokens cross them. Behind a reverse proxy that terminates TLS, the Gateway accepts plain HTTP, but only from that proxy, which the Gateway's settings name as trusted. It answers every other request over plain HTTP with 403.

| Endpoint | Purpose |
|---|---|
| `POST /sign-in` | Exchanges a login and a password for a token (Sign-in's L2). Needs no authentication. |
| `GET /health` | Returns 200 while the server admits clients, and 503 before then and while it stops. Needs no authentication, so that load balancers and service managers can call it. |
| `GET /connect` | Upgrades the request to a WebSocket. A request that is not an upgrade gets 400. While the server admits clients, the Gateway accepts every upgrade, and the first message authenticates the connection (G3); before then and while the server stops, it answers 503. |

The body of `POST /sign-in` is a JSON object with exactly two members, the strings `login` and `password`, and takes at most 16 KiB. The Gateway passes the attempt to the kernel (`engine.SignInAsync`) with the client's IP address (G2), and answers:

| Status | Body | When |
|---|---|---|
| 200 | `{"token": "…", "expires_in": 28800}` | The account signed in. `expires_in` is the number of whole seconds until the token expires (L3). |
| 400 | A refusal: `Strom.Malformed` | The body is not such an object. |
| 401 | A refusal: `Strom.NotSignedIn` | Every other failed attempt, with the same body (L2). |
| 413 | A refusal: `Strom.Malformed` | The body is larger than 16 KiB. |
| 429 | A refusal: `Strom.Throttled`, and a `Retry-After` header | A count throttles the attempt (L5). |
| 503 | A refusal: `Strom.Busy`, and a `Retry-After` header | 100 attempts are waiting to be hashed (L6). |

**G2.** The **client's IP address** is the remote address of the TCP connection. If that address belongs to a reverse proxy that the Gateway's settings name as trusted, the Gateway reads `X-Forwarded-For` from the right and skips the addresses of trusted proxies: the first address that does not belong to one, or else the leftmost, is the client's. If an entry is not an IP address, the Gateway stops there, and the client's address is the entry to its right, or the remote address if there is none. An entry may carry a port, which the Gateway ignores. Each proxy appends the address from which it received the request, and entries further left may have been written by the client itself. The Gateway ignores `X-Forwarded-For` on all other connections. Sign-in counts failures by this address (L5), and records contain it (L7, G12).

### What follows

- **No endpoint uses cookies.** A page from another site holds no token and cannot act for a user, so the Gateway needs no protection against cross-site requests and need not check the `Origin` of an upgrade.
- **No token appears in a URL.** Tokens travel only in the bodies of requests and answers and in WebSocket messages, so the access logs of the server and of proxies hold none. The Gateway writes no token and no password to its own log.
- **A refused sign-in has the same JSON as any other refusal** ([Refusals](#refusals)), so a client handles one form.

---

## Connections

**G3.** A client **authenticates** a connection with `hello`, which carries a token (Sign-in's L3). From then on the connection acts for the token's account: the kernel performs every request in that account's view (V1). Until `hello` has succeeded, the Gateway refuses every other request as malformed. If the token is not valid, the Gateway closes the connection with code 4401 instead of answering. It does the same as soon as the token is no longer valid: when the token expires, or when a commit changes the account's `Strom.Password`, disables the account, or deletes the account (N4). Before it closes a connection, the Gateway sends the answers of all requests whose outcome is known, for at most 10 seconds, and not at all when it closes with 1008 (G11).

**G4.** A connection **renews** its token with `renew`. The Gateway answers with a new token of the same session (L3) and the number of seconds until it expires, and the connection acts on the new token from then on. Renewal stays within the session: when the session ends, by default 7 days after the sign-in, its last token expires, the Gateway closes the connection, and the client signs in again.

```json
{"id": 0, "op": "hello", "protocol": 1, "token": "…"}
{"id": 0, "protocol": 1, "account": "Efukg2CwkMQxCmpCFebUKo", "expires_in": 28800}
```

The answer gives the connection's account, and in `expires_in` the number of whole seconds until the token expires, as the answers to `POST /sign-in` and `renew` do. `protocol` is the version of the protocol, an integer; this document specifies version 1. The Gateway accepts its own version and the one before it, and uses the version that `hello` names for the whole connection. For any other version, it refuses `hello` as malformed and closes the connection with 4400. A client that supports several versions tries them from the newest down. A connection that has not sent `hello` within 30 seconds of the upgrade is closed with 4400 too.

If the client offers permessage-deflate (RFC 7692) in the upgrade, the Gateway accepts it, and each side may compress its messages. Neither side compresses a message that carries a token, that is, `hello` and the answer to `renew`. A token therefore never shares a compression context with text that other users can write.

### What follows

- **A connection's account never changes.** To act for another account, a client opens another connection.
- **A client can send requests right after `hello`,** without waiting for its answer, because the Gateway handles `hello` before it reads the next message.
- **The Gateway does not poll tokens.** It has a follower of its own, for the server. When a change message from it changes `Strom.Password` or `Strom.Enabled` of an account that has a connection, or removes the account, the Gateway checks the tokens of that account's connections. It also checks each token when the token expires.
- **Changing one's own password closes one's connections,** including the one that invoked `Strom.ChangePassword`, after its answer. The client signs in with the new password and connects again (G11). Setting another account's password closes that account's connections in the same way, which is how an administrator ends another account's sessions (Sign-in).
- **The connections of a disabled account are closed,** because its tokens are not valid while it is disabled. If the account is enabled again before a token expires, the client can connect again with that token (Sign-in).
- **A client reads its account's name in its copy,** because the account sees itself through `Self` (V4). Strom 4 sent the name with `hello`.
- **Compression makes a first message eight to nine times smaller** (G6). Only `hello` and the answer to `renew` carry a token, so leaving them uncompressed costs nothing measurable.

---

## Following

**G5.** Each connection has one **follower** for its account (D1), and its client maintains one **copy** of the account's whole view. The Gateway creates the follower when `hello` succeeds, and sends the first change message after the answer to `hello`. For each node that the account sees, the copy holds the node's type, its parent, what the account may do there (`Strom.May`, V5), and the properties that the account reads (V3). The client does not choose what its copy holds: no request changes what the follower follows.

**G6.** The Gateway sends what the follower computes as **change messages**. Each brings the copy to the commit that it names, as D1 says. The Gateway sends a change message when there is a difference and the previous message has been sent. It computes the message at that moment, from everything that has changed since the last one, and holds no queue of changes: a slow client receives fewer and larger messages, and never the states in between.

```json
{"op": "change", "sequence": 1048577,
 "gone": ["86TFriMQS4YUnixigr9gQG"],
 "facts": [["9uWm4pJLbwV2FUbnYtaFPv", "Strom.Name", null, "Recorder 7"],
           ["9uWm4pJLbwV2FUbnYtaFPv", "Strom.Tags", "Entrance", {"value": "north", "description": null}],
           ["9uWm4pJLbwV2FUbnYtaFPv", "Strom.May", "Cctv.LiveView", true],
           ["9uWm4pJLbwV2FUbnYtaFPv", "Cctv.Host", null, null]],
 "signals": [{"node": "9uWm4pJLbwV2FUbnYtaFPv", "signal": "Cctv.Restarted", "values": {"Cctv.At": "2026-12-08T14:30:00+01:00"}}],
 "signals_lost": false}
```

Each fact is an array of the four parts of W11:

| Element | Holds |
|---|---|
| Node | The node's id (W4) |
| Property | The property's name, or `Strom.Type`, `Strom.Parent` or `Strom.May` (W12) |
| Key | For an element: the key in a `Map`, or the id of the node that a `Refs` or `Refs<T>` element refers to. For `Strom.May`: the permission's name. Otherwise `null`. |
| Value | What the cell holds, in the form that W11 specifies; for a secret, `true` (V3). `null`: the fact is no longer there for the account, because the cell holds nothing or nothing that the account reads. No value is serialized as `null` (W7), so `null` is never a value. |

Each signal names its node and the signal, and carries the signal's payload as a values object ([Values objects](#values-objects)). `signals_lost` is `true` when the follower fell too far behind to know which signals it missed (D2).

A client applies a change message in three steps. It removes each node in `gone` from its copy, together with every node under it in the copy. It then sets each cell in `facts` to its value, and removes the cell where the value is `null`. Finally, it passes the signals, in their order, to whatever shows them. The copy is now the account's view at `sequence` (D1).

### What follows

- **A client is ready once the first change message has arrived.** Until then its copy is empty. A client that sends a request right after `hello` receives the first change message before any answer that names a commit (G8).
- **Showing and searching need no request.** A tree, a detail view and a search read the copy. A search of the copy finds what the kernel would find in the account's view at the copy's commit (the core's Followers), so there is no `search` request.
- **No client reloads.** A change message is the difference from whatever the copy holds, also after the account's access has changed (D1), so there is no `resync`.
- **A first message can be large.** In the core's example world, an account that may do everything receives 131 000 facts: 7.7 MB of JSON, or 0.85 MB compressed on the connection, which the follower computes in about 220 ms. An account that sees less receives less, in proportion to the facts it reads.

---

## Requests and answers

**G7.** A **request** is one JSON text message with an `id`, which the client chooses, an `op`, and the fields of the operation. The Gateway answers each request exactly once, with a message that carries the same `id`. It runs the requests of one connection concurrently, so answers can arrive in another order than their requests. An `id` is an integer from 0 to 2^53 − 1, the range that JavaScript represents exactly, and no two requests on one connection that have not been answered have the same `id`.

**G8.** Before the Gateway sends an answer that names a commit, it asks the follower for a change message, and sends that message first if there is one. The copy has then reached that commit or a later one. So when a client receives the answer to its write, its copy holds the write and everything committed before it.

| `op` | Fields | Answer |
|---|---|---|
| `hello` | `protocol`, `token` | `protocol`, `account`, `expires_in` (G3) |
| `describe` | None | `description` ([Type descriptions](strom_type_descriptions.md#requesting-the-description)) |
| `write` | `writes` | `sequence` ([Writing](#writing)) |
| `form` | `writes` | `facts`, `problems` ([Forms](#forms)) |
| `invoke` | `node`, `action`, `arguments` | `sequence`, `results` ([Actions](#actions)) |
| `action_form` | `node`, `action`, `arguments` | `arguments`, `problems` ([Forms](#forms)) |
| `log` | `search`, or any of `from`, `to`, `account`, `node`, `refused` and `limit` | `entries`, `search`, `removed` ([Audit](strom_audit.md#reading-the-log)) |
| `renew` | None | `token`, `expires_in` (G4) |
| `cancel` | `request` | Only `id` |
| `ping` | None | Only `id` |

An answer holds the fields of its operation next to the `id`, as in `{"id": 17, "sequence": 1048577}`, or a refusal ([Refusals](#refusals)).

`cancel` asks the Gateway to cancel the request whose `id` is `request`. If that request's commit has not started, the request is refused with `Strom.Cancelled`; otherwise it completes and is answered as usual. A `cancel` for a request that has been answered, or was never sent, changes nothing. `ping` lets a client detect a dead connection, because browsers cannot send WebSocket ping frames (G11).

### Values objects

A **values object** is the JSON of the kernel's `Values`: what a new node is given, the arguments and results of an action, and the payload of a signal. It has one member for each property, named by the property's name:

| Shape of the property | Member |
|---|---|
| `Property<T>` | The value (W7) |
| `Ref` | The id of the node that it refers to |
| `Map<T>` | An object of keys and values |
| `Refs` | An array of the ids of the nodes that it refers to, in their order |
| `Refs<T>` | An object of ids and values |

In what a client sends, a member that is `null` means that the property holds nothing, and a property that is left out gets its initial value (F3, C2). In what the Gateway sends, a property that holds nothing is left out.

### Writing

`write` performs its `writes` in one scope for the connection's account and commits them (S1 to S5), as `DoAsync` does: on a `Conflict`, the kernel performs them again, up to four times. Each write is an object whose member `do` names the operation:

| `do` | Fields | In the kernel |
|---|---|---|
| `create` | `type`, `parent`; `node`, the id of the new node; `values` (optional), a values object | `Create` (N1) |
| `set` | `node`, `property`, `value`; `null` empties the cell | `Set`, `Clear` |
| `put` | `node`, `property`, `key`; `value` for a `Map` and a `Refs<T>`; `before` or `after` (optional) for a `Refs` | `Put` |
| `remove` | `node`, `property`, `key` | `Remove` |
| `delete` | `node` | `Delete` (N4) |
| `expect` | `node`, `property`, `value`; `key` for an element | `Expect` |
| `expect_nothing` | `node`, `property` | `ExpectNothing` |

In a `Refs` or a `Refs<T>`, `key` is the id of the node to put or remove. A `put` to a `Refs` without `before` or `after` puts the node at the end, and a `put` of a node that the list already contains moves it. The `value` of `expect` is what the client saw: the JSON that its copy holds for the cell (W11), or `null` if the cell holds nothing. For an element of a `Refs`, the `value` is `true` if the list contains the node and `false` if it does not, and the order is not compared. `expect_nothing` expects the property to hold no value and no element.

The client chooses the id of every node it creates. If the client sends a request again after a lost connection, and the first attempt had committed, the kernel refuses the creation with a `Conflict` that names the id (N1).

### Forms

`form` performs the same writes in a scope that never commits. Its answer holds the `facts` of the nodes that the writes create, their initial values included, as the account reads them and in the form of change messages (G6), and the `problems` for which a commit would be refused now (`Problems()`), each as in a refusal.

`action_form` returns the `arguments` that a form for the action shows, as a values object with the initial values included, and the `problems` of those arguments, without invoking the action (`engine.FormOf`). Where the account cannot invoke the action on the node at all (C1), `action_form` is refused as `invoke` would be.

### Actions

`invoke` invokes an action on a node for the connection's account (C1 to C3). Its `arguments` and the answer's `results` are values objects. The answer's `sequence` is the number of the action's commit, or that of the last commit if the handler neither wrote nor sent a signal.

### Refusals

A refusal lists the problems that the kernel reports, in the kernel's order ([Errors](strom_core_reference.md#errors)):

```json
{"id": 18,
 "refused": [{"why": "invalid", "name": "Strom.Required", "text": "Cctv.Host is needed.", "node": "9uWm4pJLbwV2FUbnYtaFPv", "property": "Cctv.Host"}],
 "retry_after": null}
```

| Field | Holds |
|---|---|
| `why` | The reason: `not_found`, `forbidden`, `invalid`, `conflict` or `not_now`, as the kernel's `Why`, or one of the Gateway's own below |
| `name` | The name for translation (W3) |
| `text` | The text in English |
| `node`, `property` | What the problem concerns, or `null` |
| `retry_after` | For `Strom.Throttled` and `Strom.Busy` (L5, L6): the number of whole seconds, rounded up, after which another attempt can succeed. Otherwise `null`. |

The body of a refused `POST /sign-in` has the same members, without `id`. The Gateway refuses some requests itself, with these problems:

| `why` | `name` | When |
|---|---|---|
| `malformed` | `Strom.Malformed` | The request breaks the protocol: an unknown `op`; a field that is missing, unknown, given twice or of the wrong form; a request before `hello`, or a second `hello` |
| `invalid` | `Strom.TooMany` | The request has more writes than G10 allows |
| `invalid` | `Strom.NoSearch` | A `log` request names a search that the connection does not have ([Audit](strom_audit.md), E9) |
| `cancelled` | `Strom.Cancelled` | The request was cancelled before its commit started |
| `not_now` | `Strom.TooManyRequests` | Too many requests are waiting on the connection (G10) |
| `failed` | `Strom.Failed` | A handler failed, or the store failed to store the commit ([Persistence](strom_persistence.md)). Only the server's log contains the details. |

The Gateway cannot answer a message that is binary, is not valid JSON, has no `id` of the form that G7 requires, or has the `id` of a request that has not been answered, because its answer could not be distinguished from another. The Gateway closes such a connection with 4400.

---

## Names and values from clients

**G9.** The Gateway resolves every name in a request through the declarations of the loaded modules, and passes every value to the kernel as JSON, which the kernel deserializes as the declared type and serializes again (W9). Both are strict. The kernel refuses a value (`Invalid`, `Strom.NoValue`) that is not of the declared type, has a member that its type does not declare, or has a member twice. A name that the loaded modules do not declare where the request uses it, such as a property that the node's type lacks, is refused as the kernel refuses it in its API: `Strom.NoType`, `Strom.NoProperty` or `Strom.NoAction` (`Invalid`). The Gateway parses the fields of a request just as strictly: a field that the protocol does not define, or a field given twice, makes the request malformed.

### What follows

- **A misspelled member is refused, not lost.** The kernel still deserializes stored values leniently (the settings under W10), so that different versions of a module read each other's values. Only what clients send is deserialized strictly.
- **A client built for a newer version of a module** cannot send a member that the server's version does not declare. The refusal names the property.
- **Names are compared exactly** (W1). `cctv.host` is not `Cctv.Host`, and is refused.
- **The kernel's public entry point is strict.** Members of `Scope`, `Reader` and `Engine` accept names and JSON in place of declarations and values, and refuse what G9 refuses ([core](strom_core_reference.md#what-a-client-can-do)). The kernel still deserializes stored values leniently.

---

## Limits

**G10.** The Gateway limits what each connection can hold and cost. Beyond a limit, it refuses the request, closes the connection, or forgets a search:

| Limit | Default | Beyond it |
|---|---|---|
| Size of a message from the client | 16 MiB | The connection is closed (1009). |
| Writes in one `write` or `form` | 10 000 | The request is refused (`Strom.TooMany`). |
| Requests running | 64 | Further requests wait, in the order in which they arrived. `cancel` and `ping` are handled at once and do not count. |
| Requests waiting | 1 024, with 64 MiB of messages in total | The request is refused at once (`Strom.TooManyRequests`). |
| Answers not yet sent | 64 MiB | The connection is closed (1008). |
| Open searches of the audit log | 16 | The search that was used least recently is forgotten ([Audit](strom_audit.md), E9). |
| Connections of one account | 100 | The new connection is closed after its `hello` (4429). |

The defaults are settings of the Gateway. A change message has no limit of its own: it is as large as the difference that it carries (G6), and it does not count among the answers not yet sent.

### What follows

- **The Gateway never stops reading a connection.** It reads and handles `ping` and `cancel` while 64 requests run, so a busy connection is not taken for a dead one, and a long request can still be cancelled. A request beyond the limits is refused rather than left unread.
- **Limits in bytes bound memory where counts cannot.** 1 024 waiting messages of 16 MiB each would take 16 GiB, hence the limit of 64 MiB on waiting messages together.
- **A client that sends requests but does not read their answers** is disconnected once 64 MiB of answers are waiting for it. Change messages never wait (G6), so a client that reads them slowly only receives fewer of them.

---

## Losing a connection

**G11.** A lost connection cannot be resumed. A client that connects again authenticates again, and the first change message on the new connection holds the account's whole view and replaces the client's copy. Of the requests that were running or waiting on the lost connection, the Gateway cancels those whose commit has not started, as `cancel` does, and lets the others complete. It sends no answers.

The Gateway sends a WebSocket ping frame on each connection every 15 seconds. When nothing has arrived on a connection for 45 seconds, neither a message nor a pong frame, the Gateway aborts the connection without a close frame. A client detects a dead connection by sending `ping` every 15 seconds and expecting the answer.

| Close code | When |
|---|---|
| 1001 | The server stops. The Gateway first cancels the requests that are running or waiting, as `cancel` does, and sends their answers. |
| 1008 | More than 64 MiB of answers are waiting to be sent (G10). |
| 1009 | A message from the client is larger than 16 MiB (G10). |
| 4400 | A message cannot be answered ([Refusals](#refusals)); `hello` names a protocol version that the Gateway does not accept; or no `hello` arrived within 30 seconds of the upgrade (G3). |
| 4401 | The token is not valid, or is no longer valid (G3). |
| 4429 | The account already has 100 connections (G10). |

Once the Gateway has decided to close a connection, it still reads the messages that arrive, but neither handles nor answers them. It sends its close frame after the answers that G3 requires. If the connection has not closed 10 seconds after the decision, the Gateway aborts it, and an answer that is still owed is lost, as on a lost connection. With 1008, the Gateway drops the answers that are waiting to be sent, because the client does not read them. A client that closes the connection itself is treated as one that lost it: the Gateway sends nothing more, and answers the client's close frame with 1000.

### What follows

- **The Gateway holds nothing for a client that is gone,** and needs no acknowledgements. A commit's number matters only within one connection, so a restart of the server needs no handling of its own, although after a restart the server reuses the numbers of commits that stored nothing (Persistence's open question 1).
- **Connecting again costs one first message:** 7.7 MB of JSON, or 0.85 MB compressed, for an account that may do everything in the example world (G6).
- **A client does not know the outcome of a request that got no answer:** it may have committed. A client that sends the request again relies on the core's recipe: a creation with the same id is refused with a `Conflict` that names the id, and an edit with `expect` is refused if it has been made already.

---

## Records

**G12.** The Gateway makes a **record** for the audit log of each `write` and `invoke` request that it passes to the kernel, including refused ones, except for the invocations of actions that are declared with `Audit = false` ([Audit](strom_audit.md), E2), and of each `log` request that does not continue a search (E9). A record has a random id, which the kernel passes to the store with the commit that the request makes. It holds the times at which the request arrived and ended, the connection's account, the client's IP address (G2), the request with every secret, and every value of a property that no loaded module declares, replaced by `true`, and, if the request was refused, the `why` and `name` of the refusal. It holds at most 64 KiB of a request that committed or whose handler ran, and at most 4 KiB of any other, so that no one can fill the audit log with requests that they have no permission for. The Gateway shortens a larger request by replacing its largest strings and numbers, one after another, with the sizes in bytes of their JSON as it arrived, until it fits. If it still does not fit, the record holds only the size of the request.

### What follows

- **Every write that a client attempts is in the audit log,** with the address it came from. A committed write has two records, that of its request and that of its commit, which holds everything that the commit changed (P4). A reader of the log receives them as one entry (E5).
- **Following, forms and descriptions are not recorded,** because they do nothing outside the connection. Requests that never reach the kernel are not recorded either: malformed ones, and those refused by the limits.
- **A record is not a commit.** The Gateway passes each record to a function in its settings, as Sign-in does (L7). `Strom.Hosting` passes them to the store. [Audit](strom_audit.md) specifies how they are stored, for how long, and who reads them.
- **No secret reaches the audit log.** A secret in a write or an argument is recorded as `true`, which is all that accounts read of it (V3).

---

## Strom.Client

`Strom.Client` gives .NET applications one object for each connection, with a copy that reads like a view, and with writes, forms and invocations. It needs no declarations of any module: on each connection, it requests the [description](strom_type_descriptions.md) of what the server's modules declare, and builds the schema of its copy from it.

An application that is written for particular modules can use their declarations, which give each name its .NET type:

```csharp
var server = new StromServer(new Uri("https://strom.example.com/"));
SignedIn signedIn = await StromClient.SignInAsync(server, login, password);           // POST /sign-in
await using var connection = await StromClient.ConnectAsync(server, signedIn.Token);  // GET /connect, hello, describe, and the first change message
foreach (var node in connection.Copy.Get(ambit).Children)
    Show(node.Get(Core.Name), node.Get(Cctv.State));

await connection.WriteAsync(w =>
{
    w.Expect(recorder, Cctv.Host, "10.0.0.8");   // what the user saw when they decided
    w.Set(recorder, Cctv.Host, "10.0.0.9");
});
Answer answer = await connection.InvokeAsync(recorder, Cctv.Identify);
```

A generic application uses names and JSON instead:

```csharp
Schema schema = connection.Copy.Schema;                              // what the server's modules declare
foreach (var node in connection.Copy.OfType("Cctv.Recorder"))
    foreach (var fact in node.Facts())                               // a property, the key of an element, and JSON
        Show(schema.FindProperty(fact.Property)?.DisplayName, fact.Key, fact.Json);

await connection.WriteAsync(w => w.Set(recorder, "Cctv.Host", "\"10.0.0.9\""));
Answer answer = await connection.InvokeAsync(recorder, "Cctv.Identify", arguments: null);
string results = answer.Results.ToJson();
```

- **`ConnectAsync` completes** once the copy has applied the first change message, so the copy holds the account's whole view from the start (G5). A change message that arrives before the description waits for it.
- **The copy** applies change messages in their order, and raises `Changed` after each one. It is read, and searched, like a view: `Get`, `Children`, `OfType`, `Where`.
- **The schema** belongs to the copy. Each connection has the description of the server as it is then, so after the server has been restarted with another module, the new copy also shows the nodes of that module. If the library cannot read the description, `ConnectAsync` fails, and a connection that is connecting again stops.
- **Writes, forms and invocations** accept names and JSON wherever they accept declarations and .NET values, as the kernel does ([core](strom_core_reference.md#what-a-client-can-do)). The library does not send text that is not a single JSON value: the call fails with an `ArgumentException`.
- **The library does not compare an application's declarations with the description.** What the server does not declare reads as if there were nothing, and so does a value that the application's type cannot hold. The server refuses to write either (G9).
- **The task of a request** completes after the copy has applied every change message that arrived before the answer (G8).
- **The audit log** is read page by page with `ReadLogAsync` ([Audit](strom_audit.md#reading-the-log)).
- **Tokens** are renewed halfway through the time that `expires_in` gives them, counted from the answer to `hello` or to the last `renew` (G4).
- **A lost connection is noticed** through `ping`: the library sends one every 15 seconds, and treats the connection as lost if the answer has not arrived 15 seconds later (G11).
- **After a lost connection,** the library connects again with the same token, and requests the description again. It retains the old copy until the first change message on the new connection arrives, and then replaces it (G11). Requests that were running or waiting fail with `ConnectionLost`, which says that their outcome is unknown; the library never sends them again by itself. Requests that the application makes meanwhile wait for the new connection. After close code 4401, it raises `SignInAgain` and stops, because only the application has the password.

---

## Testing the laws

| Test | Checks |
|---|---|
| Clients maintain copies while random commits change the world and the accounts' access, over connections that are slow at random. | After each change message, the copy is the account's view at the message's commit (G5, G6) |
| Clients send requests right after `hello`, before the first change message. | The first change message comes after the answer to `hello` and before every answer that names a commit (G5, G8) |
| Clients write and invoke, also where a commit makes no difference to their copies, and read their copies when the answers arrive. | The copy has reached the commit that the answer names, and every answer arrives (G8) |
| Requests with unknown fields, unknown or repeated members in values, misspelled names, and values of the wrong type. | Each is refused as G9 says, and nothing is written |
| Tokens expire, and passwords are set and changed, accounts disabled and deleted, while connections are open. | Each affected connection is closed with 4401 after the answers that it was owed, and no other connection is closed (G3) |
| `hello` with every protocol version, and connections that send no `hello`. | The versions that G3 accepts are used; the others, and 30 seconds without `hello`, close the connection with 4400 |
| Connections drop at random moments while requests run, and the clients connect again. | Each new copy is the view, and each request committed as a whole or not at all (G11) |
| Applications that have no declarations read, write, ask for forms and invoke with names and JSON. | The copy is the view, and what they write and receive is what an application with declarations writes and receives |
| A server is restarted with another module while a client is connected. | The new copy has the new schema, and shows the nodes of that module |
| A server sends change messages before the description, refuses to send the description, or sends one that cannot be read. | The change messages wait for the description. In the other two cases, `ConnectAsync` fails, and a connection that is connecting again stops |
| Applications give text that is not JSON, or that would add fields to the request. | Nothing is sent |
| Connections are closed while requests run and messages arrive, and clients close connections themselves. | The answers that G3 requires come before the close frame, within 10 seconds; what arrives after the decision is not handled; after a client's close frame, the Gateway sends only its reply, 1000 (G11) |
| Requests beyond each limit; a client that does not read its answers. | They are refused, or the connection is closed, as G10 says, and `ping` and `cancel` are still handled. After 1008, no answer is sent that waited or came later (G11) |
| Writes and invocations, refused and committed, with secrets, and with requests larger than 4 KiB and 64 KiB; forms, refused and not. | Each write and invocation has one record, with the address, no secret, and no more of the request than G12 allows, except for the invocations of actions with `Audit = false`, which have none; nor has a form. The store is told the id of the record with the commit |
| Connections through trusted and untrusted proxies, with `X-Forwarded-For`, and over plain HTTP. | The client's address is the one that G2 defines, and plain HTTP is served only to trusted proxies (G1) |
| Sign-ins of every kind that L2, L5 and L6 distinguish, through `POST /sign-in`. | The statuses and bodies in the table under G1 |
| First messages in the example world are measured. | Their sizes are within 15 % of what this document states, and their times at most three times |
| Statements are removed from the Gateway's code, one at a time (mutation testing). | At least one test fails for each, except for statements that guard against conditions that no test here can produce |

---

## Decisions

All of these decisions are confirmed (2026-12-08), the row on one copy for each connection was changed and confirmed again (2026-12-10), and the row on the schema of `Strom.Client` was added and confirmed later (2026-12-19). Those that keep a decision of Strom 4 say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **A lost connection is not resumed: the client receives its copy anew** (G11). This answers the core's open question 3, and Persistence's open question 1. | The Gateway holds nothing for clients that are gone, and needs no acknowledgements. Commit numbers need no meaning beyond one connection, so a restart needs no handling of its own. | Every reconnect sends the whole copy again: 7.7 MB of JSON, or 0.85 MB compressed, for an account that may do everything in the example world. Resuming from a commit would need followers retained for a while after their connections are lost, acknowledgements, and an id for each run of the server. |
| **What clients send is deserialized strictly** (G9), as in Strom 4. The kernel still deserializes stored values leniently. | A misspelled member is refused instead of silently lost. | A client built for a newer version of a module cannot send members that an older server lacks. |
| **One copy for each connection, of the account's whole view** (G5), as the core's D1 decides. On 2026-12-08 the copy was made of parts that the client chose, each with its own depth and properties. | No `follow` and no `search`: a client shows and searches its copy. After a lost connection, the client only connects again, with no parts to remember or to have refused. An answer waits for one copy only. | Every connection receives the whole view first, and every change to it: the costs are in the core's Decisions. Letting clients choose again would bring back `follow`, its limits, and the parts that a client follows again after a lost connection. |
| **One WebSocket per client, carrying JSON text messages,** as in Strom 4. | Either side sends when it needs to, browsers support it, and one ordered stream carries both change messages and answers (G8). | Proxies must let WebSockets through. A binary encoding would save bytes, but messages could no longer be read in logs and tools. |
| **The token travels in `hello`** (G3), not in a header or the URL. Strom 4 read it from the `Authorization` header, or from the query string for browsers. | Browsers cannot set headers on a WebSocket, and URLs end up in logs. | The Gateway accepts upgrades before it knows who opens them, and closes those that send no `hello` within 30 seconds. |
| **A connection lasts only as long as its token is valid** (G3), including the connection that changed its own password. Strom 4 gave that connection a new token. | One rule, and no action that the Gateway treats specially. | A client that changes its password connects again and receives its copy anew. |
| **No queue of change messages** (G6). Strom 4 queued events, and sent `resync` when the queue overflowed. | The memory of a connection stays bounded without dropping anything, and a slow client receives the latest state. | A client never sees the states in between. What must not be missed is therefore a fact (core). |
| **A client chooses the id of every node it creates** (`create` requires `node`). | A creation that is sent again is recognized by its id (N1). | Every client generates random ids (W6). |
| **`expires_in` and `retry_after` count whole seconds,** as in Strom 4. | They count from when the answer arrives, so the clocks of client and server need not agree. | A client that needs a point in time adds the seconds to its own clock. |
| **Records of writes and invocations** (G12), with at most 64 KiB of a request that committed or whose handler ran, and 4 KiB of any other, as in Strom 4. | The record of a commit holds everything that it changed (P4). The record of the request adds who asked, from where, with which arguments, and the refusals. | A large request is recorded only in part. |
| **Compression, except for messages that carry a token** (G3). | A first message becomes eight to nine times smaller. A token that never passes through the compressor cannot be inferred from the sizes of compressed messages. | CPU time on both sides. |
| **`Strom.Client` takes its schema from the description,** for every application. The modules' declarations are optional. Until 2026-12-19, every application loaded them, and the library took its schema from them. | The copy shows everything that the account sees. A client that takes its schema from declarations of its own does not show the nodes of types that the server has gained since, and nothing tells it so. One library serves both generic applications and those written for particular modules. | One more request on each connection, whose answer takes 1.2 KB compressed for Strom and the core's `Cctv` module. An application notices only when it runs that the server lacks one of its declarations, as before. Removing the typed names as well would save little, and an application written for a module would have to repeat the module's names and types. |
| **Limits for each connection:** those of Strom 4, and a limit on the writes in one request (G10). | Memory and time stay bounded, and a busy connection is never taken for a dead one. | All are settings. |

---

## Open questions

1. **Many followers of the same thing** (the core's open question 4): whether connections whose accounts may do the same share the work of computing change messages. Every connection of one account now follows the same view, so sharing would save the most there. The protocol does not depend on the answer.

---

## Not in this document

| What | Where |
|---|---|
| What the answer to `describe` holds, and what a client does with it | [Type descriptions](strom_type_descriptions.md) |
| What the operation `log` finds, and for whom; where records are stored, and for how long | [Audit](strom_audit.md) |
| TLS certificates and ports, the origins from which browsers may call the endpoints, a limit on all connections together, and the order in which the server starts and stops | [Running a server](strom_running.md) |
| Passwords, tokens, sessions, and the counts of failures | [Sign-in](strom_sign_in.md) |

---

## Where Strom 4's gateway went

| Strom 4 | Strom 5 |
|---|---|
| `POST /login` | `POST /sign-in` (G1) |
| `GET /health` | The same |
| `GET /ws`, with the token in the `Authorization` header or the `access_token` query parameter | `GET /connect`, with the token in `hello` (G3) |
| `hello` with the protocol version, answered with the user's id and name | `hello` with the protocol version and the token, answered with the account's id and when the token expires; the client reads the name by following its account (G3) |
| No `hello` within 30 seconds closes the connection | The same (G3) |
| Request ids: integers, or strings of 1 to 64 characters | Integers (G7) |
| `getNode`, `getNodes`, `getChildren` with pages, `getProperties` | The copy of the whole view (G5) |
| `subscribe`, `unsubscribe`, events, `PropertiesChanged` | Change messages (G5, G6) |
| `resync`, the queue of events, "Reads and events" | None: a change message is the difference from the copy (D1) |
| `setProperties` with `expectedVersion` | `write`, with `expect` |
| `invoke`, `getActionDefaults` | `invoke`, `action_form` |
| `getTypes` | `describe` ([Type descriptions](strom_type_descriptions.md)) |
| `changePassword`, which gave its connection a new token; `endSessions` | The action `Strom.ChangePassword`, after which the Gateway closes the account's connections (G3) |
| `renewToken` | `renew` (G4) |
| `cancel`, `ping`, keepalive | The same (G7, G11) |
| `NodeError`, with codes and details | Refusals, with problems ([Refusals](#refusals)) |
| `Strom.Error.Protocol` | `Strom.Malformed` |
| Limits for each connection; 100 connections per user | The same, with a limit on the writes in one request (G10) |
| Close codes 1001, 1008, 1009, 4400, 4401, 4429 | The same (G11) |
| Reconnecting: `hello`, subscribing again, reloading | `hello`; the first change message holds everything (G11) |
| Audit records of action calls and `setProperties`, with up to 64 KiB of the parameters, and 4 KiB for calls refused before their handler ran | Records of `write` and `invoke`, with the same limits (G12) |
| The client's address from `X-Forwarded-For` behind trusted proxies | The same (G2) |
| `Strom.Client` | The same, with a copy, and always with the description ([Strom.Client](#stromclient)) |
