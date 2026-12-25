![image](logo.svg)

# Nodi: core reference

## What this is

**Nodi** (Latin for "nodes") is a .NET framework for systems that are modelled as a tree of typed nodes. In the `Cctv` example module, an ambit such as a site contains recorders, and each recorder contains channels. This document specifies the **core** of Nodi: what data the world holds, who can see it, how it changes, and how each change reaches the clients and services that follow it. Separate documents cover how names, ids and values are serialized, sign-in, the network protocol, persistence and the audit log. They build on the core, and any change that one of them requires in the core is specified in this document (see [Not in the core](#not-in-the-core)).

The core has seven parts, each with a single behaviour. Most of what a system of this kind needs follows from these seven, without rules of its own:

| Part | Its behaviour |
|---|---|
| [Fact](#facts) | The value of one property of one node. The core holds nothing else. |
| [Node](#nodes) | Exists as long as everything it depends on exists. A node that does not exist is not there for anyone. |
| [View](#views) | The world as one account sees it. What the account does not see is not there for that account. |
| [Rule](#rules) | Computes how badly it is broken on a node. No commit makes it worse. |
| [Scope](#scopes) | Reads one world and adds its own writes on top of it. Its commit is refused if anything it has read has changed since then. |
| [Follower](#followers) | Computes the difference between what its messages have described so far and what there is now. |
| [Role](#roles-and-accounts) | Grants its permissions on its nodes and on everything under them. No account changes a role or an account that can do more than it can. |

### How a change travels

1. A client sends the writes it wants to make, together with the values that its user saw when deciding on them.
2. The server performs the writes in a scope that acts for the client's account, and commits the scope.
3. The commit is refused if something the scope has read has changed, if the account is not allowed to make one of the writes, or if a rule would be worse than before. A refused commit leaves nothing behind.
4. The facts to be stored are written to disk. Only then does the new world become current, for everyone at the same moment.
5. Every follower whose view has changed produces a change message with the difference. The follower of the client that made the change is among them.
6. The client receives its answer once its copy has reached that commit.

### How to read it

- **The numbered statements** (F1, N2, ...) **are the laws of the core.** The text and tables around them define the terms and settings that the laws use. The items under *What follows* are consequences of the laws, written down so that readers do not have to derive them. Where a consequence seems to contradict a law, the law is right. [Recipes](#recipes) show how the parts are combined.
- The code shows the core as a module sees it, in the API of the kernel in `Nodi`. The laws change only after this document has changed.
- `Cctv` is an example module, not part of the core. Nodi's own descriptors are members of the class `Core`: `Core.Ambit` is the type `Nodi.Ambit`. (The class is not called `Nodi`, because a class in the namespace `Nodi` should not have the same name as the namespace.)
- **Whoever reads** (or writes) is either an account, which acts through its view, or the server.

---

## Facts

**F1.** Everything the core holds is a **fact**: the value in a **cell**. A cell is a property of a node, or one element of a property that holds several elements. All the facts at one moment form a **world**.

**F2.** Only a **commit** creates a new world. Commits are numbered. Writing the value that a cell already holds changes nothing.

**F3.** A property that has never been written receives its **initial value**, both when the node is created and whenever the server starts. From then on, the initial value is a fact like any other. A formula that computes it reads what the creator of the node sees; at startup, it reads everything.

**F4.** The facts of a `Memory` property, and the nodes of a `Memory` type, do not survive a restart.

### Properties

A property is declared by a descriptor. Its shape determines what it holds:

| Shape | Holds | Cells |
|---|---|---|
| `Property<T>` | One value | One |
| `Map<T>` | Values by key; a key is a string of 1 to 255 characters | One for each key |
| `Ref` | A reference to one node | One |
| `Refs` | An ordered list of references to nodes, each node at most once | One for each node, holding the node's **rank**, a string. Between any two ranks there is always another. |
| `Refs<T>` | References to nodes, each with its own value instead of a rank, such as a position | One for each node |

Its settings specify everything else:

| Setting | For | Meaning | Default |
|---|---|---|---|
| `Read`, `Write` | All | The permission that reads it, and the one that writes it. No other permission does. | The type's `Read` and `Manage` |
| `Initial`, `InitialFrom` | `Property<T>`, `Ref` | The initial value: a constant, or a value computed from the node. In that computation, `node.Old<T>(name)` reads what the node holds in a property that its type no longer declares. | None |
| `Memory` | All | F4 | It is stored |
| `Required` | All | A [rule](#rules): the property is not empty. A property is empty if it holds nothing, a string or secret without characters, or an array without elements. A property that holds several elements is empty if it holds none. | Not required |
| `Min`, `Max`, `MaxLength`, `Pattern`, `Choices` | `Property<T>`, `Map<T>`, `Refs<T>` | Rules about each value | None |
| `MaxCount` | All that hold several elements | A rule: it holds no more elements than this | 10 000 |
| `MaxSize`, `Accept` | Properties that hold files | Rules about each value: the largest size of the file in bytes, and the media types that it can have ([Files](nodi_files.md), B2) | 16 MiB, and every media type |
| `AuditDownloads` | Properties that hold files | Whether each download from the property is recorded in the audit log ([Files](nodi_files.md), B9) | No |
| `To` | References | The types of the nodes it can refer to | Any |
| `Needs` | References | The permission that a writer needs on a node in order to refer to it | `Anyone`: the writer sees the node |
| `Essential` | `Ref` | The node cannot exist without the node it refers to (N2) | No |

Several types can share a property, and each type can give it its own settings: `Core.Name with { InitialFrom = ... }`. The name, the shape and the value type stay the same.

```csharp
public static readonly Property<string> Host     = new("Cctv.Host")     { Required = true, MaxLength = 255 };
public static readonly Property<int>    Port     = new("Cctv.Port")     { Initial = 8000, Min = 1, Max = 65535 };
public static readonly Property<Secret> Password = new("Cctv.Password") { Read = Management };
public static readonly Property<string> Firmware = new("Cctv.Firmware") { Write = Permission.Nobody };   // only the server
public static readonly Refs             Channels = new("Cctv.Channels") { To = () => [Channel] };
```

### Values

- A value is a string, a `bool`, a number, a date, a time, a duration, an enum member, a `Uuid`, a `Secret`, or a record or immutable array composed of these types that contains no secret. Values are immutable. Two values are equal if their JSON texts are equal, and the JSON text of a value is at most 64 KiB.
- Only `Ref`, `Refs` and `Refs<T>` refer to nodes. A `Uuid` in a value is just a value: Nodi does not treat it as the id of a node.
- A value can also be a `FileRef`, which names a file, such as a picture. The bytes of the file are not in the world: the store holds them, and clients upload and download them separately ([Files](nodi_files.md)). A `FileRef` is never inside a record or an array, and nodes cannot be looked up by it. Whoever writes one names only a file that is there for them (B5).
- A stored value that the declared type can no longer represent, such as an enum member that has been removed from the enum, reads as if there were none.
- Nodes can be looked up by the values they hold, without declaring an index. `Where(Host, "10.0.0.8")` finds the nodes with exactly this value, `Where(Core.Tags, "Entrance")` those with this key, and `Where(Channels, id)` those that refer to this node. Secrets, records, arrays and the values of a map cannot be looked up, and an attempt to do so is refused (`Invalid`).

### What follows

- **Edits to different cells never conflict.** Every property, every tag and every member of a list is a separate cell.
- **A new property needs no migration.** When the server first starts with the property, every node receives its initial value, which can be computed from what an older property held.
- **A new default changes no existing node,** because each node already holds the value it was given.
- **A cleared property stays cleared.** Clearing writes the fact that there is no value, which is different from a property that has never been written.
- **An older version of a module does no harm.** It ignores the facts of properties that it does not declare, and those facts are available again when the newer version is loaded.

---

## Nodes

**N1.** A node has an **id**, a **type** and a **parent** from the moment it is created, and none of them ever changes. The id is a random `Uuid`, which the creator of the node can choose. An id that is already taken, even by a node that is not there, is refused (`Conflict`). Only the **root** has no parent, and its id is the same on every server. No node is more than 100 levels below the root.

**N2.** A node **exists** as long as everything it depends on exists: its type (that is, the type's module is loaded), a parent of a type that the node may be under, and the nodes that its `Essential` references refer to. Nodes that depend only on each other keep each other in existence. The root always exists.

**N3.** A node that does not exist is **not there**, not even for the server: no one reads it, finds it, writes it, refers to it or sends a signal on it, and no rule is checked on it. Its facts remain, so once it exists again, it is as it was.

**N4.** **Deleting** a node permanently removes, in a single commit, the node, everything that cannot exist without it, and all references to the nodes it removes. A node that a commit creates exists after the commit. An essential reference cannot be cleared, and can be changed only to a node that exists. The root cannot be deleted.

**N5.** Whoever writes a reference refers only to a node that is there for them, whose type is in `To`, and on which they hold `Needs`. A reference to a node that is not there for a reader, or whose type is not in `To`, is not there for that reader either: the reader does not read it, and removing it changes nothing. The reference is there again once the node is. Writing another node into a `Ref` replaces what it held, whether or not they see it.

**N6.** An administrator can have what a module that is not loaded has left behind permanently removed: the module's nodes, as a delete removes them, and its properties on other nodes. This changes nothing that anyone sees.

In addition to the properties of their types, all nodes have `Nodi.Type` and `Nodi.Parent`. Whoever sees a node reads both.

`engine.ForgetAsync(module)` removes what a module has left behind. It is refused while the module is loaded.

```
root
├── boss, administrators          Nodi.Account, Nodi.Role
└── Region North                  Nodi.Ambit
    ├── tom, technicians
    └── Site A                    Nodi.Ambit
        ├── olga, operators
        ├── Recorder 1            Cctv.Recorder
        │   ├── Channel 1         Cctv.Channel
        │   └── Channel 2
        └── Entrances             Cctv.Group, which refers to channels 2 and 1, in this order
```

### Reading

Everything is in memory, so reading is an ordinary method call. A scope reads as shown below, and so do `engine.Read()`, which returns the current world, and `engine.Read(account)`, which returns an account's view of it.

```csharp
Node recorder = reader.Get(id);                       // Find(id) returns null where Get refuses with NotFound
string? host = recorder.Get(Host);                    // null: there is none, or none for whoever reads
Tag? tag = recorder.Get(Core.Tags).GetValueOrDefault("Entrance");
IReadOnlyList<Uuid> ids = group.Get(Channels);        // in the order of their ranks
IEnumerable<Node> channels = group.Targets(Channels); // the same as nodes
Node? shown = tile.Target(Shown);
Node? ambit = recorder.Parent;
IEnumerable<Node> children = recorder.Children;       // in no particular order
IEnumerable<Node> recorders = reader.OfType(Recorder);
long sequence = reader.Sequence;                      // the number of the commit that it reads
IReadOnlyList<Fact> facts = recorder.Facts();         // its type, parent, Nodi.May and what the reader reads, as a message carries them
```

### What follows

- **What happens to a reference when its target is deleted** depends on how the reference is declared:

  | Declared as | The target is deleted |
  |---|---|
  | `Ref`, `Refs` | The target is removed from the reference. |
  | The same, `Required` | The delete is refused if it would leave the reference empty and the referring node is not deleted with it, because the rule would be worse than before. |
  | `Ref`, `Essential` | The referring node is deleted with it. |

- **Deleting an ambit is one write,** whatever it contains, and one entry in a follower's message. As with any change, the store is told what each removed cell held, except for secrets, so the audit log shows what was deleted.
- **A module that is not loaded needs no special rules.** Its nodes are not there, everything else continues to work, and the nodes are back when the module is loaded again. They do not protect anything either: an ambit can still be deleted, and the module's nodes in it are deleted with it.
- **The order of the writes in a commit does not matter.** A recorder can be created before or after its channels, and a tile can be deleted before or after the channel it requires.
- **A creation can be repeated** by a client that does not know whether it succeeded. The client uses the same id again, and if the first attempt succeeded, the repeat is refused with a `Conflict` that names the id. If the node has been deleted in the meantime, it is created again, because a delete leaves nothing of a node, not even its id.

---

## Views

**V1.** Everything that a client receives about the world comes through its account's **view**: what it reads, finds and follows, the results of actions, signals, and refusals. What the account does not see is not there for the account, just as in N3.

**V2.** An account **sees** an existing node if a permission that it holds there does something on the node, or on a node that may be under it. It also sees the nodes above itself, and the nodes above each node that one of its roles lists and lets it see, so that it can be shown the path there. A permission **does something** on a node if, according to the declarations of the node's type, it reads or writes one of the node's properties, invokes one of its actions, receives one of its signals, manages the node, or is needed to refer to it. `Nodi.Audit` does something on every node.

**V3.** An account reads a property of a node it sees if it holds the property's `Read` permission there. An account that holds `Nodi.Audit` on a node reads every property of it, except those whose `Read` is `Permission.Nobody`. Of a `Secret`, an account reads only whether it is set.

**V4.** The server sees everything that exists, and holds every permission everywhere. Some permissions are defined by Nodi itself:

| Permission | Who holds it |
|---|---|
| `Permission.Anyone` | Whoever sees the node |
| `Permission.Nobody` | Only the server |
| `Permission.Self` | Every account, on itself and on everything under it, and no one else: no role grants it, and `*` does not stand for it |
| `*` | Accounts whose roles list it. It stands for every permission except `Self`, including those of modules loaded later. |

**V5.** A view also states what its account may do: `node.May` is the set of permissions that the account holds on the node, among those that do something on it or create something under it.

### What follows

- **No one can tell a hidden node from one that never existed.** A request for either is refused with `NotFound`, also when the node is the target of a reference or an argument, and a search finds neither. Only someone who already knows the id of a node can learn that the id is still taken, by trying to create a node with it.
- **Commit numbers reveal that something has happened,** but not what: they count every commit, including those that change nothing the account sees. A client needs them in order to wait for its copy.
- **The path to a node reveals little:** on nodes where an account holds no permission, it reads what `Anyone` reads, usually names, tags and states.
- **Operators see no roles or accounts,** because none of their permissions does anything on them. The administrators of the server, who are accounts under the root, are seen only by those who may do something with accounts there.
- **A role whose permissions do nothing on its nodes makes nothing visible,** and neither does a role without permissions.
- **A new node needs no grants.** Every role that reaches its parent also reaches the new node.
- **Clients do not compute access.** From `May` and the declarations, a client knows which fields to open for editing, which actions to offer, and which nodes to offer for a reference: those whose type is in `To` and, if the reference has a `Needs`, whose `May` includes it. Only refusals under A3 are learned by trying.
- **A search finds a node only by what the account reads there.** No one can find the recorders whose user name is `admin` without reading user names.
- **Nodes under an account make the account visible** to those who may do something with them. Types under accounts therefore use `Permission.Self`.
- **Only the account itself acts with `Self`.** An administrator who holds `*` reads what is under another account, because `*` includes `Nodi.Audit` (V3), but cannot change it or invoke its `Self` actions there, such as `Nodi.ChangePassword`. Whoever manages the account sets its password with `Nodi.SetPassword` instead.

---

## Rules

**R1.** A **rule** belongs to a type, or to an extension of a type (M2). For a node of the type, it computes how badly it is broken there, or 0 if it holds. A rule is a pure function of the node and of what can be reached from it, and it reads everything, whoever commits. It has no access to the time, to devices or to files.

**R2.** No commit makes a rule worse on any node. What is broken when the server starts is accepted as it is.

**R3.** A refusal names each rule that would become worse, together with its node, if the account sees the node. For rules on nodes that the account does not see, the refusal says only that data the account cannot see are in the way. If that is all it says, the refusal is a `Conflict`.

```csharp
public static readonly Rule OwnHost = new("Cctv.OwnHost", "has a host and port of its own", n =>
    n.Where(Host, n.Get(Host)).Count(o => o.Id != n.Id && o.Parent == n.Parent && o.Get(Port) == n.Get(Port)));
```

### What follows

- **No one specifies when a rule is checked.** The kernel records what a rule has read, and checks the rule again when any of that changes, wherever the change is made: on the other recorder, on the parent, or on a node that is deleted.
- **`Required` and the limits are rules,** and apply to every writer, including the server.
- **Adding a rule that existing data break does not block anyone's work.** Unrelated edits continue, and the data can be repaired, but not made worse.
- **A rule sees the result of a commit,** not its individual steps, and nothing of the world before the commit. Anything that depends on the old value, such as a transition from one state to another, is an action (see [Recipes](#recipes)).
- **A refusal can reveal something about hidden data,** because rules read everything: whoever tries a login that is taken learns that it is taken. The author of a rule controls this through what the rule reads.
- **What is broken can be listed.** `engine.Broken()` returns each rule and limit that does not hold, the node where it fails, and how badly: what startup has accepted (R2), such as what a newly added rule finds.
- **A rule is as fast as what it reads.** `OwnHost` looks up the host, so it takes the same time among ten recorders as among ten thousand. If it read all siblings instead, every sibling would be checked again, each reading all the others, whenever one of them changed.

---

## Scopes

**S1.** A **scope** reads one world, the one that was current when the scope began, with its own writes on top. Until it commits, it changes nothing.

**S2.** The scope's commit is refused with `Conflict` if anything it has read has changed since then, as its account reads it now. What the scope has only written does not count as read, and what has changed back to its earlier value does not count as changed.

**S3.** Commits happen one after another, each completely or not at all. What a commit stores is on disk before anyone sees it.

**S4.** A scope acts either for the server or for an account. A scope that acts for an account reads the account's view, and every write needs a permission on the node: the property's `Write`, or the type's `Manage` to create or delete the node. The initial values of a new node do not count as writes by its creator, and what a delete removes besides the node does not count as removed by the deleter. A scope can also act for an account **as the server**: it then sees everything and needs no permission.

**S5.** A commit is judged by what the account may do at the moment of the commit. Each node is judged as it was before the commit or, if the commit creates the node, as it is after the commit.

| A scope offers | |
|---|---|
| `Get`, `Find`, `Where`, `OfType` | Reading, including the scope's own writes |
| `Create(type, parent, values, id)` | A new node, with initial values for the properties that `values` leaves out, computed in the order of the type's properties |
| `Set`, `Clear` | One value |
| `Put`, `Remove` | One element of a map or a list. In a list, the element goes at the end, or `before:` or `after:` another element that is in the list; otherwise the result is `Conflict` |
| `Delete` | A node, with what goes with it (N4) |
| `Send(node, signal, values)` | A signal, sent if the commit succeeds (see [Actions and signals](#actions-and-signals)) |
| `Expect(node, property, seen)`, `ExpectNothing(node, property)` | `Conflict` unless the property, or one element of it, holds this value, or nothing: what a person saw when they made their decision |
| `Problems()` | The reasons for which a commit would be refused now |
| `Renew()` | A new scope with the same writes, on the current world. What was read before no longer counts, and the initial values of new nodes are computed again. |
| `CommitAsync()` | The number of the commit |

```csharp
var id = Uuid.NewRandom();
await engine.DoAsync(s =>                                        // for the server; DoAsync(work, account) for an account
{
    s.Create(Recorder, ambit, v => v.Set(Host, "10.0.0.8"), id);  // Port and Name get their initial values
    s.Create(Channel, id, v => v.Set(Core.Name, "Gate"));
});
```

`DoAsync` begins a scope, does the work and commits. On `Conflict`, it does the work again, up to four times. It is meant for work that only reads and writes nodes. Code that also communicates with a device begins a scope with `engine.Begin(...)` and uses `Renew`.

### What follows

- **An update cannot be lost,** not even by mistake. A commit that computes a value from what it has read is refused if that has changed, and `DoAsync` then computes the value again.
- **What a handler has checked still holds when it commits.** This applies to lists of children and to searches too: two handlers cannot both take the last free name.
- **What services report never makes an edit fail.** A service writes without reading, to cells that people do not edit.
- **A permission that is revoked while a handler runs makes the handler's commit fail.**
- **A request about a node that has disappeared in the meantime is refused with `NotFound`,** for the server too. Code that does not mind checks first: `if (s.Find(id) is { } node) ...`.
- **A form is a scope that never commits.** It shows the initial values of a new node, and `Problems()` reports what is wrong with it.
- **A scope holds no resources:** no lock and no connection. It does not need to be closed. The older a scope is, the more likely its commit is to be refused with `Conflict`.

---

## Followers

**D1.** A **follower** follows the whole view of an account or, for the server, the whole world. Each of its messages is the difference between the copy that its earlier messages have built and what there is now: first the nodes that are no longer there, each with everything under it in the copy, then the facts that are new, different or no longer there. After each message, the copy is therefore exactly the view at the message's commit, whatever made the difference and however many commits have passed since the previous message.

**D2.** A **signal** is delivered by every follower that holds the signal's permission on the signal's node, in a message that brings the copy to the commit that sent the signal, or to a later one. A signal is not a fact: it is part of no world, and it is not stored. When a follower falls too far behind, its next message reports that signals were missed.

```csharp
var follower = engine.Follow(account);                           // engine.Follow(null) for the server
await foreach (var change in follower.ReadAllAsync(cancelled))   // waits until something is different
    Show(change);                                                // nodes with the facts that are new, different or no longer there, and signals
```

`follower.Next()` returns the current message without waiting, or null if nothing is different. `follower.Different` is a task that completes when there may be a message, which is after the next commit. A message (`Change`) holds the number of the commit that the copy reaches with it, the nodes that are no longer there, the facts, the signals, and whether signals were missed. A `Copy` applies messages in order, and is read like a view.

### What follows

- **Reading is following once:** a follower's first message contains everything there is to see.
- **There is only one kind of message,** for edits, deletes, and permissions granted and revoked. When a user is given a role, the next message adds the nodes that the user now sees; when the user loses the role, the next message removes them; and the copy of a disabled account becomes empty. Nothing has to be loaded again.
- **No one receives, or can detect, what they may not read.** A commit that changes nothing in a view produces no message for it.
- **No queue overflows.** A client that is slow, or that wants fewer messages, receives fewer and larger ones, and skips the states in between. Information that no one may miss is therefore held as a fact, such as a counter or a time.
- **Signals are not merged the way facts are.** A follower delivers every signal whose permission it holds on the signal's node, unless it falls too far behind (D2). Something that happens often on many nodes, such as motion, is therefore better held as a `Memory` fact, which a slow client receives only in its latest state. Signals are suited to rare events.
- **A deleted node is a single entry in a message,** without the nodes that were under it. References to it elsewhere disappear in the same message.
- **Showing something needs no request.** When a user opens a node in a tree, a detail view or a search, the client reads its copy, which already holds everything the account sees. A search of the copy finds the nodes that a search on the server would find at the commit the copy has reached, because both find a node only by what the account reads there.
- **Services follow too,** for the server: they see everything, including secrets, and need no events of their own (see [Recipes](#recipes)). Every commit that changes anything produces a message for them, so a service compares what it runs with what is there, and does nothing where the two match. Their messages carry no `May`, because the server may do everything.
- **A client reads its copy the way the server reads a world,** with the same `Node` type: `Get`, `Children`, `Where`. Every reference in the copy refers to a node that is in the copy, because a reference to a node that the account does not see is not there for the account (N5).

---

## Roles and accounts

**A1.** A **role** grants each of the permissions it lists on each of the nodes it lists, and on everything under those nodes. An **account** can do what its roles grant, as long as the account is enabled; a disabled account sees nothing. Each role grants its permissions only on its own nodes: a permission of one role does not reach the nodes of another. A permission can imply other permissions of its module, which are granted with it. A role has a rule: the nodes it lists do not include roles, accounts, or nodes under them.

**A2.** Neither a role nor an account reaches beyond the node it is under. A grant on a node above that node counts as a grant on that node, and a grant anywhere else outside it has no effect.

**A3.** No account writes a role or an account that can do more than the writing account can: it writes none of its properties, does not create it, and deletes neither it nor anything that cannot exist without it. The comparison is between everything that the role or account could **ever** do, both before and after the commit, and everything that the writing account could ever do before the commit. *Ever* includes what has no effect now: the roles of a disabled account, and the permissions and nodes of modules that are not loaded. Actions that act as the server are bound by this law too; only a scope that acts for no account is not. A refusal names each such role and account that the writing account sees. For the others, it says only that data the account cannot see are in the way, as in R3.

**A4.** The root has a rule: someone can always sign in as its administrator. Such an administrator is an account directly under the root that is enabled, has a password, and has a role that grants `*` on the root.

| Type | Under | Its own properties | `Read` | `Manage` |
|---|---|---|---|---|
| `Nodi.Root` | | | `Anyone` | `Nodi.ManageAmbits` |
| `Nodi.Ambit` | Root, ambits | | `Anyone` | `Nodi.ManageAmbits` |
| `Nodi.Role` | Root, ambits | `Nodi.Nodes` (`Refs`), `Nodi.Permissions` (`Map`, by name) | `Nodi.SeeAccess` | `Nodi.ManageRoles` |
| `Nodi.Account` | Root, ambits | `Nodi.Login`, `Nodi.Password`, `Nodi.Enabled`, `Nodi.Roles` (`Refs`) | `Nodi.SeeAccess` | `Nodi.ManageAccounts` |

An **ambit** is the extent of an authority: a part of the tree with its own accounts and roles, such as a region, a site, a customer or a department. Ambits can contain other ambits.

All four types have `Nodi.Name` (required, at most 255 characters) and `Nodi.Tags` (a `Map<Tag>`: a value and a description for each name), which `Anyone` reads. `ManageRoles` and `ManageAccounts` imply `SeeAccess`, and `ManageAccess` implies both. `Nodi.Audit` is implied by none of them: whoever holds it on a node reads everything there (V3), and the [audit log](nodi_audit.md) about the node, and can do nothing else with it. Three rules apply to the login of an account: every account has one, it is in lower case (sign-in ignores case), and no other account on the server has the same login, because accounts are the only nodes that sign in. A rule also refuses a role that lists `Nodi.Self`, `Nodi.Anyone` or `Nodi.Nobody`, because no role grants them: only the account itself holds `Self`, whoever sees a node holds `Anyone`, and only the server holds `Nobody` (V4). The rule `Nodi.GrantableNodes` refuses a role that lists a role, an account, or a node under one of them (A1). Permissions on these nodes are granted on the root or on an ambit above them. `Nodi.Password` holds a hash of the password, and no account writes it: those who manage an account set the password with the action `Nodi.SetPassword`, and every account changes its own with `Nodi.ChangePassword` (`Self`), which requires the current password ([Sign-in](nodi_sign_in.md)).

### What follows

- **No one can grant what they do not have,** or take anything away from someone who has more: not with a role, a login, a password, a new account or a delete. An attacker who takes over every account they can never gains more than they started with.
- **A role of an ambit can be given to the accounts of an ambit under it,** and grants them the same permissions, in their own ambit only: for example, a region's role given to a site's accounts. Roles do not need to be copied from ambit to ambit.
- **There is no superadmin type.** An administrator of the server is an account under the root with a role that grants `*` on the root. An administrator of an ambit is the same, under the ambit.
- **Whoever manages accounts needs everything that those accounts can do.** The manager's own role therefore grants what the roles of the managed accounts grant, plus `ManageAccounts`.
- **Permissions on accounts are granted for a whole ambit,** not for individual accounts. If someone is to manage only some of the accounts in an ambit, those accounts have to be in an ambit of their own.
- **A role that listed an account before the rule `Nodi.GrantableNodes` was introduced still grants its permissions on that account,** because what is broken when the server starts is accepted (R2). Other changes to the role are accepted too. Once the account is removed from the role's nodes, it cannot be added again.
- **An auditor** holds `Nodi.Audit`: auditors see everything on their nodes and under them, read the audit log about it, and change nothing. `SeeAccess` is for those who see roles and accounts, but not everything else.
- **Whoever deletes an ambit needs everything that its roles and accounts can do,** because they are deleted with it. A technician who manages ambits but cannot do everything cannot delete an ambit that has its own administrator. Because technicians do not see accounts, the refusal tells them only that data they cannot see are in the way.
- **The first administrator** is created by the program that sets up the server ([Running a server](nodi_running.md)). Until then, the root's rule is broken, and this is accepted because the server started in that state.

---

## Actions and signals

**C1.** An account invokes an **action** on a node it sees, if it holds the action's permission there and the action's `When` holds. `When` is a list of conditions on the node's own properties, each naming the values that the property may have. The conditions are checked against what the node holds, whether or not the caller may read it.

**C2.** The arguments and results of an action, and the payload of a signal, are **properties** too, with the same shapes, limits and references. They belong to no node, so `Read` and `Write` do not apply to them. An argument that is left out receives its initial value, computed from the node on which the action is invoked. An argument can refer to a node only if the caller holds the action's permission on that node, unless the argument has its own `Needs`.

**C3.** The handler of an action has a scope that acts for the caller or, if the action specifies `AsServer`, for the caller as the server. The scope commits once, when the handler has returned results that match their declarations; results that do not match are a fault of the handler. If anything fails, nothing is written.

```csharp
public static readonly NodeAction Identify = new("Cctv.Identify", DeviceInfo)
{
    When = [State.Is(RecorderState.Online)], Results = [Firmware], AsServer = true,   // the caller may not write Firmware
};

// on the server
server.Handle(Cctv.Identify, async c =>
{
    var host = c.Node.Get(Host);
    var firmware = await AskFirmwareAsync(host, c.Cancelled);                         // takes a while
    c.Renew();                                                                        // the world as it is now
    if (c.Node.Get(Host) != host)
        throw new Refused(Why.NotNow, "Cctv.HostChanged", "The recorder has another host now.");
    c.Scope.Set(c.Node.Id, Firmware, firmware);
    c.Results.Set(Firmware, firmware);
});
```

An action can be declared with `Audit = false`. Its invocations are then not recorded in the audit log ([Audit](nodi_audit.md), E2). A commit that its handler makes is stored with its record all the same.

### What follows

- **Creating, deleting and editing need no actions.** `Manage` and `Write` determine who may do them, rules determine what is valid, and the single write operation that clients have does all three. Actions are for everything else: devices, computations, and steps that need checks.
- **Clients build forms for actions the same way as for nodes,** because arguments are properties. They can also explain why an action is not available, because `When` is data.
- **`When` is checked when the action is invoked.** A handler that needs the condition to hold when it commits reads the property in its scope.
- **A handler that acts for its caller needs no checks of its own.** It sees and writes what the caller may.
- **What a handler has done to a device is not undone** if its commit is refused. A handler therefore writes after the device has answered, and writes little.
- **Arguments and answers pass through the view.** An argument that refers to a hidden node is refused with `NotFound`, and an answer omits hidden nodes.
- **Clients do not send signals.** A client that needs to tell other clients something invokes an action, whose handler sends the signal.

### What a client can do

A client receives the answer to a commit or an action once its copy has reached that commit, so it never shows the world as it was before its own change.

| A client | With |
|---|---|
| Reads, and keeps its copy up to date | A follower for its account |
| Searches | `Where` and `OfType` in its account's view |
| Writes | A list of writes and expectations, performed in one scope for its account with `DoAsync` |
| Shows a form | The same without the commit (`Problems()`), or an action's arguments without the invocation (`engine.FormOf`). The answer contains the initial values and all problems. |
| Invokes an action | C1 to C3, with `engine.InvokeAsync(account, node, action, arguments)`. The answer contains the results and the number of the commit, or the number of the latest commit if the handler wrote nothing. |
| Reads the audit log | `engine.ReadLogAsync(account, search)`, about the nodes on which its account holds `Nodi.Audit` ([Audit](nodi_audit.md)) |
| Learns what the loaded modules declare | Their [description](nodi_type_descriptions.md), with `engine.Schema.ToJson()`. It is the same for every account. In a client, `Schema.FromJson` builds a schema from it. |

**Names and JSON.** A client refers to types, properties and actions by name, and sends values as JSON. The reader's `OfType`, `Where`, `WhereKey` and `WhereNode`, the scope's `Create`, `Set`, `Put`, `Remove` and `Expect` (where `null` expects nothing), and the engine's `InvokeAsync` and `FormOf`, with the arguments as a values object, therefore also accept names, ids and JSON. These methods deserialize the JSON strictly ([W9](nodi_values_and_names.md)), and refuse a name that no loaded module declares (`Invalid`). `engine.Schema`, or the `Schema` of a reader, finds each declaration by its name (`FindType`, `FindProperty`, `FindAction`, `FindSignal`, `FindPermission`). A property that only an action or a signal uses is found in that action or signal. `new Values()` creates a values object outside a scope, and `ToJson` and `FromJson` serialize and deserialize it.

---

## Modules

**M1.** A **module** has a name, and provides permissions, types, extensions, and handlers for its actions. Several types can have the same property, rule, action or signal. The name of everything that a module declares starts with the module's name and a dot. A name consists of letters and digits, in parts separated by dots, and each part starts with a capital letter; a module's name has one part. A name keeps its meaning forever, and a property's name also keeps its shape and its value type. Clients translate names. Until they do, each descriptor has an English `DisplayName`, which by default is derived from its name (`Cctv.LiveView`: "Live view").

**M2.** An **extension** adds properties, rules, actions and signals to a type of another module. It has its own `Read` and `Manage`, which apply to those of its properties that name no permission.

**M3.** A module that does not fit is not loaded, and neither is any module that uses what it declares. Startup reports which modules were not loaded and why, and the program that starts the server decides whether to continue. A module does not fit if it has:

- a name that is used twice, is not formed as M1 specifies, or does not start with its module's name; or a property name with two shapes or two value types
- a type, a permission or a property that it uses and whose module is not loaded; or a permission that implies a permission of another module
- a property whose type is not a value (see [Values](#values)), a limit that does not apply to the property's type, such as `MaxLength` for a number, a limit that cannot be serialized as a value ([W10](nodi_values_and_names.md#values)), such as a `Max` of infinity, or a `Pattern` that is not a valid pattern
- a property that holds secrets and has `Choices` or is named in a `When`, because clients receive both in the [description](nodi_type_descriptions.md) of what is loaded, and refusals contain them
- a `FileRef` in a record, in an array, in a result or a payload, in a `Memory` property, or in a property of a `Memory` type ([Files](nodi_files.md), B2); or a property that holds files and has an `Initial` or `Choices`, or is named in a `When`
- an `Accept` that lists something other than media types in lower case, such as `image/png`, and groups of them, such as `image/*`
- an `Essential` reference that is `Memory` or has no `To`; or a stored type that can be under a `Memory` type, or that has an essential reference to one
- a `Required` property of an extension without an initial value, because whoever creates the node does not need to know the extension's module
- an action without a handler, or whose `When` refers to a property that its type does not have

A server starts in this order: it loads and checks the modules (M3), reads the stored facts (F4), writes the missing initial values (F3), including those of nodes that are not there, checks every rule and accepts what is broken (R2), starts the services, and finally admits clients.

| `Server` | |
|---|---|
| `new Server(store)` | With the store that writes the facts to disk. Without a store, nothing is stored. |
| `Load(module)`, `Handle(action, handler)` | The modules, and the handlers of their actions |
| `NotLoaded` | The modules that do not fit, and why (M3) |
| `Time` | The clock, which the engine exposes as `engine.Time` |
| `LogLength` | How many commits a follower can fall behind and still deliver every signal, and a message computed from the nodes that those commits touched: 100 000 |
| `AuditRetention` | How long the audit log retains its records: 90 days, or forever with `null` ([Audit](nodi_audit.md), E10). The engine returns no older ones; the program that starts the server deletes them from the store. |
| `Files` | The limits on uploads for each account, and the time after which an unused file is deleted ([Files](nodi_files.md), B4) |
| `OnFault` | Where faults of modules are reported (see [Errors](#errors)) |
| `StartAsync()` | The engine, through which everything else is done |

The facts are stored by an `IStore`, which has two methods. `LoadAsync` returns every stored fact and the number of the last commit, so that commit numbers continue after a restart. `SaveAsync` stores a commit as a whole, both the facts it writes and those it removes, and returns when they are on disk (S3). Along with the facts, the store is told what only the kernel knows, for the audit log: when the commit was made, for which account and whether as the server, by the handler of which action on which node, what each of its cells held before, and which properties hold secrets, because the secrets that the commit writes are in clear text in its facts. The audit log stores no secret. What a cell held before is therefore not passed on if it is a secret, or if no loaded module declares its property, because the kernel cannot tell whether the value is a secret. This lets [Persistence](nodi_persistence.md) store a commit and its audit record in one transaction. A commit that stores nothing, such as one that writes only `Memory` properties, is not passed to the store.

For the audit log, the store is also told which request made a commit. Whoever records requests, as the Gateway does, gives each record an id, and passes the id to `DoAsync` or `InvokeAsync`, which pass it to the store with the commit. A store can hold the whole audit log: it then implements a second interface, `IAuditLog`, which accepts the records of requests and sign-ins, and through which the engine reads the log.

A store can also hold files ([Files](nodi_files.md)). It then implements a third interface, `IFileStore`, through which the engine writes and reads their bytes and deletes unused files. `StoredCommit` names the properties that hold files, as it names those that hold secrets, so that the store knows which cells name a file, also while the module that declares the property is not loaded. The store itself deletes the files that no stored fact names any more (P9).

```csharp
public sealed record StoredCommit(
    long Number, DateTimeOffset Time,
    Uuid? Account, bool AsServer,               // whom it was made for; null: the server itself
    ActionCall? Action,                         // the action whose handler made it, and the node it was invoked on
    IReadOnlyList<Fact> Written, IReadOnlyList<Fact> TakenOut,
    IReadOnlyList<Fact> Before,                 // what those cells held before, where they held something; never what may be a secret
    IReadOnlySet<string> Secrets,               // the properties among all these facts that hold secrets, or held them
    IReadOnlySet<string> Files,                 // those that hold files, or held them
    Uuid? Request = null);                      // the id of the record of the request that made it, if one was given

public sealed record ActionCall(string Name, Uuid Node);
```

```csharp
public static class Cctv
{
    public static readonly Permission LiveView = new("Cctv.LiveView"), DeviceInfo = new("Cctv.DeviceInfo");
    public static readonly Permission Management = new("Cctv.Management", LiveView, DeviceInfo);       // implies both

    public static readonly Property<RecorderState> State = new("Cctv.State")
        { Read = Permission.Anyone, Write = Permission.Nobody, Memory = true, Initial = RecorderState.Unknown };
    public static readonly Property<DateTimeOffset> At = new("Cctv.At") { Required = true };
    public static readonly Signal Restarted = new("Cctv.Restarted", DeviceInfo) { Payload = [At] };
    // Host, Port, Password, Firmware, Channels, OwnHost and Identify as above

    public static readonly NodeType Recorder = new("Cctv.Recorder")
    {
        Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Management,
        Properties = [Core.Name, Core.Tags, State, Host, Port, Password, Firmware],
        Rules = [OwnHost],
        Actions = [Identify],
        Signals = [Restarted],
    };

    public static readonly Property<bool> Moving = new("Cctv.Moving")
        { Read = LiveView, Write = Permission.Nobody, Memory = true, Initial = false };
    public static readonly NodeType Channel = new("Cctv.Channel")
    {
        Under = () => [Recorder], Read = LiveView, Manage = Management,
        Properties = [Core.Name, Core.Tags, State, Moving],
    };

    public static readonly NodeType Group = new("Cctv.Group")
    {
        Under = () => [Core.Ambit, Group!], Read = LiveView, Manage = Management,
        Properties = [Core.Name, Channels],
    };

    public static readonly Property<int> Retention = new("Cctv.Retention") { Initial = 30, Min = 1 };
    public static readonly Extension OfAmbits = new(Core.Ambit) { Read = DeviceInfo, Manage = Management, Properties = [Retention] };

    public static readonly Module Module = new("Cctv")
        { Permissions = [LiveView, DeviceInfo, Management], Types = [Recorder, Channel, Group], Extensions = [OfAmbits] };
}
```

C# initializes static fields in the order in which they are declared. Descriptors that are used directly are therefore declared first, as the properties are here, and types refer to each other through functions (`Under`, `To`).

**A name identifies what it declares.** Two permissions, types, rules, actions or signals with the same name are equal, even if one is a module's own declaration and the other comes from a [description](nodi_type_descriptions.md). In a client's copy, `node.Type == Cctv.Recorder` therefore holds as it does on the server. Properties are not compared in this way, because types can share a property and give it settings of their own. A reader finds a property by its name, and a value that the given declaration cannot hold reads as if there were none.

On the server, the loaded declaration always decides. If a caller passes another declaration with the same name, the action is invoked, the signal is sent, the node is created, or the property is read or written as the loaded module declares it, with the permission that the loaded module names.

### What follows

- **Declarations are data.** Everything except the functions of rules, of initial values and of handlers can be sent to clients, as [Type descriptions](nodi_type_descriptions.md) specifies. Clients can then show and edit nodes of types they were not built for.
- **A module needs no node of its own.** Its nodes are directly under ambits, what it holds for an ambit is held in properties of the ambit, and what it holds for the whole server is held in properties of the root.
- **Modules do not interfere with each other.** Each adds its own properties, with its own permissions, to the same ambit.
- **Clients need no declarations of their own.** `Nodi.Client` builds its schema from the description. An application that is written for particular modules can use their declarations as well, because they give each name its .NET type. A module therefore puts its declarations in an assembly of their own, and its handlers, which depend on the server, in another.

---

## Errors

A refusal has a reason, a name for translation, an English text, and the subjects it concerns: nodes, properties and rules. A handler throws one with `new Refused(why, name, text)`; a refusal with several problems is created from their list.

| Reason | When |
|---|---|
| `NotFound` | A node is not there for the caller, whether it is the node asked about, a parent, or the target of a reference or argument. |
| `Forbidden` | The caller sees the node but does not hold the permission, or would change a role or account that can do more than the caller can (A3). A disabled or deleted account receives this reason for every request. |
| `Invalid` | The request does not match the declarations, or makes a rule worse on a node that the caller sees. All such rules are named. |
| `Conflict` | Something the request was based on has changed (S2, `Expect`), an id is already taken (N1), or data that the caller cannot see are in the way (R3, A3). |
| `NotNow` | The action's `When` does not hold, or its handler reports that the action is not possible now, for example because a device does not answer. |

The reasons are checked in this order: first whether anything the scope has read has changed, then whether the account may do what it asks, and then the rules. Reasons that belong to the transport, such as a cancelled call, are specified in the transport's document.

**Problems with what a request writes or sends** carry the names and subjects in this table. A client can therefore give each of them a text of its own, with the display names, limits and rules in the [description](nodi_type_descriptions.md).

| Name | Reason | Node | Property | The problem |
|---|---|---|---|---|
| `Nodi.Required`, `Nodi.Min`, `Nodi.Max`, `Nodi.MaxLength`, `Nodi.Pattern`, `Nodi.Choices`, `Nodi.MaxCount` | `Invalid` | The node, or none for arguments, results and payloads | The property | The rule that the property's setting of the same name sets would become worse (R2) |
| The name of a rule | `Invalid` | The node | None | The rule would become worse (R2) |
| `Nodi.NoValue` | `Invalid` | None | The property | What was sent for the property is not a value of its type (W9), does not read back unchanged (W10), or does not fit the property's shape |
| `Nodi.TooLong` | `Invalid` | None | The property | The value's JSON text takes more than 64 KiB (W10) |
| `Nodi.MaxSize`, `Nodi.Accept` | `Invalid` | The node, or none for arguments | The property | The rule that the property's setting of the same name sets would become worse (R2) |
| `Nodi.NoFile` | `NotFound` | The node, or none for arguments | The property | A `FileRef` names a file that is not there for the writer, or is not exactly the one that the server returned ([Files](nodi_files.md), B5) |
| `Nodi.NoKey` | `Invalid` | None | The map | A key is not a string of 1 to 255 characters, or contains an unpaired surrogate |
| `Nodi.WrongTarget` | `Invalid` | The node that holds the reference, or none for arguments | The reference | It refers to a node of a type that its `To` does not list (N5) |
| `Nodi.Essential` | `Invalid` | The node | The reference | The reference would be empty or refer to a node that does not exist, but the node cannot exist without the node it refers to (N2) |
| `Nodi.WouldNotExist` | `Invalid` | The node | None | A node that the commit creates would not exist after it (N2), for example because one of its essential references is empty |
| `Nodi.NotAsSeen` | `Conflict` | The node | The property | The property, or one element of it, does not hold what `Expect` names |
| `Nodi.NotInList` | `Conflict` | The node | The list | The node next to which an element is to be inserted is not in the list |

**Faults of a module** are reported to `OnFault`, and stop nothing else. If a handler throws an exception that is not a `Refused`, refuses with a name that is not formed as M1 specifies or that does not start with the name of a loaded module, or returns results that do not match their declarations, the caller receives `Failed`, which says only that something went wrong. If a formula for an initial value throws, the property receives no initial value, so the next startup tries the formula again. A rule that throws counts as broken as badly as possible: where it held before, the commit is refused (`Invalid`), and at startup it is accepted like any other broken rule (R2).

---

## Recipes

**Which kind of data holds which information.** Each kind of information has one place in the core:

| Information | Held as | Because |
|---|---|---|
| What people configure, such as a host, a name or a retention time | A property | It is stored, rules check it, and the audit log records each change. |
| What a device or service reports about the present, such as whether a recorder is online or a channel sees motion | A `Memory` property that only the server writes (a state, see below) | A client that falls behind receives only the latest value, and after a restart the service reports it again. |
| What no one may miss, such as an alarm | A node for each occurrence, or a counter on the node that raises it | Facts are merged without losing anything, and they are stored. |
| A rare event that clients show as it happens, and that may be missed, such as a recorder restarting | A signal | Every follower that holds its permission delivers it, but it is neither stored nor merged (D2). |
| What needs a device, a check, or the old value of a property | An action | Its handler checks and writes in one scope (C3). |
| A picture, a document or another file | A property that holds files, which names the file ([Files](nodi_files.md)) | The property's permissions govern the file, and its bytes are not in the world. |

**The next free name.** A form shows it before anything is created. If two clients create a recorder at the same time, the second creation is repeated with the next name.

```csharp
Core.Name with { InitialFrom = n => Enumerable.Range(1, int.MaxValue).Select(i => $"Recorder {i}")
                     .First(name => n.Parent?.Children.All(c => c.Get(Core.Name) != name) ?? true) }
```

**A list that several people arrange.** Each change affects one cell, so two people can arrange the list at the same time, and members that one of them does not see keep their place.

```csharp
s.Put(group, Channels, channel, after: other);
```

**A node in use cannot be deleted.** Each use is a node with a required reference to it. Because that node is `Memory`, a restart ends the use.

```csharp
public static readonly Ref Recorded = new("Cctv.Recorded") { To = () => [Recorder], Required = true };
public static readonly NodeType Session = new("Cctv.Session")
    { Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Permission.Nobody, Memory = true, Properties = [Recorded] };
```

**A property gets another name or type.** The new property starts with what the old one holds. A server that goes back to the older version still has the old property, but what is changed there is not carried over later, because the new property has already been written.

```csharp
public static readonly Property<TimeSpan> Timeout = new("Cctv.Timeout")
    { InitialFrom = n => TimeSpan.FromSeconds(n.Old<int?>("Cctv.TimeoutSeconds") ?? 10) };
```

**A state** is an enum property that is `Memory`, that `Anyone` reads and `Nobody` writes (`State` above). A type can have several states, and types can share one.

**Who may write tags** is decided by the type: `Core.Tags with { Write = LiveView }`.

**A layout** is a node with a `Refs` property (`Group` above). A channel can be in several layouts, which changes neither its place in the tree nor who sees it. If `To` allows groups to refer to groups, there can be cycles, so clients open groups one level at a time.

**Personal nodes** are under their owner's account. Others do not see them, not even those who manage accounts, unless they hold `*` or `Nodi.Audit`. Only the owner changes them.

```csharp
public static readonly Refs Favourites = new("Cctv.Favourites") { To = () => [Channel], Needs = LiveView };
public static readonly NodeType FavouriteList = new("Cctv.FavouriteList")
    { Under = () => [Core.Account], Read = Permission.Self, Manage = Permission.Self, Properties = [Core.Name, Favourites] };
```

**What needs more than a permission,** such as a free licence or a particular old value, is an action. The type's `Manage`, or the property's `Write`, is `Nobody`, and an action with `AsServer` performs the checks and the writes. Its scope has read what it checked, so two invocations cannot both use the last licence.

**A handler that communicates with a device** reads, queries the device, calls `Renew`, checks what it needs to, and then writes (`Identify` above).

**A service that keeps something running for each node** compares what is running with what is there. It does not need to know what has happened.

```csharp
var follower = engine.Follow(null);                                   // wakes after every commit that changes anything
await foreach (var _ in follower.ReadAllAsync(stopping))
{
    var there = engine.Read().OfType(Cctv.Recorder).ToDictionary(r => r.Id);
    foreach (var id in workers.Running.Where(id => !there.ContainsKey(id)).ToList())
        await workers.StopAsync(id);
    foreach (var recorder in there.Values)
        await workers.RunAsync(recorder.Id, recorder.Get(Host), recorder.Get(Port), recorder.Get(Password));   // nothing to do if it runs like that
}
```

**Something that no one may miss,** such as an alarm, is held as a fact: a node for each alarm, or a counter on the node that raises it. A signal can accompany it.

**A client that lost its connection while it was writing** sends the same request again. A creation is refused with a `Conflict` that names its id if the first attempt created the node, and an edit with `Expect` is refused if it has already been made, which the client sees in its copy.

---

## Testing the laws

The kernel is tested against the laws themselves, with random commits, in addition to the usual example-based tests:

| Test | Checks |
|---|---|
| Followers for accounts and for the server, some of them far behind, produce messages at random times, while random commits change the world and the accounts' access. | The copy equals the view read anew (D1), and is read the same way |
| After every commit, all rules are computed again. | The kernel has checked every rule that the commit affects, and none is worse (R2) |
| Nothing, an empty string, an empty secret and an empty array are written to required properties and passed as required arguments. | Each is refused as `Nodi.Required`, and a string of spaces is not (the setting `Required`) |
| Each problem in the table under [Errors](#errors) is caused by a write, a creation, a delete or the arguments of an action. | It carries the name, the reason, the node and the property that the table gives |
| An attacker takes over every account they can, and writes and deletes at random through all of them. | None of these accounts can ever do more than the first could (A3) |
| Scopes that read and write the same nodes overlap at random. | The result is that of the same work done one scope after another (S1 to S3) |
| An account makes the same searches, commits and action calls in two worlds that differ only in what it does not see. | It receives the same results (V1), except for refusals by rules and by A3 |
| Nodes are deleted together with the nodes under them, the nodes that depend on them, and the references to them. | Nothing of them remains, in the world or in the store, and their ids can be used again (N4) |
| What a module that is not loaded has left behind is removed. | No view changes (N6) |
| Actions, signals, types and properties are used with other declarations that have the same names, but name weaker permissions and fewer limits. | The loaded declarations decide (C1, D2, S4, V3) |
| Nodes are inserted at random positions in a list. | There is a rank between any two, and the list keeps the order in which the nodes were inserted (the shape `Refs`) |
| Eight threads add to one value, while other threads read and follow, and the store waits for a slow disk. | No addition is lost, a reader sees each commit completely or not at all, copies end up equal to the view, and commits are stored in their order (S1 to S3, D1) |
| Commits are made for accounts, as the server, by actions and by the server itself: commits of values, secrets, deletes and removed elements, and the commit that forgets a module. | For each commit, the store is told when it was made, for whom, by which action and request, and what its cells held before (never a value that may be a secret), and which properties hold secrets; the store is given no commit that stores nothing |
| In random worlds, accounts that hold `Nodi.Audit` read, follow, write and invoke. | They read what accounts that hold `*` read, and can write and invoke only what every account can on itself (V2 to V4) |
| Roles list roles, accounts and nodes under accounts, and a server starts with a role that already lists an account. | The commits are refused (A1). The stored role still grants its permissions on the account, and accepts other changes, until the account is removed from its nodes (R2) |
| Roles list `Nodi.Self`, `Nodi.Anyone` or `Nodi.Nobody`, and accounts that hold `*` write and invoke on what is under other accounts. | No role grants these three, and `*` does not stand for `Self` (V4) |
| The access laws are stated in Isabelle/HOL, in [`proof/Nodi_Access.thy`](../proof/Nodi_Access.thy), and the proofs are checked with `isabelle build -D proof`. | No attacker who takes over the accounts they can gains more than they started with, except `Self` on each (A3); no grant reaches beyond the node its role or account is under (A2); a view is made of what each role grants and of `Self` (V2 to V5); no role grants `Self`, `Anyone` or `Nobody`, and only the account itself holds `Self` (V4) |
| Statements are removed from the kernel's code, one at a time (mutation testing). | At least one test fails for each |

The laws were first tested in this way on a small model, and changed where they failed. The kernel in `Nodi` passes the same tests, in `Nodi.Tests`. Of 140 statements removed from the kernel's code or changed, one at a time, all but five made at least one test fail. Those five had no observable effect, and have been removed from the kernel.

The kernel's tests use an in-memory `IStore`. The database is tested with the store of [Persistence](nodi_persistence.md#testing-the-laws), in `Nodi.Sqlite.Tests`. The network is not part of the core.

---

## Decisions

All of these decisions were confirmed before the kernel was built on them.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **Followers deliver states, not histories.** | No queues that can overflow, no ordering of events, and nothing to load again. | For a client, a door that opens and closes between two messages was never open. Information that must not be missed is held as a fact, such as a counter. A signal is delivered to everyone except those who are too far behind. A full history would be an eighth part of the core. |
| **A follower follows its account's whole view.** In the Gateway as first built, a client chose the nodes and properties it followed. | One kind of follower, and no request that says what to follow. Nothing is loaded on demand, every reference in a copy resolves, and a client can search its own copy. After a lost connection, the client only needs to connect again. | Every connection receives the whole view first, and again after each reconnect: in the core's example world, an account that may do everything receives 131 000 facts, which is 7.7 MB of JSON (0.85 MB compressed) and takes about 220 ms to compute. Every commit that changes something an account sees produces a message for each of the account's connections, and a service wakes after every commit that changes anything. Each signal is delivered to everyone who holds its permission, so what happens often is held as a `Memory` fact. Letting clients choose what to follow again would bring back parts, each with a depth and a list of properties. |
| **A world is in memory** as a whole. | Scopes and followers read worlds that no one changes while they read them, and reading is an ordinary method call. | Memory use grows with the number of facts: in the kernel, 1 000 recorders with 20 channels each (88 000 facts) take 21 MB, including rules and indexes. Loading parts of the world on demand would change the API: reading would be asynchronous everywhere. |
| **A handler reads one world,** and calls `Renew` after it has waited for a device. | What the handler has read is either still true, or its commit is refused. | A handler that forgets `Renew` often has its commit refused with `Conflict`, which tests reveal. |
| **Whoever writes a role or account can do everything it can** (A3). | One law, instead of separate rules for delegation, for credentials and for edits that have no effect. | A manager cannot even rename, disable or delete an account that can do more than the manager can, nor delete an ambit that contains such an account. An exception for edits that only take something away would need a list of what takes something away. |
| **Only an account holds `Self`, on itself.** No role grants it, and `*` does not stand for it. | Otherwise a role that lists `Self`, or an administrator who holds `*`, acts as other accounts on what is under them: changes their personal nodes, and invokes the actions that are meant for each account itself. The [proof of the access laws](../proof/Nodi_Access.thy) showed both. | An administrator cannot change another account's personal nodes, though one who holds `*` still reads them, as an auditor does. Data that administrators change belongs under a node they manage. Allowing it again takes letting the rule `Nodi.Grantable` accept `Self`, and removing the exception in V4. |
| **Deletes are final.** A delete removes the node, everything that cannot exist without it, and all references to the nodes it removes, in its own commit. | Nothing that no one sees remains on disk, and nothing has to be cleaned up later. The audit record of the delete holds what it removed, except for secrets, just as the record of every commit holds what its cells held before. | A delete can be undone only by hand, from the audit log or a backup. A large delete is a large commit, which the store writes in one transaction. Undoing deletes would require deleted data to be stored, as an earlier draft did for 30 days, with a cleanup, a setting, and restores judged like creations. |
| **There is no `Visible` permission.** A node is seen by whoever can do something there. | There is one way to be seen, and roles and accounts need no special rules to stay hidden. | A role that only makes nodes visible needs a permission that only reads, which modules have anyway (`LiveView`, `DeviceInfo`). |
| **What is not loaded protects nothing.** | The data of a module that is not loaded are not there for anyone (N3), so they cannot block a delete, and no tool is needed to unblock one. | While a module is not loaded, for example because it is not licensed, its nodes in an ambit are permanently deleted with the ambit, and the audit record of the delete lacks what they held, because no loaded module declares it (see the row on secrets). Refusing such a delete would take one more law. This applies to the data that a module has left in the tree, not to the rights it grants: A3 still counts the permissions of modules that are not loaded. |
| **The server writes only what is there** (N3). | No stray facts, and the same law for everyone. | A service that reports on a node deleted a moment ago is refused, so it checks first or ignores the refusal. |
| **A node under a parent it may no longer be under is not there.** | Whoever sees a node can therefore always see the path to it. | Removing a type from a `Under` list hides the nodes under nodes of that type, until the type is added back. |
| **Names are ids.** No id is derived from a name. | One identifier fewer. | Names are chosen once. `DisplayName` and translations can change. |
| **No versions, no migrations.** | Initial values and `Old` cover new, renamed and converted properties, both when a module is upgraded and when it is downgraded. | A property's value never changes its type under the same name. Turning one node into several is the job of a service. |
| **Initial values are written.** They are not looked up in the declaration when someone reads. | Rules, searches and followers deal with only one kind of fact. | A new property writes one fact for every node at the first startup, and a changed default reaches only new nodes. |
| **Arguments, results and payloads are properties,** not classes. | One mechanism for limits, references, secrets, defaults and forms. | Handlers write `c.Arguments.Get(From)` instead of `p.From`. References are never inside records: a result that says something about each of several nodes is a `Refs<T>`. |
| **Clients create, edit and delete directly.** | No `AddRecorder` and `RemoveRecorder` for every type, and forms work for every type. | Anything that creating a node must do besides writing nodes, such as querying a device, is an action (see [Recipes](#recipes)). |
| **`When` is data,** about the node's own properties, and is checked once. | Clients can explain why an action is not available. | Other conditions are checked by the handler (`NotNow`), and the client learns of them by trying. |
| **Handlers act for their caller** unless the action specifies `AsServer`. | A forgotten check gives no one anything. | Actions that write what their caller may not write are marked, and reviewed. |
| **Modules extend the types of other modules.** | No module has a node of its own in every ambit, so there are no nodes to create, hide or repair when a module is added or removed. | An ambit has the properties of all modules. The name prefix keeps them apart. |
| **Seeing access is a separate permission** (`SeeAccess`), and roles and accounts are managed with two further permissions. | This allows accounts that see who has access without changing it, and a help desk that only resets passwords. | Four permissions where there were two. A single `ManageAccess` would be enough for most servers. |
| **The type decides who writes names and tags.** | One mechanism for all properties. | Modules that want users to tag nodes they may not manage declare this in the type. |
| **Limits:** 64 KiB for a value, 10 000 elements, 100 levels, 255 characters for a key. | Every commit, every message and every walk up the tree is bounded. | All four can be raised. Pictures and similar data are stored elsewhere. |
| **The node that contains accounts and roles is an ambit,** the extent of an authority. | Nodi is not only for places: an ambit can be a region, a site, a customer or a department, and can contain other ambits. | Fewer people know the word. Site and Region suit only places, and Section says nothing about accounts. Renaming it later would be a migration, because a type's name keeps its meaning (M1). |
| **Permissions on roles and accounts are granted for a whole ambit,** not for individual roles or accounts (A1). | An ambit is the extent of an authority, so the authority to manage or audit accounts belongs to an ambit as a whole. When a user edits a role, a client does not have to offer every role and account as a node to grant permissions on. | If someone is to manage or audit only some of the accounts in an ambit, those accounts need a separate ambit. The parent of a node never changes (N1), so existing accounts have to be created again there. An auditor of the ambit can still search the audit log for what a single account has done. To allow such grants again, the rule `Nodi.GrantableNodes` would be removed. |
| **The store is told who made each commit, when and why, and what its cells held before.** | A commit that stores something is stored together with its audit record in one transaction, so no stored change lacks a record. [Audit](nodi_audit.md) added only the id of the request that made the commit. A follower could not provide this, because it skips commits (D1), and neither could nodes, because the whole world is in memory. | Each commit gives the store the old values of the cells it writes, except for secrets (see the next row). An operation that stores nothing, such as a `Memory` write, a signal or an export of video, has no audit record of a commit: the Gateway and sign-in record the calls they receive, including refused ones, except those of actions with `Audit = false`, and an action invoked inside the server for an account is recorded only through what it stores. |
| **The audit log stores no secret.** It records that a secret changed, not its value. | Otherwise, anyone allowed to read the log would read every device password, including the old ones that a change was meant to retire. The record needs no value to show a change: the store is told only about cells that changed, so a secret that appears in a commit's record changed in that commit. Encrypting it would not help, because an encrypted value is useful only to whoever can decrypt it. | The store is never given what a secret held before, nor what a cell held whose property no loaded module declares, because that value may be a secret. The audit record of forgetting a module, and that of a delete that removes cells no loaded module declares, therefore lack those old values; the records of the commits that wrote them contain them. The Gateway and sign-in leave secrets out of the calls they record. Storing secrets in the log, encrypted, would require a key for the log and readers who are allowed to use it. |
| **Tags and keys are case-sensitive.** `entrance` and `Entrance` are two different tags. | One way to compare text, as in [Values and names](nodi_values_and_names.md). | A rule could forbid two keys that differ only in case. |

---

## Not in the core

**The next documents** each build on the core. A change to the core that one of them needs belongs to the core, and this document describes it:

| Document | Settles |
|---|---|
| [Values and names](nodi_values_and_names.md) (written) | How names are formed, how ids and values are serialized, and what facts look like when they are stored and sent. The other documents use it. |
| [Sign-in](nodi_sign_in.md) (written) | Passwords, tokens, sessions, limits on attempts |
| [Gateway](nodi_gateway.md) (written) | The messages for what clients can do, the limits for each connection, what the client library offers, and answers that wait for the copy |
| [Running a server](nodi_running.md) (written) | Setting up a server and its first administrator, where its keys are stored, starting and stopping it, handlers and services with dependency injection, when backups are made |
| [Persistence](nodi_persistence.md) (written) | Facts and commits in SQLite, with each commit's audit record in the same transaction; backups; secrets on disk |
| [Audit](nodi_audit.md) (written) | The log of commits, and of the calls that the Gateway and sign-in receive, including refused ones, never with the value of a secret; where the records of calls are stored, who may read the log, through an operation of its own, because the log is not in the world, and how long records are retained |
| [Type descriptions](nodi_type_descriptions.md) (written) | How declarations are sent to clients, and what a generic client does with them |
| [Files](nodi_files.md) (written) | How a property names a file, who uploads and downloads its bytes, and when the server deletes it |

**Not in Nodi at all:** rules that deny access, moving a node to another parent, undoing a delete, a history of nodes other than the audit log, translations, and bulk or binary data such as video. Pictures, documents and similar files are the exception: Nodi stores and serves them, outside the world ([Files](nodi_files.md)).

**Open questions:**

1. **Computed properties:** whether a property can be a formula that followers and rules see as a fact, or whether a service that writes the property is enough.
2. **Queries** beyond exact values: text search, ranges, multiple conditions, and paging.
3. **Coming back after a lost connection:** settled by the [Gateway](nodi_gateway.md)'s G11 (2026-12-08). A follower does not resume from a commit number: a client that reconnects starts anew, and the first message of its new follower contains everything there is to see.
4. **Many followers of the same thing:** whether followers share the work of computing messages when their accounts may do the same.

