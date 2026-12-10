![image](strom_logo.png)

# Strom 5: core reference

## What this is

**Strom** ("tree" in Czech) is a .NET framework for systems modelled as a tree of typed nodes: an ambit, such as a site, holds recorders, a recorder holds channels. This document specifies the **core** of version 5: what is kept, who sees it, how it changes, and how changes reach those who follow them. How names, ids and values are written down, sign-in, the network, the database and the audit log get documents of their own, which add to the core and change nothing in it (see [Not in the core](#not-in-the-core)).

Version 5 is meant to do what Strom 4 does with far fewer rules. The core has seven parts, each with one behaviour, and most of what Strom 4 had rules for follows from them:

| Part | Its behaviour |
|---|---|
| [Fact](#facts) | The value of one property of one node. Nothing else is kept. |
| [Node](#nodes) | Exists as long as what it cannot be without exists. What does not exist is not there, for anyone. |
| [View](#views) | The world as one account sees it. What the account does not see is not there for it. |
| [Rule](#rules) | Says how badly it is broken on a node. No commit makes it worse. |
| [Scope](#scopes) | Reads one world and writes on top of it. Its commit is refused if anything it read has changed since. |
| [Follower](#followers) | Is sent the difference between what it has and what there is now. |
| [Role](#roles-and-accounts) | Grants its permissions on its nodes and on everything under them. No one changes what can do more than they can. |

### How a change travels

1. A client sends what it wants to write, and what it saw there when its user decided.
2. The server does that in a scope that acts for the client's account, and commits it.
3. The commit is refused if something the scope read has changed, if the account may not write what it writes, or if a rule would be worse than before. Nothing of a refused commit stays.
4. What is to be kept is written to disk. Then the next world is there, for everyone at once.
5. Every follower to whom the world looks different now is sent the difference, the client that asked among them.
6. The client gets its answer once its copy has reached the commit.

### How to read it

- **The numbered statements** (F1, N2, ...) **are the laws of the core.** The text and tables around them define the words and settings they use. What stands under *What follows* are consequences, written down so that nobody has to work them out: where one seems to contradict a law, the law is right. [Recipes](#recipes) show how the parts are put together.
- The code shows what the core looks like to a module, as the kernel in `Strom` has it. The laws do not change unless this document changes first.
- `Cctv` is a module, here for the examples, and no part of the core. Strom's own descriptors are members of the class `Core`: `Core.Ambit` is the type `Strom.Ambit`. (A class in the namespace `Strom` cannot well be called `Strom` too.)
- **Whoever reads** (or writes) is an account, through its view, or the server.

---

## Facts

**F1.** Everything the core keeps is a **fact**: the value in a **cell**. A cell is a property of a node, or one element of a property that holds several. All facts at one moment are a **world**.

**F2.** Only a **commit** makes a new world. Commits are numbered. Writing the value that a cell already has changes nothing.

**F3.** Where nothing was ever written, a property gets its **initial value**: when the node is created, and whenever the server starts. From then on it is a fact like any other. A formula for it reads what the creator sees, and at the start everything.

**F4.** The facts of a `Memory` property, and the nodes of a `Memory` type, are gone after a restart.

### Properties

A property is declared by a descriptor. Its shape says what it holds:

| Shape | Holds | Cells |
|---|---|---|
| `Property<T>` | One value | One |
| `Map<T>` | Values by key, a string of 1 to 255 characters | One for each key |
| `Ref` | A reference to one node | One |
| `Refs` | References to nodes in an order, each node once | One for each node. It holds the node's **rank**, a string; there is always another rank between two. |
| `Refs<T>` | References to nodes, each with a value of its own in place of a rank, such as a position | One for each node |

Its settings say the rest:

| Setting | For | Meaning | Default |
|---|---|---|---|
| `Read`, `Write` | All | The permission that reads it and the one that writes it. No other one does. | The type's `Read` and `Manage` |
| `Initial`, `InitialFrom` | `Property<T>`, `Ref` | The initial value: a constant, or computed from the node. `node.Old<T>(name)` reads there what the node holds in a property that its type no longer declares. | None |
| `Memory` | All | F4 | It is kept |
| `Required` | All | A [rule](#rules): it holds something | Not required |
| `Min`, `Max`, `MaxLength`, `Pattern`, `Choices` | `Property<T>`, `Map<T>`, `Refs<T>` | Rules about each value | None |
| `MaxCount` | All that hold several | A rule: it has no more elements | 10 000 |
| `To` | References | The types of the nodes it may name | Any |
| `Needs` | References | The permission that whoever names a node needs on it | `Anyone`: they see it |
| `Essential` | `Ref` | The node is nothing without the one it names (N2) | No |

Types share properties, each with settings of its own if it wants: `Core.Name with { InitialFrom = ... }`. The name, the shape and the type of the value stay the same.

```csharp
public static readonly Property<string> Host     = new("Cctv.Host")     { Required = true, MaxLength = 255 };
public static readonly Property<int>    Port     = new("Cctv.Port")     { Initial = 8000, Min = 1, Max = 65535 };
public static readonly Property<Secret> Password = new("Cctv.Password") { Read = Management };
public static readonly Property<string> Firmware = new("Cctv.Firmware") { Write = Permission.Nobody };   // only the server
public static readonly Refs             Channels = new("Cctv.Channels") { To = () => [Channel] };
```

### Values

- A value is a string, a `bool`, a number, a date, a time, a duration, an enum member, a `Uuid`, a `Secret`, or a record or immutable array made of these, without secrets. It never changes, two values are equal if their JSON is equal, and the JSON takes at most 64 KiB.
- Only `Ref`, `Refs` and `Refs<T>` refer to nodes. A `Uuid` in a value is just a value, and Strom does not know that it means a node.
- A stored value that the declared type cannot hold any more, such as a member an enum has lost, reads as if there were none.
- Nodes can be looked up by what they hold, without declaring an index: `Where(Host, "10.0.0.8")` finds those with exactly this value, `Where(Core.Tags, "Entrance")` those with this key, `Where(Channels, id)` those that name this node. Secrets, records, arrays and the values of a map cannot be looked up; trying is refused (`Invalid`).

### What follows

- **Edits of different things never conflict.** Every property, every tag and every member of a list is a cell of its own.
- **A new property needs no migration.** At the first start with it, every node gets its initial value, which may be computed from what an older property held.
- **A new default changes no node there is,** since each already has the value it was given.
- **What was cleared stays cleared.** Clearing writes that there is nothing, which is not the same as never written.
- **An older version of a module does no harm.** It ignores the facts it does not declare, and they are there again for the newer one.
- **What drivers report costs no disk,** as most of it is `Memory`.

---

## Nodes

**N1.** A node has an **id**, a **type** and a **parent** from the moment it is created, and they never change. The id is a random `Uuid`, which whoever creates the node may choose; one that is taken, if only by a node that is not there, is refused (`Conflict`). Only the **root** has no parent, and its id is the same on every server. No node is more than 100 levels below it.

**N2.** A node **exists** as long as what it cannot be without exists: its type (that is, its module is loaded), a parent of a type it may be under, and the nodes its `Essential` references name. Nodes that need only each other hold each other up. The root always exists.

**N3.** What does not exist is **not there**, not even for the server: no one reads it, finds it, writes it, names it or sends a signal on it, and no rule is checked on it. Its facts stay: once it exists again, it is as it was.

**N4.** **Deleting** a node takes out for good, in the same commit, the node, what cannot exist without it, and the references to all of it. What a commit creates exists after the commit. An essential reference cannot be cleared, and changes only to a node that exists. The root cannot be deleted.

**N5.** Whoever writes a reference names a node that is there for them, of a type in `To`, on which they hold `Needs`. A reference to a node that is not there for someone, or is not of a type in `To`, is not there for them either: they do not read it, and by taking it out they change nothing. It is back when the node is. Writing another node into a `Ref` replaces what it held, seen or not.

**N6.** An administrator can have what a module that is not loaded has left taken out for good: its nodes, as a delete takes them out, and its properties of other nodes. That changes nothing anyone sees.

Besides their types' properties, all nodes have `Strom.Type` and `Strom.Parent`. Whoever sees a node reads them.

`engine.ForgetAsync(module)` takes out what a module has left, and is refused while the module is loaded.

```
root
├── boss, administrators          Strom.Account, Strom.Role
└── Region North                  Strom.Ambit
    ├── tom, technicians
    └── Site A                    Strom.Ambit
        ├── olga, operators
        ├── Recorder 1            Cctv.Recorder
        │   ├── Channel 1         Cctv.Channel
        │   └── Channel 2
        └── Entrances             Cctv.Group, which names channels 2 and 1, in this order
```

### Reading

Everything is in memory, so reading is an ordinary call. A scope reads as below. So does `engine.Read()`, which is the world as it is now, and `engine.Read(account)`, which is an account's view of it.

```csharp
Node recorder = reader.Get(id);                       // Find(id) returns null where Get refuses with NotFound
string? host = recorder.Get(Host);                    // null: there is none, or not for whoever reads
Tag? tag = recorder.Get(Core.Tags).GetValueOrDefault("Entrance");
IReadOnlyList<Uuid> ids = group.Get(Channels);        // in the order of their ranks
IEnumerable<Node> channels = group.Targets(Channels); // the same as nodes
Node? shown = tile.Target(Shown);
Node? ambit = recorder.Parent;
IEnumerable<Node> children = recorder.Children;       // in no particular order
IEnumerable<Node> recorders = reader.OfType(Recorder);
long sequence = reader.Sequence;                      // the commit that it reads
IReadOnlyList<Fact> facts = recorder.Facts();         // its type, parent, Strom.May and what the reader reads, as a message carries them
```

### What follows

- **What becomes of a reference when its target is deleted** is settled by what it is:

  | Declared as | The target is deleted | In Strom 4 |
  |---|---|---|
  | `Ref`, `Refs` | It leaves the reference. | `SetEmpty` |
  | The same, `Required` | Refused, if that leaves the reference empty and the node that refers does not go with it: the rule is worse than before. | `Restrict` |
  | `Ref`, `Essential` | The node that refers goes with it. | `Cascade` |

- **Deleting an ambit is one write,** whatever it holds, and one entry in what its followers are sent. The store is told what each cell it takes out held, secrets aside, as with any change, so the audit log tells what was deleted.
- **A module that is not loaded needs no rules of its own.** Its nodes are not there, everything else goes on, and they are back when it is loaded again. They protect nothing either: an ambit can be deleted, and what the module has in it goes with it.
- **The order of the writes in a commit does not matter.** A recorder is created before or after its channels, and a tile is deleted before or after the channel it needs.
- **A creation can be repeated** by a client that does not know whether it succeeded: it uses the same id again, and gets a `Conflict` that names the id if it did. A node that has been deleted since is created again, as a delete leaves nothing of it, its id included.

---

## Views

**V1.** A client gets everything through its account's **view**: what it reads, finds and follows, the results of actions, signals and refusals. What the account does not see is not there for it, just as in N3.

**V2.** An account **sees** a node that exists if a permission it holds there does something on the node, or on one that may be under it. It also sees the nodes above itself, and above each node that one of its roles lists and lets it see, so that it can be shown the way there. A permission **does something** on a node if, by the declarations of its type, it reads or writes one of its properties, invokes one of its actions, brings one of its signals, manages it, or is needed to name it.

**V3.** An account reads a property of a node it sees if it holds the property's `Read` there. Of a `Secret`, accounts read only that it is set.

**V4.** The server sees everything that exists, and holds every permission everywhere. Some permissions are Strom's own:

| Permission | Who holds it |
|---|---|
| `Permission.Anyone` | Whoever sees the node |
| `Permission.Nobody` | Only the server |
| `Permission.Self` | Every account, on itself and on everything under it |
| `*` | Whose role lists it: every permission, those of modules loaded later included |

**V5.** A view also says what its account may do: `node.May` are the permissions it holds on the node, of those that do something on it or create something under it.

### What follows

- **No one can tell a hidden node from one that never was.** Both are refused with `NotFound`, also as the target of a reference or an argument, and a search finds neither. Only who already knows the id of a node can learn that it is still taken, by creating one with it.
- **Commit numbers tell that something has happened,** but not what: they count every commit, those that change nothing an account sees included. A client needs them to wait for its copy.
- **The way to a node shows little:** on nodes where an account holds nothing, it reads what `Anyone` reads, usually names, tags and states.
- **Operators see no roles and accounts,** as none of their permissions does anything there. The administrators of the server, who are accounts under the root, are seen by those who may do something with accounts there, and by no one else.
- **A role whose permissions do nothing on its nodes shows nothing,** and neither does one without permissions.
- **A new node needs no grants.** Every role that reaches its parent reaches it.
- **Clients compute no access.** With `May` and the declarations they know which fields to open for editing, which actions to offer, and which nodes to offer for a reference: those of a type in `To`, with `Needs` among their `May` if it has one. Only what A3 refuses they learn by trying.
- **A search finds a node only by what the account reads there,** so no one finds the recorders whose user name is `admin` without reading user names.
- **What is kept under accounts makes accounts visible** to those who may do something with it. Types under accounts therefore use `Permission.Self`.

---

## Rules

**R1.** A **rule** belongs to a type, or to an extension of one (M2). For a node of the type it says how badly it is broken there, or 0 if it holds. It is a pure function of the node and of what can be reached from it, and it reads everything, whoever commits. It knows no time, no device and no file.

**R2.** No commit makes a rule worse on any node. What is broken when the server starts is accepted as it is.

**R3.** A refusal names each rule that would be worse, with its node, if the account sees the node. Of those on nodes it does not see, it says only that data the account cannot see are in the way; if that is all it says, it is a `Conflict`.

```csharp
public static readonly Rule OwnHost = new("Cctv.OwnHost", "has a host and port of its own", n =>
    n.Where(Host, n.Get(Host)).Count(o => o.Id != n.Id && o.Parent == n.Parent && o.Get(Port) == n.Get(Port)));
```

### What follows

- **No one says when a rule is to be checked.** The kernel knows what a rule has read, and checks it again when that changes, wherever the change is made: at the other recorder, at the parent, at a node that is deleted.
- **`Required` and the limits are rules,** and hold for everyone who writes, the server included.
- **A rule added to data that break it stops no one's work.** Unrelated edits go on, and the data can be mended, but not made worse.
- **A rule sees the result of a commit,** not its steps, and nothing of what was before. What depends on the old value, such as a step from one state to another, is an action (see [Recipes](#recipes)).
- **A refusal can hint at what is hidden,** since rules read everything: whoever tries a login learns that it is taken. The author of a rule decides that by what it looks at.
- **What is broken can be listed.** `engine.Broken()` gives each rule and limit that does not hold, on which node, and how badly: what the start has accepted (R2), such as what a rule that was added finds.
- **A rule is as fast as what it reads.** `OwnHost` looks the host up, and takes the same time among ten recorders and among ten thousand. Reading all siblings instead would check every one of them again, each reading all others, whenever one changes.

---

## Scopes

**S1.** A **scope** reads one world, the one there was when it began, with its own writes on top. Until it commits, it changes nothing.

**S2.** Its commit is refused with `Conflict` if anything it read has changed since, as its account reads it now. What it has only written, it has not read, and what is as it was again has not changed.

**S3.** Commits happen one after another, each as a whole or not at all. What a commit keeps is on disk before anyone sees it.

**S4.** A scope acts for the server, or for an account. For an account it reads the account's view, and every write needs a permission on the node: the property's `Write`, or the type's `Manage` to create or delete it. The initial values of a new node are not its creator's writes, and what a delete takes out besides the node is not its deleter's. A scope may also act for an account **as the server**: it then sees everything and needs no permission.

**S5.** A commit is judged with what the account may do at that moment. Each node is judged as it was before the commit, or, if the commit creates it, as it becomes.

| A scope offers | |
|---|---|
| `Get`, `Find`, `Where`, `OfType` | Reading, its own writes included |
| `Create(type, parent, values, id)` | A new node, with initial values for what `values` leaves out, computed in the order of the type's properties |
| `Set`, `Clear` | One value |
| `Put`, `Remove` | One element of a map or a list. In a list: at the end, or `before:` or `after:` another one that is in it, else `Conflict` |
| `Delete` | A node, with what goes with it (N4) |
| `Send(node, signal, values)` | A signal, sent if the commit succeeds (see [Actions and signals](#actions-and-signals)) |
| `Expect(node, property, seen)`, `ExpectNothing(node, property)` | `Conflict` unless the property, or one element of it, holds this, or nothing: what a person saw when they decided |
| `Problems()` | What a commit would be refused for now |
| `Renew()` | A new scope with the same writes on the world as it is now. What was read before does not count any more, and the initial values of new nodes are computed anew. |
| `CommitAsync()` | The number of the commit |

```csharp
var id = Uuid.NewRandom();
await engine.DoAsync(s =>                                        // for the server; DoAsync(work, account) for an account
{
    s.Create(Recorder, ambit, v => v.Set(Host, "10.0.0.8"), id);  // Port and Name get their initial values
    s.Create(Channel, id, v => v.Set(Core.Name, "Gate"));
});
```

`DoAsync` begins a scope, does the work and commits. On `Conflict` it does the work again, up to four times. It is for work that only reads and writes nodes. Whoever also talks to a device begins a scope with `engine.Begin(...)`, and uses `Renew`.

### What follows

- **An update cannot get lost,** not even by mistake. Whoever computes a value from what they have read is refused if that has changed, and `DoAsync` computes it again.
- **What a handler has checked still holds when it commits.** This goes for lists of children and for searches too: two handlers cannot both take the last free name.
- **What drivers report makes no edit fail.** They write without reading, to cells that people do not edit.
- **A permission that is revoked while a handler runs stops its commit.**
- **What has gone meanwhile is refused with `NotFound`,** for the server too. Whoever does not mind asks first: `if (s.Find(id) is { } node) ...`.
- **A form is a scope that never commits.** It shows the initial values of a new node, and `Problems()` says what is wrong with it.
- **A scope holds nothing:** no lock, no connection. It need not be closed. The older it is, the likelier is a `Conflict`.

---

## Followers

**D1.** A **follower** follows the whole view of an account, or, for the server, the whole world. Each message is the difference between what the follower was sent last and what there is now: first the nodes that are gone, each with everything under it in the follower's copy, then the facts that are new, different or gone. So after each message, the copy is exactly the view at the message's commit, whatever made the difference and however many commits have passed since the last message.

**D2.** A **signal** reaches every follower that holds the signal's permission on its node, with the state of the commit that sent it, or of a later one. It is not kept: a follower that is too far behind is told that it has missed signals.

```csharp
var follower = engine.Follow(account);                           // engine.Follow(null) for the server
await foreach (var change in follower.ReadAllAsync(cancelled))   // waits until something is different
    Show(change);                                                // nodes with the facts that are new, different or gone, and signals
```

`follower.Next()` returns the message for now without waiting, or null if nothing is different. `follower.Different` completes when there may be one, which is after the next commit. A message (`Change`) holds the number of the commit that the copy reaches with it, the nodes that are gone, the facts, the signals, and whether signals were missed. A `Copy` applies messages in their order, and reads like a view.

### What follows

- **Reading is following once:** the first message is everything there is to see.
- **There is one kind of message,** for edits, deletes, and permissions given and taken. A user who gets a role is sent the nodes they see now, one who loses it loses them, and the copy of a disabled account empties. Nothing has to be loaded again.
- **No one is sent, or can notice, what they may not read.** A commit that changes nothing in a view makes no message.
- **No queue overflows.** A client that is slow, or wants fewer messages, gets fewer and larger ones, and skips what was in between. What no one may miss is therefore a fact, such as a counter or a time.
- **Signals are not merged as facts are.** A follower receives every signal whose permission it holds on the signal's node, unless it falls too far behind (D2). What happens often on many nodes, such as motion, is therefore better kept as a `Memory` fact, which a slow client receives only in its latest state. Signals suit what is rare.
- **A deleted node is one entry,** without what was under it. References to it elsewhere are gone in the same message.
- **Showing something needs no request.** When a user opens a node in a tree, a detail view or a search, the client reads its copy, which already holds everything the account sees. A search of the copy finds the nodes that a search on the server would find at the commit the copy has reached, because both find a node only by what the account reads there.
- **Services follow too,** for the server: they see everything, secrets included, and need no events of their own (see [Recipes](#recipes)). Every commit that changes anything makes a message for them, so a service compares what it runs with what is there, and does nothing where the two match. They get no `May`, because the server may do everything.
- **A client reads its copy like the server reads a world,** with the same `Node`: `Get`, `Children`, `Where`. Every reference in the copy names a node that is in the copy, because a reference to a node that the account does not see is not there for it (N5).

---

## Roles and accounts

**A1.** A **role** grants each of the permissions it lists on each of the nodes it lists, and on everything under them. An **account** can do what its roles grant, each role for itself, as long as it is enabled; otherwise it sees nothing. A permission may imply others of its module, which are granted with it.

**A2.** Neither a role nor an account reaches beyond the node it is under. A grant on a node above that one counts as a grant on that one, and a grant anywhere else outside it counts for nothing.

**A3.** No one writes a role or an account that can do more than they can: none of its properties, and they do not create it, nor delete it or what it cannot exist without. What counts is all it could **ever** do, as it was before the commit and as it is after it, against all that they could ever do before the commit. *Ever* includes what has no effect now: the roles of a disabled account, and permissions and nodes of modules that are not loaded. Actions that act as the server are bound by this too; only what acts for no account is not. A refusal names each such role and account that the account sees; of the others it says only that data the account cannot see are in the way, as in R3.

**A4.** The root has a rule: someone can always sign in as its administrator. That is an account directly under the root which is enabled, has a password, and has a role that grants `*` on the root.

| Type | Under | Its own properties | `Read` | `Manage` |
|---|---|---|---|---|
| `Strom.Root` | | | `Anyone` | `Strom.ManageAmbits` |
| `Strom.Ambit` | Root, ambits | | `Anyone` | `Strom.ManageAmbits` |
| `Strom.Role` | Root, ambits | `Strom.Nodes` (`Refs`), `Strom.Permissions` (`Map`, by name) | `Strom.SeeAccess` | `Strom.ManageRoles` |
| `Strom.Account` | Root, ambits | `Strom.Login`, `Strom.Password`, `Strom.Enabled`, `Strom.Roles` (`Refs`) | `Strom.SeeAccess` | `Strom.ManageAccounts` |

An **ambit** is the extent of an authority: a part of the tree with accounts and roles of its own, such as a region, a site, a customer or a department. Ambits may hold ambits.

All four have `Strom.Name` (required, at most 255 characters) and `Strom.Tags` (a `Map<Tag>`: a value and a description by name), which `Anyone` reads. `ManageRoles` and `ManageAccounts` imply `SeeAccess`, and `ManageAccess` implies both. An account needs a login, without capitals (sign-in ignores them), that no other account on the server has, as only accounts sign in: three rules. `Strom.Password` holds a hash of the password, which no account writes: those who manage an account set it with the action `Strom.SetPassword`, and every account changes its own with `Strom.ChangePassword` (`Self`), which asks for the current one ([Sign-in](strom_sign_in.md)).

### What follows

- **No one can give what they do not have,** or take away from someone who has more: not with a role, a login, a password, a new account or a delete. An attacker who takes over every account they can never gets more than they began with.
- **A role of an ambit can be given to the accounts of an ambit under it,** and grants them the same in that ambit only: a region's role, to a site's accounts. Roles need not be copied from ambit to ambit.
- **There is no superadmin type.** An administrator of the server is an account under the root with a role that grants `*` there, and one of an ambit is the same under the ambit.
- **Who manages accounts needs all that these accounts can do.** Their own role therefore grants what the roles they manage grant, and `ManageAccounts`.
- **An auditor** has `SeeAccess`: they see roles and accounts, and change nothing.
- **Who deletes an ambit needs all that its roles and accounts can do,** as they go with it. A technician who manages ambits but cannot do everything cannot delete one that has an administrator of its own. As technicians do not see accounts, they are told only that data they cannot see are in the way.
- **The first administrator** is created by the program that sets up the server. Until then the rule of the root is broken, which is accepted, as the server has started like that.

---

## Actions and signals

**C1.** An account invokes an **action** on a node it sees, if it holds the action's permission there and the action's `When` holds: conditions on the node's own properties, each naming the values it may have. They are checked on what the node holds, whether or not the caller may read it.

**C2.** The arguments and results of an action, and what a signal tells, are **properties** too, with the same shapes, limits and references. They belong to no node, so `Read` and `Write` do not count. An argument that is left out gets its initial value, computed from the node of the action. Naming a node in an argument needs the action's permission on it, unless the argument has its own `Needs`.

**C3.** The handler of an action has a scope that acts for the caller, or for the caller as the server if the action says `AsServer`. It commits once, when the handler has returned results that fit their declarations; results that do not fit are a fault of the handler. If anything fails, nothing was written.

```csharp
public static readonly NodeAction Identify = new("Cctv.Identify", DeviceInfo)
{
    When = [State.Is(RecorderState.Online)], Results = [Firmware], AsServer = true,   // the caller may not write Firmware
};

// on the server
server.Handle(Cctv.Identify, async c =>
{
    var host = c.Node.Get(Host);
    var firmware = await drivers.AskFirmwareAsync(c.Node.Id, c.Cancelled);            // takes a while
    c.Renew();                                                                        // the world as it is now
    if (c.Node.Get(Host) != host)
        throw new Refused(Why.NotNow, "Cctv.HostChanged", "The recorder has another host now.");
    c.Scope.Set(c.Node.Id, Firmware, firmware);
    c.Results.Set(Firmware, firmware);
});
```

### What follows

- **Creating, deleting and editing need no actions.** `Manage` and `Write` say who does it, rules say what is valid, and the one write operation that clients have does it all. Actions are for the rest: devices, computations, steps that need checks.
- **Clients build forms for actions like those for nodes,** as arguments are properties, and can say why an action is not available, as `When` is data.
- **`When` is checked when the action is invoked.** A handler that needs it to hold when it commits reads the property in its scope.
- **A handler that acts for its caller needs no checks of its own.** It sees and writes what the caller may.
- **What a handler has done to a device is not undone** if its commit is refused. It therefore writes when the device has answered, and little.
- **Arguments and answers go through the view.** An argument that names a hidden node is refused with `NotFound`, and an answer leaves a hidden node out.
- **Clients send no signals.** What one client has to tell others goes through an action, whose handler sends it.

### What a client can do

A client gets the answer to a commit or an action once its copy has reached that commit, so it never shows the world from before its own change.

| A client | With |
|---|---|
| Reads, and keeps its copy up to date | A follower for its account |
| Searches | `Where` and `OfType` in its account's view |
| Writes | A list of writes and expectations, done in one scope for its account, with `DoAsync` |
| Shows a form | The same without the commit (`Problems()`), or an action's arguments without the call (`engine.FormOf`). The answer holds the initial values and all problems. |
| Invokes an action | C1 to C3, with `engine.InvokeAsync(account, node, action, arguments)`. The answer has the results, and the number of the commit, or of the last one if the handler wrote nothing. |

**Names and JSON.** A client names types, properties and actions, and sends values as JSON. So the reader's `OfType`, `Where`, `WhereKey` and `WhereNode`, the scope's `Create`, `Set`, `Put`, `Remove` and `Expect` (where `null` expects nothing), and the engine's `InvokeAsync` and `FormOf`, with the arguments as a values object, also take names, ids and JSON. They deserialize the JSON strictly ([W9](strom_values_and_names.md)), and refuse a name that no loaded module declares (`Invalid`). `engine.Schema` finds each declaration by its name (`FindType`, `FindProperty`, `FindAction`, `FindSignal`, `FindPermission`). `new Values()` makes a values object outside a scope, and `ToJson` and `FromJson` serialize and deserialize it.

---

## Modules

**M1.** A **module** has a name, and brings permissions, types, extensions, and handlers for its actions. Several types may have the same property, rule, action or signal. The names of all it declares start with its name and a dot. A name is made of letters and digits, in parts with dots between them, each starting with a capital; that of a module is one part. A name keeps its meaning for ever: that of a property also its shape and the type of its value. Clients translate names. Until they do, each descriptor has an English `DisplayName`, by default made from its name (`Cctv.LiveView`: "Live view").

**M2.** An **extension** adds properties, rules, actions and signals to a type of another module, with a `Read` and a `Manage` of its own for the properties that name no permission.

**M3.** A module that does not fit is not loaded, and neither is one that uses what it declares. The start reports which and why, and the program that starts the server decides whether it goes on. What does not fit:

- a name that is used twice, is not made as M1 says, or does not start with its module's name; a property's name with two shapes or types of value
- a type, a permission or a property that is used and whose module is not loaded; a permission that implies one of another module
- a property whose type is no value (see [Values](#values)), a limit that is not for its type, such as `MaxLength` for a number, and a `Pattern` that is no pattern
- an `Essential` reference that is `Memory` or has no `To`; a type that is kept under a type that is `Memory`, or with an essential reference to one
- a `Required` property of an extension without an initial value: whoever creates the node need not know the module
- an action without a handler, or whose `When` is about a property that its type does not have

A server starts in this order: it loads and checks the modules (M3), reads the facts that are kept (F4), writes the initial values that are missing (F3), also of nodes that are not there, checks every rule and accepts what is broken (R2), starts the services, and lets clients in.

| `Server` | |
|---|---|
| `new Server(store)` | With what keeps the facts on disk. Without it, nothing is kept. |
| `Load(module)`, `Handle(action, handler)` | The modules, and the handlers of their actions |
| `NotLoaded` | What does not fit, and why (M3) |
| `Time` | The clock, which the engine gives as `engine.Time` |
| `LogLength` | How many commits a follower may be behind and still get every signal, and a message made from the nodes those commits touched: 100 000 |
| `OnFault` | Where the faults of modules go (see [Errors](#errors)) |
| `StartAsync()` | The engine, with which everything else is done |

What keeps the facts is an `IStore`, with two methods. `LoadAsync` gives every fact that is kept, and returns the number of the last commit, so that numbers go on after a restart. `SaveAsync` keeps a commit as a whole, the facts it writes and those it takes out, and returns when they are on disk (S3). With them it is told what only the kernel knows, for the audit log: when the commit was made, for which account and whether as the server, by the handler of which action on which node, what each of its cells held before, and which properties hold secrets, as the secrets it writes are in clear text in facts. The audit log keeps no secret, so what a cell held before is not given if it is a secret, or if no loaded module declares its property, as the kernel cannot tell whether it is one. So [Persistence](strom_persistence.md) can keep a commit and its record in one transaction, and Audit needs nothing more from the core. A commit that keeps nothing, such as one that writes only `Memory`, is not given to the store.

```csharp
public sealed record StoredCommit(
    long Number, DateTimeOffset Time,
    Uuid? Account, bool AsServer,               // whom it was made for; null: the server itself
    ActionCall? Action,                         // the action whose handler made it, and the node it was invoked on
    IReadOnlyList<Fact> Written, IReadOnlyList<Fact> TakenOut,
    IReadOnlyList<Fact> Before,                 // what those cells held before, where they held something; never what may be a secret
    IReadOnlySet<string> Secrets);              // the properties among all these facts that hold secrets, or held them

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

C# gives static fields their values in the order in which they stand. What is used directly therefore comes first, as the properties do here, and types name each other in functions (`Under`, `To`).

### What follows

- **Declarations are data.** All but the functions of rules, of initial values and of handlers can be sent to clients, which show and edit nodes of types they have never heard of.
- **A module needs no node of its own.** Its nodes are directly under ambits, what it keeps for an ambit is on the ambit, and what it keeps for the server is on the root.
- **Modules do not get in each other's way.** Each adds its own properties, with its own permissions, to the same ambit.
- **Clients use the same declarations.** A module keeps them in an assembly of their own, and its handlers, which need the server, in another.

---

## Errors

A refusal has a reason, a name for translation, an English text, and what it is about: nodes, properties, rules. A handler throws one with `new Refused(why, name, text)`; one with several problems is made from their list.

| Reason | When |
|---|---|
| `NotFound` | A node is not there for whoever asks, be it the one asked about, a parent, or the target of a reference or argument. |
| `Forbidden` | They see the node, but do not hold the permission, or would change what can do more than they can (A3). An account that is disabled or deleted gets this for whatever it asks. |
| `Invalid` | It does not fit the declarations, or makes a rule worse on a node they see. All such rules are named. |
| `Conflict` | Something it was based on has changed (S2, `Expect`), an id is taken (N1), or data they cannot see are in the way (R3, A3). |
| `NotNow` | The action's `When` does not hold, or its handler says that it is not possible now: a device does not answer. |

They are looked for in this order: first whether what the scope read has changed, then what the account may, then the rules. Reasons of the transport, such as a cancelled call, belong to its document.

**Faults of a module** go to `OnFault`, and stop nothing else. If a handler throws something that is no `Refused`, refuses with a name that is not made as names are or starts with the name of no loaded module, or returns results that do not fit, the caller gets `Failed`, which says only that something went wrong. A formula for an initial value that throws gives none, so the next start tries it again. A rule that throws counts as broken as badly as can be: where it held before, the commit is refused (`Invalid`), and at the start it is accepted like any broken rule (R2).

---

## Recipes

**Which kind of data holds what.** Each kind of information has one place in the core:

| Information | Kept as | Because |
|---|---|---|
| What people configure, such as a host, a name or a retention time | A property | It is kept, rules check it, and the audit log records each change. |
| What a device or service reports about the present, such as whether a recorder is online or a channel sees motion | A `Memory` property that only the server writes (a state, see below) | A client that falls behind receives only the latest value, and after a restart the service reports it again. |
| What no one may miss, such as an alarm | A node for each occurrence, or a counter on the node that raises it | Facts are merged without losing anything, and they are kept. |
| A rare event that clients show as it happens, and that may be missed, such as a recorder restarting | A signal | It reaches every follower that holds its permission, but it is neither kept nor merged (D2). |
| What needs a device, a check, or the old value of a property | An action | Its handler checks and writes in one scope (C3). |

**The next free name.** A form shows it before anything is created. If two create a recorder at once, the second is done again with the next name.

```csharp
Core.Name with { InitialFrom = n => Enumerable.Range(1, int.MaxValue).Select(i => $"Recorder {i}")
                     .First(name => n.Parent?.Children.All(c => c.Get(Core.Name) != name) ?? true) }
```

**A list that several people arrange.** Each change is one cell, so two people can arrange the list at the same time, and members that one of them does not see stay in their place.

```csharp
s.Put(group, Channels, channel, after: other);
```

**A node in use cannot be deleted.** What uses it is a node that requires it. As it is `Memory`, a restart ends the use.

```csharp
public static readonly Ref Recorded = new("Cctv.Recorded") { To = () => [Recorder], Required = true };
public static readonly NodeType Session = new("Cctv.Session")
    { Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Permission.Nobody, Memory = true, Properties = [Recorded] };
```

**A property gets another name or type.** The new one starts with what the old one holds. A server that goes back to the older version still has the old one; what is changed there is not carried over later, as the new one has already been written.

```csharp
public static readonly Property<TimeSpan> Timeout = new("Cctv.Timeout")
    { InitialFrom = n => TimeSpan.FromSeconds(n.Old<int?>("Cctv.TimeoutSeconds") ?? 10) };
```

**A state** is an enum property that is `Memory`, that `Anyone` reads and `Nobody` writes (`State` above). A type may have several, and types may share one.

**Who may write tags** is for the type to say: `Core.Tags with { Write = LiveView }`.

**A layout** is a node with a `Refs` (`Group` above). A channel may be in several, which changes nothing about its place in the tree and about who sees it. If `To` lets groups name groups, there can be circles, so clients open them one level at a time.

**Everyone's own nodes** are under their account. Others do not see them, those who manage accounts included, unless they hold `*`.

```csharp
public static readonly Refs Favourites = new("Cctv.Favourites") { To = () => [Channel], Needs = LiveView };
public static readonly NodeType FavouriteList = new("Cctv.FavouriteList")
    { Under = () => [Core.Account], Read = Permission.Self, Manage = Permission.Self, Properties = [Core.Name, Favourites] };
```

**What needs more than a permission,** such as a free licence or a certain old value, is an action. The type's `Manage`, or the property's `Write`, is `Nobody`, and an action with `AsServer` checks and writes. Its scope has read what it checked, so two calls cannot both use the last licence.

**A handler that talks to a device** reads, asks the device, calls `Renew`, checks what it must, and writes (`Identify` above).

**A service that keeps something running for each node,** such as drivers, compares what runs with what is there. It need not know what has happened.

```csharp
var follower = engine.Follow(null);                                   // wakes after every commit that changes anything
await foreach (var _ in follower.ReadAllAsync(stopping))
{
    var there = engine.Read().OfType(Cctv.Recorder).ToDictionary(r => r.Id);
    foreach (var id in drivers.Running.Where(id => !there.ContainsKey(id)).ToList())
        await drivers.StopAsync(id);
    foreach (var recorder in there.Values)
        await drivers.RunAsync(recorder.Id, recorder.Get(Host), recorder.Get(Port), recorder.Get(Password));   // nothing to do if it runs like that
}
```

**Something no one may miss,** such as an alarm, is a fact: a node for each alarm, or a counter on the node that raises it. A signal may go with it.

**A client that lost its connection while it was writing** sends the same again. What it created is refused with a `Conflict` that names its id if it was there already, and an edit with `Expect` is refused if it was made already, which the client sees in its copy.

---

## Testing the laws

The kernel is tested against the statements themselves, with random commits, besides the usual examples:

| Test | Checks |
|---|---|
| Followers for accounts and for the server, some far behind, are sent messages at random times, while random commits change the world and the accounts' access. | The copy is the view read anew (D1), and is read the same way |
| After every commit, all rules are computed anew. | The kernel checked every rule that the commit affects, and none is worse (R2) |
| Someone takes over every account they can, and writes and deletes at random through all of them. | None of these accounts can ever do more than the first could (A3) |
| Scopes that read and write the same nodes overlap at random. | The result is that of the same work done one after another (S1 to S3) |
| An account tries the same in two worlds that differ only in what it does not see: searches, commits, actions. | It gets the same (V1), but for refusals by rules and by A3 |
| Nodes are deleted with what is under them, what needs them and what names them. | Nothing of them is left, in the world or in the store, and their ids can be used again (N4) |
| What a module that is not loaded has left is taken out. | No view changes (N6) |
| Nodes are put at random places of a list. | There is a rank between any two, and the list keeps the order in which they were put (the shape `Refs`) |
| Eight threads add to one value, while others read, follow, and wait for a slow disk. | Nothing is lost, a reader sees a commit whole or not at all, copies end as the view, and commits are kept in their order (S1 to S3, D1) |
| Commits are made for accounts, as the server, by actions and by the server itself: of values, secrets, deletes and elements taken out, and of forgetting a module. | The store is told for each when, for whom, by which action, what its cells held before, never what may be a secret, and which hold secrets, and is given no commit that keeps nothing |
| Statements are taken out of the kernel, one at a time. | At least one test fails for each |

The laws were first tried in this way in a small model, and changed where they failed. The kernel in `Strom` passes the same tests, in `Strom.Tests`. Of 140 statements taken out of it or changed, one at a time, each made at least one test fail but five, which did nothing that anyone could see; they are no longer in the kernel.

The kernel's tests use an `IStore` that keeps the facts in memory. The database is tested with [Persistence](strom_persistence.md#testing-the-laws)'s store, in `Strom.Sqlite.Tests`. The network is not in the core.

---

## Decisions

Most of these differ from Strom 4. All were confirmed before the kernel was built on them.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **Followers get states, not histories.** | No queues that overflow, no order of events, nothing to load again. | A door that opens and closes between two messages was never open for that client. What must not be missed is a fact, such as a counter. A signal reaches everyone but those too far behind. A full history would be an eighth part. |
| **A follower follows its account's whole view.** In Strom 4, and in the Gateway as first built, a client chose the nodes and properties it followed. | One kind of follower and no request to say what to follow. Nothing is loaded on demand, every reference in a copy resolves, and a client can search its copy itself. After a lost connection, the client only connects again. | Every connection receives the whole view first, and again after each reconnect: in the core's example world, an account that may do everything receives 110 000 facts, which is 6.5 MB of JSON (0.76 MB compressed), computed in about 330 ms. Every commit that changes something an account sees makes a message for each of its connections, and a service wakes after every commit that changes anything. Each signal reaches everyone who holds its permission, so what happens often is kept as a `Memory` fact. Choosing what to follow again would bring parts back, each with a depth and a list of properties. |
| **A world is kept in memory** as a whole. | Scopes and followers read worlds that no one changes under them, and reading is an ordinary call. | Memory grows with the number of facts: in the kernel, 1 000 recorders with 20 channels each (88 000 facts) take 21 MB, with rules and indexes. Loading parts on demand would change the API: reading would be asynchronous everywhere. |
| **A handler reads one world,** and calls `Renew` after it has waited for a device. | What it read is either still so, or its commit is refused. | A handler that forgets `Renew` often gets a `Conflict`, which tests show. |
| **Who writes a role or account can do all it can** (A3). Strom 4 compares only what an edit adds or takes away. | One statement instead of the delegation rule, the rules about credentials and those about what has no effect. | A manager cannot even rename, disable or delete an account that can do more than they can, nor delete an ambit that holds one, which Strom 4's `RemoveSite` does without asking. An exception for taking away would need a list of what takes away. |
| **Deletes are final,** as in Strom 4. A delete takes out the node, what cannot exist without it and the references to all of it, in its own commit. | Nothing stays on the disk that no one sees, and nothing has to be cleaned up later. The record of the delete holds what it took out, secrets aside, as the record of every commit holds what was before. | A delete cannot be undone, but by hand, from the audit log or a backup. A large delete is a large commit, which the store keeps in one transaction. Undoing would need what was deleted to be kept, as an earlier draft did for 30 days, with a cleanup, a setting, and restores judged like creations. |
| **There is no `Visible` permission.** A node is seen by whoever can do something there. | One way to be seen, and roles and accounts need no rules of their own to stay hidden. | A role that only shows needs a permission that only reads, which modules have anyway (`LiveView`, `DeviceInfo`). |
| **What is not loaded protects nothing.** In Strom 4, a delete fails if it would take along nodes of a module that is not loaded. | Nothing can block a delete that no one can see, and no tool is needed to unblock it. | While a module is missing, what it has in an ambit is deleted with the ambit, for good, and the record of the delete lacks what that held, as no loaded module declares it (see the row on secrets). Refusing that would be a statement more. |
| **The server writes only what is there** (N3). | No stray facts, and the same statement for everyone. | A service that reports on a node deleted a moment ago is refused, and asks first or ignores it. |
| **A node under a parent it may no longer be under is not there.** | Whoever sees a node can then always see the way to it. | Who takes a type out of `Under` hides the nodes under it, until it is back. |
| **Names are ids.** Strom 4 derives UUIDs from names. | One identifier less. A name could not change there either. | Names are chosen once. `DisplayName` and translations can change. |
| **No versions, no migrations.** | Initial values and `Old` cover new, renamed and converted properties, in both directions of an update. | A property's value never gets another type under the same name. What turns one node into several is a service. |
| **Initial values are written.** They are not looked up in the declaration when someone reads. | Rules, searches and followers know one kind of fact. | A new property writes one fact for every node at the first start, and a changed default reaches only new nodes. |
| **Arguments, results and payloads are properties,** not classes. | One way for limits, references, secrets, defaults and forms. | Handlers write `c.Arguments.Get(From)` instead of `p.From`. References are never inside records: an answer that says something about each of several nodes is a `Refs<T>`. |
| **Clients create, edit and delete directly.** In Strom 4, creating and deleting are actions of each module. | No `AddRecorder` and `RemoveRecorder` for every type, and forms work for all. | What creating must do besides writing nodes, such as asking a device, is an action (see [Recipes](#recipes)). |
| **`When` is data,** about the node's own properties, and checked once. | Clients can say why an action is not available. | Other conditions are checked by the handler (`NotNow`), and the client learns of them by trying. |
| **Handlers act for their caller** unless the action says `AsServer`. In Strom 4 they may write everything. | Forgetting a check gives no one anything. | Actions that write what their caller may not are marked, and reviewed. |
| **Modules extend types of others.** In Strom 4 each has a node of its own in every site. | No nodes to create, hide or repair when a module comes or goes. | An ambit has the properties of all modules. The prefix keeps them apart. |
| **Seeing access is a permission of its own** (`SeeAccess`), and roles and accounts are managed with two others. | Auditors, and a help desk that only resets passwords. | Four permissions where there were two. One `ManageAccess` would do for most servers. |
| **The type says who writes names and tags.** Strom 4 has `MetaData` for all nodes. | One way for all properties. | Modules that want users to tag what they may not manage say so. |
| **Limits:** 64 KiB for a value, 10 000 elements, 100 levels, 255 characters for a key. | Every commit, message and walk up the tree is bounded. | All four can be raised. Pictures and the like are kept elsewhere, as in Strom 4. |
| **The node that holds accounts and roles is an ambit,** the extent of an authority. Strom 4 calls it a site. | Strom is not only for places: an ambit is a region, a site, a customer or a department, and holds ambits. | A word fewer people know. Site and Region suit places only, Section says nothing of accounts. Renaming it later is a migration, as a type's name is kept (M1). |
| **The store is told who, when and why, and what was before.** Strom 4 writes an audit record in the transaction of each call. | A commit that keeps something is kept with its record in one transaction, so no kept change is without one, and Audit needs nothing more from the core. A follower could not serve, as it skips commits (D1), nor could nodes, as the world is kept in memory as a whole. | Each commit gives the store the old values of what it writes, secrets aside (see the next row). What keeps nothing, such as a `Memory` write, a signal or a PTZ move, has no record of its commit: the Gateway and sign-in record the calls they receive, refused ones included, and what is called inside the server for an account is recorded only by what it keeps. |
| **The audit log keeps no secret.** It records that one changed, not its value, as in Strom 4. | Whoever may read the log would otherwise read every device password, the old ones too, which a change was meant to retire. No one needs the value: the store is told only of cells that changed. Encrypting it would not help, as it is of use only to whoever can decrypt it. | The store is never given what a secret held before, nor what a cell held whose property no loaded module declares, as that may be a secret. So the record of forgetting a module, and of a delete that takes out what no loaded module declares, lacks those old values; the records of the commits that wrote them have them. The Gateway and sign-in leave secrets out of the calls they record. Keeping secrets in the log, encrypted, would need a key for the log and readers who may use it. |
| **Tags and keys tell capitals apart.** In Strom 4 `entrance` and `Entrance` are one tag. | A key is a key. | A rule could forbid two that differ only in that. |

---

## Not in the core

**The next documents,** each of which adds to the core and changes nothing in it. A change to the core that one of them needs belongs to the core, and this document describes it:

| Document | Settles |
|---|---|
| [Values and names](strom_values_and_names.md) (written) | How names are made, ids and values as text, and facts as they are kept and sent. The others use it. |
| [Sign-in](strom_sign_in.md) (written) | Passwords, tokens, sessions, limits on attempts |
| [Gateway](strom_gateway.md) (written) | Messages for what clients can do, limits for each connection, what the client library offers, answers that wait for the copy |
| Hosting | Starting and stopping the server, handlers and services with dependency injection, licences |
| [Persistence](strom_persistence.md) (written) | Facts and commits in SQLite, with the record of each commit for the audit log in the same transaction, backup, secrets on disk |
| Audit | The log of commits, from what the store is told with them (who, when, by which action, which facts from what to what), and of the calls that the Gateway and sign-in receive, refused ones included, never with the value of a secret; who may read it, through an operation of its own, as the log is not in the world |
| Type descriptions | How declarations are sent to clients, and what a generic client does with them |
| Drivers | As in Strom 4, a matter of the VMS server, which uses the core like any other service |

**Not in Strom 5 either,** as in Strom 4: rules that deny access, nodes that move to another parent, undoing a delete, a history of nodes besides the audit log, translations, and bulk or binary data such as video.

**Open questions:**

1. **Computed properties:** whether a property can be a formula that followers and rules see like a fact, or whether a service that writes it is enough.
2. **Queries** beyond exact values: text, ranges, several conditions, pages.
3. **Coming back after a lost connection:** settled by the [Gateway](strom_gateway.md)'s G11 (2026-12-08). A follower does not go on from the number of a commit: a client that connects again begins anew, and the first message of its new follower is everything there is to see.
4. **Many followers of the same thing:** whether they share the work when their accounts may do the same.

---

## Where Strom 4's functionality went

| Strom 4 | Strom 5 |
|---|---|
| UUIDs of descriptors; display names | Names, which clients translate (M1) |
| Kinds of properties: client, server, runtime | `Write`; `Memory` |
| Read and write permissions of a property | The same (V3, S4) |
| `[Sensitive]`, withheld values | `Secret` (V3) |
| Validators; delete validators | Rules (R2), and an action where the old value matters; a node in use ([Recipes](#recipes)) |
| `[NodeReference]`, `OnDelete`, `NodeRefList`; references inside params, results and payloads | `Ref`, `Refs`, `Refs<T>`, `Required`, `Essential`, `Needs` (N5) |
| Actions that add, remove and edit nodes (`AddVideoRecorder`, `AddNodes`, ...) | Writes, with `Manage` and `Write` |
| `AvailableIn`; states | `When`; a property |
| Parameter defaults; `getActionDefaults` | `Initial`, `InitialFrom`, forms |
| Choices for references (an open question there) | `To`, `Needs` and `May` in the client's copy |
| The dispatch pipeline | C1 to C3, S5 |
| `Visible`, applicable permissions, traversal, hidden security nodes | V2 |
| `NodeInfo.Permissions` | `May` (V5) |
| Superadmins; the rule that one can always sign in | An account under the root; A4 |
| Security directories, module nodes, site nodes, seed nodes | Nodes directly under ambits; extensions (M2) |
| The delegation rule, rules about credentials, `RemoveHiddenNodes` | A3 |
| Built-in events, their order, coalescing, `resync`, "Reads and events" | D1 |
| Events of a type | Signals (D2) |
| Tags | `Strom.Tags`, a `Map` |
| Logical layouts | `Refs` |
| Typed handles | Descriptors: `node.Get(Host)`, on the server and in a client's copy |
| `expectedVersion`, pure delegates, `Version` | S2, `Expect`, `DoAsync` |
| The event feed for services | Followers for the server |
| Versions and migrations; hidden and newer records | F3, `Old`; N2 and N3 |
| Purging what a module has left; purging one site | N6; not needed |
| A module that fails to load | M3 |
| Contract assemblies | Assemblies of declarations |
| `RemoveSite`, cascades, the order of `Deleted` events | One write (N4), one entry (D1) |
| Retrying a creation safely | N1 |
| State flags (an open question there) | `Memory` properties that `Anyone` reads |
| Audit records written in the transaction of their call, without `[Sensitive]` values | What the store is told with each commit (`StoredCommit`), never what a secret held before; calls are recorded by the Gateway and sign-in, without secrets |
| Users and sign-in, persistence, client transport, type descriptions, audit | [The next documents](#not-in-the-core) |
