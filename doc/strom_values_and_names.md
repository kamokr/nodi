# Strom 5: values and names

## What this is

The [core](strom_core_reference.md) says what Strom keeps. This document says how it is **written down**: how names are made, how ids and values are written as text, and what a fact looks like when it is kept or sent. Persistence, the Gateway, Type descriptions and Audit all use what is written here, and none of them defines a form of its own. Like those documents, this one adds to the core and changes nothing in it.

It is written for those who build those documents and their code, and for authors of clients that are not written in .NET and so cannot use the `Strom` assemblies.

### How to read it

As in the core: the numbered statements (W1, W2, ...) are the laws, and the text and tables around them define their words. What stands under *What follows* are consequences. Where the kernel does not do something yet, it says so: *(not in the kernel yet)*.

---

## Names

**W1.** A **name** is made of parts with dots between them. Each part is made of ASCII letters and digits, and starts with a capital. A module's name is one part. Every other name starts with the name of its module and a dot: Strom's own start with `Strom.`. Names are compared character by character, so `Cctv.IPAddress` and `Cctv.IpAddress` are two names.

**W2.** A name has **one meaning** on a server, whatever kind of thing it names: a module, a permission, a type, a property, a rule, an action or a signal. Several types may declare the same property, rule, action or signal. Several modules or types that declare a property under one name declare it with the same shape and the same type of value.

**W3.** The names of refusals (`Strom.NotFound`, `Cctv.HostChanged`) and of limits (`Strom.Required`, `Strom.MaxLength`, ...) are made in the same way, and start with the name of a module that is loaded. They need not be unique, since a refusal is no declaration. A handler that refuses with any other name has a fault, and its caller gets `Failed` (as the core says under [Errors](strom_core_reference.md#errors)).

```
\A[A-Z][A-Za-z0-9]*(\.[A-Z][A-Za-z0-9]*)*\z
```

Besides what modules declare, there are facts with three names of Strom's own (see [Facts](#facts)): `Strom.Type`, `Strom.Parent` and `Strom.May`. No module can declare these names.

### Display names and translations

Clients translate names (M1). The **translation key** of a declaration is its name. Until a client has a translation, it shows the `DisplayName`, which by default is made from the last part of the name: the part is split into words where a capital or a digit begins one, the first word keeps its capital, acronyms keep theirs, and every other word is written in lower case.

| Name | Default `DisplayName` |
|---|---|
| `Cctv.LiveView` | Live view |
| `Cctv.IPAddress` | IP address |
| `Cctv.Port2` | Port 2 |

What is inside a value has no name of its own, so its key is made from the property that holds it, however deep in the value it lies:

| What | Translation key | Example |
|---|---|---|
| A member of a record, also of a record or an array inside it | The property's name, a dot, and the member's JSON key | `Cctv.Address.host_name` |
| A member of an enum, also inside a record or an array | The property's name, a dot, and the member as it is written in JSON | `Cctv.State.online` |

So the `city` of a `location` record in `Cctv.Address` has the key `Cctv.Address.city`, and so has the `city` of each record in an array there. Such a key is never a name, as JSON keys start with a small letter and the parts of a name with a capital (W1); only a member that a module gives a JSON name of its own, starting with a capital, can make one coincide with a name. The keys are for what sends declarations to clients, so they are made where the Type descriptions document says; the kernel does not use them.

### What follows

- **A name cannot be changed.** It keeps its meaning for ever (M1), so translations and stored facts never have to be followed to a new one. Only the `DisplayName` and the translations change.
- **One table of translations is enough for a server.** Since a name has one meaning, a translation never has to say which kind of thing it is for.
- **Module names do not get in each other's way.** The first part of every name is its module, so `Cctv` and `CctvExtra` never claim the same name.

---

## Ids

**W4.** An **id** is 128 bits, written as **22 characters** of base 58 with the Bitcoin alphabet (`123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz`), most significant digit first, and padded with `1` on the left. Text is read only in exactly this form: 22 characters of the alphabet, no spaces, and a value below 2^128. So every id has one spelling.

**W5.** As bytes, an id is the RFC 9562 sequence of 16 bytes, most significant byte first. A .NET `Guid` is converted in that order (`bigEndian: true`), so it shows the same canonical text as the RFC.

**W6.** A node's id is a **random** id: RFC 9562 version 4, with the RFC's variant bits. Whoever chooses the id of a node they create chooses such an id; any other is refused (`Invalid`). `Uuid.Empty`, which is all zeros, is no node's id, and stands for "none" where an id may be left out. The root's id is the same on every server: `Kc4bQK5MSCtgUjvi7aqpak`.

`Uuid` is in the assembly `Strom.Uuid`, which depends on nothing but .NET, so that a process that only passes ids (a driver host, a tool) does not need the rest of Strom.

### What follows

- **Ids sort as their text sorts.** The alphabet is in ASCII order and every id has 22 characters, so comparing two ids character by character gives the same order as comparing their numbers. Clients in any language can sort and compare ids as strings.
- **No id is derived from a name.** Strom 4 made the ids of descriptors and seed nodes from their names. Strom 5 uses names as identifiers (M1), and has no seed nodes but the root.
- **No one can take an id that Strom needs.** The root's id is the only one that is fixed, and it already exists.

---

## Values

**W7.** A **value** is one of the types in this table, or a record or an immutable array made of them, and is written as JSON as the table says. A `Secret` is never inside a record or an array.

| Type | JSON | Example |
|---|---|---|
| `string` | A string | `"Gate"` |
| `bool` | `true`, `false` | `true` |
| `byte` to `ulong`, `decimal` | A number | `8000` |
| `float`, `double` | A number. Not a number and infinity cannot be written (W10). | `0.5` |
| `DateOnly` | A string `yyyy-MM-dd` | `"2026-12-04"` |
| `TimeOnly` | A string `HH:mm:ss`, with a fraction if there is one | `"14:30:00"` |
| `DateTimeOffset` | A string in ISO 8601, with its offset, and a fraction if there is one | `"2026-12-04T14:30:00+01:00"` |
| `TimeSpan` | A string `[d.]hh:mm:ss[.fffffff]` (.NET's constant format) | `"1.02:03:04.5000000"` |
| An enum | The member's name in `snake_case`, as a string. Never a number. | `"on_motion"` |
| `Uuid` | Its 22 characters (W4) | `"Kc4bQK5MSCtgUjvi7aqpak"` |
| `Secret` | The secret as a string, where the server reads it. `true`, where an account reads that one is set (V3). | `true` |
| A record | An object: its members' names in `snake_case`, in the order of their declaration, `null` for a member that holds nothing | `{"host":"10.0.0.8","port":null}` |
| `ImmutableArray<T>` | An array | `["a","b"]` |

Records hold only members that cannot be set after they are made (`init`, or the parameters of a positional record). They may hold records of their own type, but no value is made with a cycle in it.

**W8.** Every value has **one JSON**: the text that Strom writes for it, with the settings below. Two values are equal if this text is equal (as the core says). Lookups (`Where`), `Choices`, `Expect`, and the rule that writing the value a cell already has changes nothing (F2) all compare this text. A value that is kept is read as its declared type when the server starts, and from then on counts as the text written for what it reads as; what is on disk changes only when the value does.

**W9.** JSON that comes from outside the server (from a client, a tool or an import) becomes a value only once it has been read as the declared type and written again. JSON that cannot be read as the declared type is refused (`Invalid`). *(The kernel reads JSON in this way for every property that holds values. Its public way in, which the [Gateway](strom_gateway.md#names-and-values-from-clients) uses, takes names and JSON and reads them strictly (G9).)*

**W10.** A value whose JSON takes more than **64 KiB** in UTF-8 is refused (`Invalid`), and so is one that cannot be written as JSON, such as a `double` that is not a number. So is one whose JSON does not read back as a value with the same JSON: Strom reads each value back when it is written. A string in which half of a surrogate pair stands alone is such a value. .NET writes the escape of U+FFFD in place of the half, which reads back as U+FFFD itself, and that is written as it is. Such a value is refused as `Strom.NoValue`, with a text that says it would change when read back.

The settings are those of `StromJson.Options`:

- names of members and of enum members in `snake_case` (`JsonNamingPolicy.SnakeCaseLower`); enums never as numbers;
- `null` is written for a member that holds nothing;
- characters are escaped only where JSON needs it, or where .NET's relaxed encoder does anyway (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`): Strom's JSON is never put into HTML. The encoder still writes characters outside the Basic Multilingual Plane (emoji) as `\uXXXX` pairs;
- reading ignores members that the record does not declare; a missing member that the record needs, or `null` where it allows none, makes the value unreadable, which then reads as if there were none (as the core says under [Values](strom_core_reference.md#values)).

### Lengths, limits and patterns

- `MaxLength` counts UTF-16 code units for a string and a secret, as .NET and JavaScript do, and elements for an array. JSON Schema counts code points instead, so a client that checks it with a schema validator lets through some texts with emoji that the server refuses.
- `Min` and `Max` compare as .NET compares the type: numbers by value, a `DateTimeOffset` by the moment it means, whatever its offset.
- A `Pattern` is a .NET regular expression without lookarounds and backreferences, which is matched against the whole string, culture-invariantly, with `RegexOptions.NonBacktracking`. Most such patterns mean the same in JavaScript, but that is not checked.
- Keys of a map are strings of 1 to 255 UTF-16 code units in which no half of a surrogate pair stands alone, since such a key could neither be kept as UTF-8 nor sent as JSON. Other keys are refused (`Invalid`). No text is normalized: `é` as one character and as `e` with a combining accent are two keys, and two logins.

### What follows

- **A value written twice is the same value.** Whoever writes it, and whatever JSON a client sent for it, the cell holds the same text, so a repeated write changes nothing and sends no follower anything.
- **A record that gains a member needs nothing done, if the member has a default.** A value kept from before has no key for the new member, so it reads as holding the default there, which is what the same value written now holds: `Expect` with it holds, and writing it again changes nothing (W8). A member without a default (a parameter of the record's constructor that has none, or a `required` property) is needed, so a value kept from before is unreadable, and reads as if there were none.
- **An older version of a module can read what a newer one wrote,** if the newer one only added members to a record: it ignores them. It writes them away only from a value that it changes.
- **Text cut to a length is cut between the halves of a pair.** `text[..n]` can end in the first half of an emoji, which W10 refuses. Cut one character earlier where `char.IsHighSurrogate(text[n - 1])`: the text still fits `MaxLength`.
- **A decimal keeps its scale.** .NET writes `1.0` and `1.00` differently, so they are two values: where one is kept, `Expect` with the other is refused.
- **Numbers above 2^53 lose precision in JavaScript.** Clients there read `long` and `ulong` values as big integers, or modules keep such numbers in strings.

---

## Facts

**W11.** A fact is kept and sent as four parts, `Fact(Node, Property, Key, Json)`:

| Part | Holds |
|---|---|
| `Node` | The node's id |
| `Property` | The property's name, or one of Strom's three (below) |
| `Key` | For an element: the key in a `Map`, or the 22 characters of the node that a `Refs` or `Refs<T>` names. Otherwise none. |
| `Json` | What the cell holds, as the shape says (below). None: nothing. |

| Shape | `Json` |
|---|---|
| `Property<T>`, `Map<T>`, `Refs<T>` | The value (W7) |
| `Ref` | The id of the node it names, as a JSON string |
| `Refs` | The element's rank (W13), as a JSON string |

**W12.** Strom's own facts are written in the same way:

| Name | Of | `Json` |
|---|---|---|
| `Strom.Type` | Every node | The name of its type, as a JSON string |
| `Strom.Parent` | Every node but the root | The parent's id, as a JSON string |
| `Strom.May` | Only what an account's follower is sent | One element for each permission the account holds on the node: the permission's name as `Key`, and `true` |

A fact whose name no loaded module declares is kept as it is, and given back as it is (as the core says under [Values](strom_core_reference.md#values)).

### Ranks

**W13.** A **rank** is a string of the 62 digits `0-9A-Za-z`, and ranks are compared character by character. No rank ends in `0`, so there is always another one between two. The elements of a `Refs` come in the order of their ranks, and where two have the same rank, in the order of their ids.

Only the server makes ranks. A client puts an element at the end of a list, or before or after one that is in it, and the server finds the rank. A rank made by the kernel has six characters for its place, which leaves room for 100 000 elements added at either end before ranks grow longer, and four characters from the id of the node it names. So two people who put different nodes in the same place at once do not give them the same rank.

### What follows

- **Facts without JSON mean two things,** depending on where they stand. In a commit that is kept (`StoredCommit.Written`), it is a cell to which "nothing" was written, which is not the same as never written (F3). In what a follower is sent, the fact is gone for that reader. A reader cannot tell the two apart anyway, so followers do not distinguish them.
- **A secret is in clear text in a fact** that the server keeps or that a follower for the server is sent. The store is told which properties of a commit hold secrets (`StoredCommit.Secrets`, in the core's [Modules](strom_core_reference.md#modules)), so that it can encrypt them on disk, as the Persistence document will say, and the audit log can leave them out: it records that a secret changed, never its value. What a secret held before is not given to the store at all. A follower for an account is sent `true`.
- **A client needs no arithmetic for ranks.** It sorts by them, as strings, and never makes one.

---

## Testing the laws

| Test | Checks |
|---|---|
| Random values of every type in W7, nested records and arrays included, are written, read and written again. | The second JSON is the first (W8). Each value is equal to what it was read as. |
| Random JSON with other spacing, other order of members, other escaping, members that the record does not declare, and other forms of numbers is read in place of a value. | What is kept is the JSON Strom writes for the value (W9), or it is refused. |
| Values are kept in the JSON of an older and of a newer form of their record, and the server starts. | They are what they read as: `Expect` with that holds, writing it again changes nothing, and the disk keeps what it had (W8). |
| Strings in which half of a surrogate pair stands alone are written in every kind of value that holds text, sent as JSON, and used as keys. | They are refused (W10), while U+FFFD itself and whole pairs are kept. |
| Random 128-bit numbers are written and read; random 22-character strings, strings of other lengths, characters outside the alphabet and values of 2^128 and more are read. | Writing and reading give the number back (W4). Only the 22-character spelling of a number below 2^128 is read. The order of ids as strings is that of the numbers. |
| `Uuid` is turned into bytes and a `Guid`, and back, and compared with the RFC's examples. | W5 |
| Random strings are tried as names. | The kernel takes exactly those that are made as W1 says, which are those that the expression under W3 accepts. |
| Handlers refuse with names that are made otherwise, or that start with the name of no loaded module. | Their callers get `Failed`, and the fault is reported (W3). |
| Elements are put at random places of a list, as in the core's tests. | Every rank ends in something other than `0`, and ranks give the order in which elements were put (W13). |

---

## Decisions

The first three, and the one about what would not come back as it was, are confirmed. The others are open for confirmation; most of them only write down what the kernel already does.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **Every part of a name starts with a capital** (W1). | Translation keys of members, which start with a small letter, are never names, and names look as they do in .NET. | `Cctv.iPhone` and `Cctv.2Way` are no names. Allowing them later breaks nothing; requiring the capital later would. |
| **Translation keys of record and enum members are made from the property's name** and the member's JSON key, however deep it lies. | Each property can word them for its place, as in Strom 4. A member has one key even in a record that holds records of its own type, where a path would never end. | An enum used by ten properties is translated ten times, and two members with the same JSON key in one property share a translation. |
| **A kept value is read as its type when the server starts** (W8), and written again only when it changes. | A record that gains a member needs no rewriting, and an older version strips nothing from what it does not change. Writing every value again at the start would strip a newer version's members everywhere. | The start reads every value once. |
| **Values are equal if their JSON is equal** (W8), and what comes from outside is written again first (W9). | One comparison for lookups, `Expect`, `Choices`, and writes that change nothing, which needs no code per type. | A decimal keeps its scale: `1.0` is not `1.00`. Comparing values read as their types would avoid that, at the cost of reading each fact for every comparison. |
| **What would not come back as it was is refused** (W10): a value whose JSON reads back as another, and a key in which half of a surrogate pair stands alone. | The JSON in a cell is always that of the value it reads as, whatever .NET writes, so W8 needs no rule per type, and a key is the same after a restart and for every client. A value that would come back as another, or not at all, is refused when it is written, not changed or lost at the next start: this also covers records whose constructors change what they are given, which no check of the type can see. A half that stands alone comes from code that cut text in the middle of a pair, never from a person, and JSON cannot bring one in, as .NET's reader refuses it: refusing it shows the mistake where it is made, and the server takes the same text from its own code as from clients. | Reading back takes about 0.1 µs a write of a number or a short text, 3 µs of a small record and 0.3 ms of a value near 64 KiB, against 12 µs for a whole commit kept in memory. It is spent in the writer's scope, outside the commit lock, and what is read is kept, so whoever reads the value next does not read it again. Keeping U+FFFD in place of the half instead, as UTF-8 does, can be decided later without breaking anything; refusing after that could not. |
| **Reading ignores unknown members.** Strom 4 read what clients send strictly. | An older module reads what a newer one wrote, and the other way round. | A client that misspelled a member would lose it silently, so the Gateway reads what clients send strictly (its G9), which keeps W8. |
| **No text is normalized,** and names, keys, tags and logins tell capitals apart. Strom 4 required logins and tag names in Unicode normalization form C, and compared tags without regard to capitals. | One way to compare text. | A rule can forbid what is not in form C, as the core already does for capitals in logins. |
| **No ids are derived from names.** | Names are the identifiers (M1). | Nothing outside the server can compute the id of a declaration, because a declaration has none. |
| **64-bit integers are JSON numbers.** | It is what .NET writes. | JavaScript clients need big integers for values above 2^53. |

---

## Open questions

1. **The way in for JSON** (W9), settled by the [Gateway](strom_gateway.md)'s G9 (2026-12-08): the Gateway hands every value to the kernel as JSON, and what clients send is read strictly, so a member that the type does not declare, or a member given twice, is refused.
2. **Patterns that JavaScript can check:** whether modules are limited to the patterns that mean the same in .NET and in JavaScript, so that clients can check them before they send.

---

## Where Strom 4's rules went

| Strom 4 | Strom 5 |
|---|---|
| `Uuid` in base 58, 22 characters, big-endian bytes | The same (W4, W5) |
| `UuidKind` and `FromName`: ids derived from names | None: names are the identifiers (W1, M1) |
| Caller-chosen ids must be version 4 | The same (W6) |
| Names with module prefixes; translation keys unique across kinds | One meaning per name (W2) |
| `<descriptor name>.<json key>` translation keys | The same, for the members of values only |
| `snake_case` JSON, enums as strings, ISO 8601, relaxed escaping | The same (W7, settings under W10) |
| `TimeSpan` as whole seconds for `expires_in` and `retry_after` | The same ([Gateway](strom_gateway.md)) |
| Strict reading of what clients send | The same ([Gateway](strom_gateway.md)'s G9). Kept values ignore members that their record does not declare (the settings under W10). |
| `NodeRefList` order kept in the properties | Ranks (W13) |
| `[Sensitive]` values never sent, nor written to audit records; encrypted on disk | `Secret`: `true` for accounts (W7), and never in the audit log (under Facts); encryption is for Persistence |
| Size limits: 1 MiB of properties per node | 64 KiB per value (W10); 10 000 elements per property (core) |
