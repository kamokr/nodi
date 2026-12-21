# Strom 5: type descriptions

## What this is

An application that is written for particular modules can have their declarations: their types, properties, permissions and actions. A **generic client** does not. It works with the nodes of any module, including modules that are written after it, so the server has to tell it what the loaded modules declare. This document specifies the **description** that the server gives to such clients: what it holds, its JSON, the request that returns it, and what a client does with it. With the description and its copy, a generic client can show, create, edit and delete nodes of every type, and invoke their actions, as far as its account may do so.

The description says what modules declare, and the [core](strom_core_reference.md) specifies what these declarations mean. Names and values in it have the JSON that [values and names](strom_values_and_names.md) specifies, and the [Gateway](strom_gateway.md) sends it to clients.

This document is written for those who build the kernel, the Gateway and `Strom.Client`, and for authors of generic clients in any language. `Strom.Client` itself works from the description, whether or not the application that uses it has the declarations of modules ([Gateway](strom_gateway.md#stromclient)).

Its decisions are confirmed, and it is built: the kernel (`Strom`) computes the description, the Gateway (`Strom.Gateway`) sends it, and `Strom.Client` builds its schema from it, with the tests listed under [Testing the laws](#testing-the-laws).

### How to read it

As in the core, the numbered statements (T1, T2, ...) are the laws, and the text and tables around them define their terms. The names of members in tables and examples, and fixed words such as `refs`, are part of the Gateway's protocol. The items under *What follows* are consequences of the laws.

---

## The description

**T1.** A server has one **description** of what its loaded modules declare, Strom's own module included. It is a JSON object, computed from the declarations alone. It is the same for every account, and it does not change while the server runs.

**T2.** The description lists every permission that the modules declare, and every type with its properties, rules, actions and signals, including those that extensions add to it (M2). It leaves out what only the server uses: the functions of rules, initial values (F3), whether an action acts as the server (C3), and whether its invocations are recorded in the audit log ([Audit](strom_audit.md), E2).

**T3.** The description names every permission that applies, with the defaults filled in. For each property of a type, it names the permission that reads it and the one that writes it, even where the declaration leaves them to the type or to the extension. For each reference in a property of a type or in an argument, it names the permission that an account needs on a node in order to refer to it.

In the kernel, `engine.Schema.ToJson()` returns the description, and `Schema.FromJson` builds a schema from it. Such a schema holds what the description says and nothing else: its types include what extensions add to them, and it has no initial values and no functions of rules (T2). Its properties have the .NET types that the description names, except that an enum is a `string`, and a record or an array is a `JsonElement`. Their members are in the description itself, which the schema's `ToJson()` returns.

### What follows

- **The description reveals no data.** Declarations are not facts, so the description is not part of any view (V1) and says nothing about what the world holds. It contains no secret either: initial values, which can be secrets, are left out, and a module that declares a secret in any other setting is not loaded (M3).
- **Every name that the description uses is described in it,** because a module that uses a type, a permission or a property of a module that is not loaded is not loaded either (M3). The only exceptions are `Strom.Anyone`, `Strom.Nobody` and `Strom.Self`, the names of `Permission.Anyone`, `Permission.Nobody` and `Permission.Self`. No module declares these three: the core defines them (V4).
- **The description covers everything in a copy.** It describes every type, property and signal that an account's change messages name, apart from the three names that Strom reserves for facts (W12). It also describes every permission in `Strom.May`, apart from `Strom.Self`.
- **The description does not change when an account's access changes.** What the account may do on a node is in its copy, as `Strom.May` (V5).
- **A module that is not loaded is not described,** just as its nodes are not there (N3).

---

## The JSON of a description

A description has two members, `permissions` and `types`. Every list in it is in the order of the declarations, module by module in the order in which the modules are loaded, starting with Strom's own. In a type, what extensions add comes after what the type itself declares. A generic client can show everything in this order.

In the tables below, a member that is described with *if* is left out where the condition does not hold. All other members are always present, even if they hold an empty list.

**A permission** has these members:

| Member | Holds |
|---|---|
| `name`, `display_name` | Its name and its `DisplayName` (M1) |
| `implies` | The names of the permissions that it implies directly (A1) |

**A type** has these members:

| Member | Holds |
|---|---|
| `name`, `display_name` | Its name and its `DisplayName` |
| `under` | The names of the types that its nodes may be under. The list is empty for the root. |
| `manage` | The permission that creates and deletes its nodes |
| `memory` | `true`, if the type is `Memory`, so that its nodes do not survive a restart (F4) |
| `properties` | Its properties |
| `rules` | Its rules, each with its `name`, which refusals carry, and its `text`, which completes a sentence that starts with "The node" |
| `actions` | Its actions, each with `name`, `display_name`, `permission`, `when`, `arguments` and `results` |
| `signals` | Its signals, each with `name`, `display_name`, `permission` and `payload` |

The `arguments` and `results` of an action and the `payload` of a signal are lists of properties (C2). Each condition in `when` holds the name of a `property` of the type and, in `values`, the values that this property may have (C1). The type's own `Read` is not described, because it is only the default for the `read` of its properties (T3).

**A property** has these members:

| Member | Of | Holds |
|---|---|---|
| `name`, `display_name` | Every property | Its name and its `DisplayName` |
| `shape` | Every property | `property`, `map`, `ref` or `refs` |
| `value_type` | A `Property<T>`, a `Map<T>` or a `Refs<T>` | The type of its values (T4). The shape of a `Refs<T>` is `refs`, like that of a `Refs`, and only the `Refs<T>` has a `value_type`. |
| `read`, `write` | A property of a type | The permission that reads it, and the one that writes it (T3). `Strom.Audit` reads it as well, unless its `read` is `Strom.Nobody` (V3). |
| `needs` | A reference in a type or in an argument | The permission that the writer needs on the node it refers to (T3) |
| `to` | A reference | The names of the types that it can refer to, if `To` is set. Otherwise it can refer to a node of any type. |
| `essential` | A `Ref` of a type | `true`, if the node cannot exist without the node it refers to (N2). Such a reference is never empty, not even in a new node. |
| `memory` | A property of a type | `true`, if the property is `Memory`, so that what it holds does not survive a restart (F4) |
| `required` | Every property | `true`, if it must not be empty |
| `min`, `max`, `max_length`, `pattern`, `choices` | A property with a `value_type` | The limits on each value, if they are set |
| `max_count` | A `map` or a `refs` | The largest number of elements that it can hold |

Values in a description (`min`, `max`, `choices`, and the `values` of a condition) have the JSON of their value type (W7). The names that Strom reserves for facts, such as `Strom.Parent`, are not described, because no module declares them (W12).

This is part of the description of the core's `Cctv` module:

```json
{"permissions": [
   …,
   {"name": "Cctv.Management", "display_name": "Management", "implies": ["Cctv.LiveView", "Cctv.DeviceInfo"]}],
 "types": [
   …,
   {"name": "Cctv.Recorder", "display_name": "Recorder", "under": ["Strom.Ambit"], "manage": "Cctv.Management",
    "properties": [
      …,
      {"name": "Cctv.State", "display_name": "State", "shape": "property",
       "value_type": {"enum": [{"name": "unknown", "display_name": "Unknown"}, {"name": "online", "display_name": "Online"}, …]},
       "read": "Strom.Anyone", "write": "Strom.Nobody", "memory": true},
      …,
      {"name": "Cctv.Port", "display_name": "Port", "shape": "property", "value_type": "int",
       "read": "Cctv.DeviceInfo", "write": "Cctv.Management", "min": 1, "max": 65535},
      …],
    "rules": [{"name": "Cctv.OwnHost", "text": "has a host and port of its own"}],
    "actions": [
      {"name": "Cctv.Identify", "display_name": "Identify", "permission": "Cctv.DeviceInfo",
       "when": [{"property": "Cctv.State", "values": ["online"]}],
       "arguments": [],
       "results": [{"name": "Cctv.Firmware", "display_name": "Firmware", "shape": "property", "value_type": "string"}]}],
    "signals": [
      {"name": "Cctv.Restarted", "display_name": "Restarted", "permission": "Cctv.DeviceInfo",
       "payload": [{"name": "Cctv.At", "display_name": "At", "shape": "property", "value_type": "date_time_offset", "required": true}]}]},
   …]}
```

---

## Value types

**T4.** A `value_type` has one of the five forms in this table, and describes the JSON of every value that the property can hold. Inside a value, only a member of a record can be `null`, and only if it is described as `nullable`.

| `value_type` | The value is |
|---|---|
| A string | A value of one of the single types in the table of W7. The string is the C# name of the type in `snake_case`: `string`, `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal`, `date_only`, `time_only`, `date_time_offset`, `time_span`, `uuid` or `secret`. |
| `{"enum": […]}` | One of the listed members of an enum. Each has a `name`, as it is serialized, and a `display_name`. |
| `{"record": […]}` | A record with the listed members. Each has a `name`, which is its JSON key, a `display_name` and a `value_type`, and `nullable`, which is `true`, if it allows `null`. |
| `{"array": …}` | An array whose elements have this value type |
| `{"enclosing": 1}` | A record of the same type as the one that this member belongs to. With `2`, it has the type of the record around that one, and so on. Only records that contain records of their own type need this form. |

For example, this is the value type of a tag:

```json
{"record": [{"name": "value", "display_name": "Value", "value_type": "string", "nullable": true},
            {"name": "description", "display_name": "Description", "value_type": "string", "nullable": true}]}
```

And this is that of a zone, which has a name and contains other zones:

```json
{"record": [{"name": "name", "display_name": "Name", "value_type": "string"},
            {"name": "zones", "display_name": "Zones", "value_type": {"array": {"enclosing": 1}}}]}
```

### Display names and translation keys of members

The `display_name` of a member of a record or an enum is its [display name](strom_values_and_names.md#display-names-and-translations), which is derived from the member's .NET name unless the module gives the member another one. The member's translation key is the property's name, a dot, and the member's `name`. The client composes the key from these two parts, and the description does not repeat it. For example, the key of the member `online` above is `Cctv.State.online`.

### What follows

- **A client can let its user edit every value.** A value type is nested as its values are, so a client needs code only for the five forms and for the single types, whatever a module declares.
- **A client sends every member of a record.** The server refuses a record that lacks a member without a default (W9), and the description does not say which members have one.
- **A client writes secrets, but never reads them.** It sends a secret as a string, and its copy holds `true` where a secret is set (V3).
- **A JavaScript client knows which numbers need special care.** A `long`, a `ulong` or a `decimal` can lose digits when it becomes a JavaScript number, and a `decimal` also loses its scale: `1.00` becomes `1`, and an `expect` with `1` is then refused. Such a client reads these values from the text of the message.
- **A pattern can have another meaning in JavaScript,** because it is a .NET regular expression. For example, `\d` matches the digits of every script in .NET, but only 0 to 9 in JavaScript. A client's own check of a pattern is therefore only a hint.
- **The server can refuse or change a value that fits its value type,** because a record can have code of its own, which only the server runs. The constructor of a record can refuse what it is given, or change it (W10). A member that a record computes from others is described like any other member, and the server ignores what a client sends for it.

---

## Requesting the description

**T5.** A client requests the description with the operation `describe`, which has no fields. The answer has one field, `description`, which holds the description.

```json
{"id": 1, "op": "describe"}
{"id": 1, "description": {"permissions": […], "types": […]}}
```

Like any other request, `describe` is accepted only after `hello` (G3). Its answer names no commit (G8), and it is not recorded (G12), because it changes nothing.

### What follows

- **A generic client requests the description on every connection,** because the server may have been restarted with other modules since the last one.
- **The description is small compared with a copy.** The answer for Strom and the core's `Cctv` module takes 8.9 KB of JSON, or 1.2 KB compressed, and each further module like `Cctv` adds 4 KB of JSON. The first change message of an account that may do everything in the core's example world takes 7.7 MB, or 0.85 MB compressed (G6).

---

## What a client does with it

A generic client shows its copy, and the description tells it what each fact is: the display name of its property, its shape and its value type. What the client can offer its user follows from the description and from `Strom.May` in the copy. An account holds a permission on a node in its copy if `Strom.May` lists the permission there (V5), or if the permission is `Strom.Anyone`. No account holds `Strom.Nobody` (V4).

| The client can offer | If |
|---|---|
| Editing a property of a node | The account holds the property's `write` on the node. An essential reference can be changed but not cleared (N4). |
| Creating a node of a type | The type's `under` lists the type of the parent, and the account holds the type's `manage` on the parent. |
| Deleting a node | The account holds the type's `manage` on the node, and the node is not the root (N4). |
| A node as the target of a reference | The account holds the reference's `needs` on the node, and the reference's `to`, if it has one, lists the type of the node. |
| Invoking an action on a node | The account holds the action's `permission` on the node, and every condition in `when` holds: the node's property has one of the `values`. Where only a condition does not hold, the client can show the action as unavailable and say why. Where the account does not read the property (V3), the client cannot tell whether the condition holds. |

**The client asks the server for everything else:** for initial values, and for what rules and limits find. To show a form for a new node, it sends `form` with the creation. The answer holds the node's facts, including its initial values and what the account may do on it, and the problems that the user still has to solve:

```json
{"id": 7, "op": "form",
 "writes": [{"do": "create", "type": "Cctv.Recorder", "parent": "Ba7UANom3Auhs3vGtwoa2W", "node": "391QTqBZuD17UcRvG7Gb6m"}]}
{"id": 7,
 "facts": […, ["391QTqBZuD17UcRvG7Gb6m", "Strom.May", "Cctv.Management", true],
           …, ["391QTqBZuD17UcRvG7Gb6m", "Cctv.Port", null, 8000], …],
 "problems": [{"why": "invalid", "name": "Strom.Required", "text": "Cctv.Host is needed.", "node": "391QTqBZuD17UcRvG7Gb6m", "property": "Cctv.Host"}, …]}
```

The client sends `form` again as its user fills in the fields, and in the end sends the creation with `write`. It sends only what its user has entered, because a property that is left out gets its initial value (F3). In the same way, a client can send an edit with `form` first, and show the problems that the edit would cause.

A form for an action uses `action_form` and `invoke` instead. If the action is not available, the refusal of `action_form` says why, for example `Cctv.Identify requires Cctv.State to be "online".`

### What follows

- **The description grants nothing.** The server judges every request by the same declarations, and by what the account may do at that moment (S5, C1). A client that offers only what the table above allows is refused as `Forbidden` in three cases: A3 forbids the change; the handler of an action does something for the account that the account may not do; or the account's access has changed, and the change has not reached the copy yet.
- **Limits help the user, and the server applies them.** A client can mark required fields, restrict a number to its `min` and `max`, and show `choices` as a list. The server checks the limits for every writer (R2), so a client that ignores them breaks nothing.
- **A client checks only what its user enters.** A value that already breaks a limit may stay as it is (R2), and a required reference can look empty because the node it refers to is not there for the account (N5). A client that insisted on correcting either would refuse what the server accepts.
- **A form asks for essential references.** If one is empty in a new node, the problem is `Strom.WouldNotExist`, which names the node but not the property. The client knows from `essential` which fields its user has to fill in.
- **Roles and accounts need no code of their own.** They are nodes of types that Strom's own module declares, and the actions that set an account's password take it as an argument of the type `secret`. To let its user choose what a role grants, a client can offer the names in `permissions`, and `*` (V4), as the keys of `Strom.Permissions`.

---

## Testing the laws

| Test | Checks |
|---|---|
| A module with every shape, every setting and every value type is described. | The description holds what the tables above say, and nothing else (T2 to T4) |
| Accounts that may do nothing, something and everything request the description, before and after their access changes. | Each answer holds the same description, which is that of the server's schema (T1, T5) |
| A schema is built from the description of a module with every shape and every setting, and is described again. | The second description is the same as the first, except for the value types of enums, records and arrays (T2, T3) |
| Schemas are built from descriptions that were changed at random. | Each is built or refused, and no other error occurs |
| In random worlds, copies are read with a schema that is built from the description. | Each copy is the account's view, as it is with the server's own schema (T2, T4) |
| Modules whose initial values contain secrets are described, and the descriptions are searched for these secrets. | None is found (T2) |
| The names in descriptions, and in the change messages of random worlds, are looked up in the description. | Each is described there, except for those that Strom defines or reserves (T2) |
| In random worlds, a client that knows only the description and its copy works out what its account may do with each node, property, type, action and target. Each conclusion is then tried on the server. | The server refuses everything that the client ruled out, and refuses nothing else as `Forbidden`, except under A3 and by handlers ([What a client does with it](#what-a-client-does-with-it)) |
| Random values are generated from `value_type` alone, for records and arrays of every type in W7, including records that contain records of their own type. | The server accepts each of them, and refuses `null` wherever the description does not allow it (T4) |
| Modules declare a secret in `Choices` or in `When`, an infinite limit, a `[Flags]` enum, a record with a JSON converter of its own, and an array of `int?`. | They are not loaded (M3, W7) |
| The description of Strom and the core's `Cctv` module is measured. | Its sizes are within 15 % of what this document states |
| Statements are removed from the code that computes the description, one at a time (mutation testing). | At least one test fails for each |

Of 268 statements removed from the code written for this document, or changed, one at a time, including the code in `Strom.Client`, all but one made at least one test fail. That one decides only how characters are escaped in the JSON, which does not change its meaning.

---

## Decisions

All of these decisions are confirmed (2026-12-19). Those that keep a decision of Strom 4 say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **The description has a format of its own.** Strom 4 used JSON Schema, with extensions for what it lacks. | JSON Schema describes one JSON document, whereas a node is a set of cells, each with its own permissions. Shapes, references, permissions, conditions and the display names of enum members would all be extensions, which existing validators and form generators do not understand. JSON Schema also counts the length of a text differently ([values and names](strom_values_and_names.md#lengths-limits-and-patterns)), and its patterns are those of JavaScript, so a validator and the server would disagree about some values. | Existing validators and form generators cannot use the description, so each client interprets the five forms of value types itself. Changing the format later would take a new version of the Gateway's protocol. A middle way is to make only `value_type` a JSON Schema, which .NET can export from a type. |
| **Every account receives the whole description** (T1), as in Strom 4. | It contains no facts, so there is nothing to hide. It does not change while the server runs, so a client requests it once on each connection. | Every account can learn which modules are loaded and what they declare. A description of only what the account can use would change with the account's access, and the Gateway would have to send it again each time. |
| **Initial values are left out** (T2). Strom 4 described the constant ones, and returned the computed ones through an operation of its own. | `form` and `action_form` return every initial value, constant or computed, so a client needs only one way to get them. An initial value can also be a secret. | A client cannot show a form before the server has answered, and cannot show the default of a property outside a form. Describing the constant ones later would add one member to a property. |
| **A pattern is described as the module declares it,** and modules are not limited to patterns that have the same meaning in JavaScript. This answers the second open question of Values and names. | The server checks every value, and `form` reports those that do not match, so a client's own check only has to help its user. To limit modules to patterns that both languages understand in the same way, the kernel would have to analyse regular expressions itself. | A JavaScript client can judge a value differently from the server. A module can avoid this, for example by writing `[0-9]` instead of `\d`. |
| **Each property describes its value type in full,** even if other properties have the same enum or record. | Enums and records have no names in Strom, and everything that a client needs in order to show a property is in one place. | An enum that ten properties use is described ten times, which costs little once the message is compressed. A record that contains records of its own type needs the form `enclosing`. |
| **The client composes the translation keys of members.** | A key consists of two names that the description holds anyway. | Every client implements this one rule. Sending the keys would repeat the property's name for every member. |
| **A module can give a member of a record or an enum another display name** with `[Display(Name = "H.264")]`, as in Strom 4. | The derived name is not always right: `H264` becomes "H 264", and `IPv4` becomes "I pv 4". | Descriptors have the property `DisplayName`, while members need an attribute, because they have no descriptor. |
| **The description has no version and no hash.** | A client that requests the description on every connection never uses an outdated one. | Every connection of a generic client transfers the description again: 1.2 KB compressed in the example. A hash in the answer to `hello` could avoid this, and can be added later. |
| **A module does not fit (M3) if one of its declarations would reveal a secret, or cannot be described:** a secret in `Choices` or in `When`, a limit that cannot be serialized, or a type whose JSON is not that of W7, such as a `[Flags]` enum. | Clients receive these declarations, so they have to be data that every account may read. Secrets in `Choices` and in `When` would be revealed even without the description: the refusal of another value lists the choices, and the refusal of the action names the values that `When` requires. | A module with such a declaration is not loaded until the declaration is changed. Flags become an array of an enum, or one `bool` property for each flag. |
| **An array contains no `null`.** | .NET does not check the elements of an array. Without a check of its own, the kernel would accept `null` from clients in an array of strings or records, even if the module's type does not allow it, and a handler or a rule that reads such an array could then fail. | `ImmutableArray<int?>` is no longer a value type. A module can use an array of records instead, with a member that allows `null`. |

---

## Open questions

1. **Generic clients in .NET:** settled by the Gateway's [decision](strom_gateway.md#decisions) on `Strom.Client` (2026-12-19). `Strom.Client` takes its schema from the description for every application, and accepts names and JSON. The modules' declarations are optional.
2. **Help texts and groups:** settled (2026-12-19). In Strom 4, a module could give a property a help text and a group, and `getTypes` returned both. Strom 5 has neither for now, and both can be added to descriptors and to the description later. A client can hold such texts with its translations, by the property's name.

---

## Not in this document

| What | Where |
|---|---|
| What declarations mean | [Core](strom_core_reference.md) |
| The JSON of names, values and facts | [Values and names](strom_values_and_names.md) |
| `write`, `form`, `invoke`, `action_form`, and refusals | [Gateway](strom_gateway.md) |
| Translations | The client |
| The names of refusals, such as `Cctv.HostChanged` | Nowhere, because they are not declared (W3). Each refusal carries its English text. |

---

## Where Strom 4's type descriptions went

| Strom 4 | Strom 5 |
|---|---|
| `getTypes`, the same for every user | `describe`, the same for every account (T1, T5) |
| `GetTypesAsync` in `Strom.Client`, cached for the connection's life, and its operations on JSON | `connection.Copy.Schema`, and reads, writes and invocations with names and JSON ([Gateway](strom_gateway.md#stromclient)) |
| The ids of types, states, actions, events and permissions | Their names (M1) |
| The version of a type | None: types have no versions (core) |
| States, `AvailableIn` | An enum property, and `when` |
| Events, including the built-in ones | `signals`; change messages take the place of the built-in events |
| The kind of a property: client, server or runtime | `write` and `memory` |
| `Sensitive` | The value type `secret` |
| Node references, with their target types and permission | The shapes `ref` and `refs`, with `to` and `needs` |
| JSON Schemas of properties, parameters, results and payloads | Lists of properties, with their `value_type` and limits |
| `title`, `x-enum-names` | The `display_name` of properties and members |
| `x-order` | The order of the lists |
| `description`, `x-group` | None (open question 2) |
| `default`, `HasDefaults`, `getActionDefaults` | `form` and `action_form` return every initial value |
| The closure of a permission's `Implies` | `implies`, the direct ones |
| Limits of 1 MiB for a type and 8 MiB for all | None. The limit on answers that are not yet sent applies, as to every answer (G10). |
