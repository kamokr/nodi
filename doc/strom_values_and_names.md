# Strom 5: values and names

## What this is

The [core](strom_core_reference.md) specifies what data Strom holds. This document specifies how those data are **represented**: how names are formed, how ids and values are serialized, and what a fact looks like when it is stored or sent. Persistence, the Gateway, Type descriptions and Audit all use these forms, and none of them defines a form of its own. Like those documents, this one builds on the core.

It is written for those who write those documents and build their code, and for authors of clients that are not written in .NET and therefore cannot use the `Strom` assemblies.

### How to read it

As in the core, the numbered statements (W1, W2, ...) are the laws, and the text and tables around them define the terms that the laws use. The items under *What follows* are consequences of the laws. Where the kernel does not yet do what this document specifies, the text says so: *(not in the kernel yet)*.

---

## Names

**W1.** A **name** consists of parts separated by dots. Each part consists of ASCII letters and digits, and starts with a capital letter. A module's name has one part. Every other name starts with the name of its module and a dot: Strom's own names start with `Strom.`. Names are compared character by character, so `Cctv.IPAddress` and `Cctv.IpAddress` are two different names.

**W2.** A name has **one meaning** on a server, whatever kind of declaration it names: a module, a permission, a type, a property, a rule, an action or a signal. Several types can declare the same property, rule, action or signal. Modules or types that declare a property under the same name declare it with the same shape and the same value type.

**W3.** The names of refusals (`Strom.NotFound`, `Cctv.HostChanged`) and of limits (`Strom.Required`, `Strom.MaxLength`, ...) are formed in the same way, and start with the name of a loaded module. They do not need to be unique, because a refusal is not a declaration. A handler that refuses with any other name has a fault, and its caller receives `Failed` (as the core specifies under [Errors](strom_core_reference.md#errors)).

```
\A[A-Z][A-Za-z0-9]*(\.[A-Z][A-Za-z0-9]*)*\z
```

In addition to the properties that modules declare, facts can have one of three names that Strom reserves (see [Facts](#facts)): `Strom.Type`, `Strom.Parent` and `Strom.May`. No module can declare these names.

### Display names and translations

Clients translate names (M1). The **translation key** of a declaration is its name. Until a client has a translation, it shows the `DisplayName`, which by default is derived from the last part of the name: the part is split into words at each capital letter or digit that begins a word, the first word keeps its capital, acronyms keep theirs, and every other word is written in lower case.

| Name | Default `DisplayName` |
|---|---|
| `Cctv.LiveView` | Live view |
| `Cctv.IPAddress` | IP address |
| `Cctv.Port2` | Port 2 |

The members inside a value have no names of their own, so their translation keys are derived from the property that holds the value, however deeply they are nested:

| What | Translation key | Example |
|---|---|---|
| A member of a record, including one of a record or an array nested in it | The property's name, a dot, and the member's JSON key | `Cctv.Address.host_name` |
| A member of an enum, including one inside a record or an array | The property's name, a dot, and the member as it is serialized | `Cctv.State.online` |

For example, the `city` of a `location` record in `Cctv.Address` has the key `Cctv.Address.city`, and so does the `city` of each record in an array there. Such a key is never a name, because JSON keys start with a lower-case letter and the parts of a name with a capital (W1). Only a member to which a module gives its own JSON name, starting with a capital, can produce a key that coincides with a name. Clients compose these keys from the [description](strom_type_descriptions.md) of the loaded modules, which holds both parts of each key. The kernel does not use them.

Until a client has a translation for a member, it shows the member's **display name**, which is derived from the member's .NET name in the same way as the `DisplayName` of a declaration. A module can give a member another one with the attribute `[Display(Name = "…")]`, on the member itself or, in a positional record, on the parameter that declares it.

### What follows

- **A name cannot be changed.** It keeps its meaning forever (M1), so translations and stored facts never have to be migrated to a new name. Only the `DisplayName` and the translations can change.
- **One table of translations is enough for a server.** Because a name has one meaning, a translation never has to state which kind of declaration it is for.
- **Module names do not collide.** The first part of every name is its module's name, so `Cctv` and `CctvExtra` never claim the same name.

---

## Ids

**W4.** An **id** is a 128-bit number, represented as **22 characters** of base 58 in the Bitcoin alphabet (`123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz`), most significant digit first, and padded on the left with `1`. Text is parsed as an id only in exactly this form: 22 characters of the alphabet, no spaces, and a value below 2^128. Every id therefore has exactly one spelling.

**W5.** As bytes, an id is the RFC 9562 sequence of 16 bytes, most significant byte first. A .NET `Guid` is converted in that byte order (`bigEndian: true`), so its canonical text form is the same as the RFC's.

**W6.** A node's id is a **random** id: an RFC 9562 version 4 UUID, with the RFC's variant bits. Whoever creates a node and chooses its id chooses such an id; any other id is refused (`Invalid`). `Uuid.Empty`, which is all zeros, is the id of no node, and stands for "none" where an id can be omitted. The root's id is the same on every server: `Kc4bQK5MSCtgUjvi7aqpak`.

`Uuid` is in the assembly `Strom.Uuid`, which depends only on .NET, so that a process that only passes ids around, such as a tool, does not need the rest of Strom.

### What follows

- **Ids sort in the same order as their text.** The alphabet is in ASCII order and every id has 22 characters, so comparing two ids character by character gives the same order as comparing their numbers. Clients in any language can sort and compare ids as strings.
- **No id is derived from a name.** Strom 4 derived the ids of descriptors and seed nodes from their names. Strom 5 uses names as identifiers (M1), and has no seed nodes other than the root.
- **No one can take an id that Strom needs.** The root's id is the only fixed id, and it is already taken.

---

## Values

**W7.** A **value** has one of the types in this table, or is a record or an immutable array composed of them, and is serialized as the table specifies. A `Secret` is never inside a record or an array, and an array contains no `null`.

| Type | JSON | Example |
|---|---|---|
| `string` | A string | `"Gate"` |
| `bool` | `true`, `false` | `true` |
| `byte` to `ulong`, `decimal` | A number | `8000` |
| `float`, `double` | A number. NaN and infinity cannot be serialized (W10). | `0.5` |
| `DateOnly` | A string `yyyy-MM-dd` | `"2026-12-04"` |
| `TimeOnly` | A string `HH:mm:ss`, with fractional seconds if there are any | `"14:30:00"` |
| `DateTimeOffset` | A string in ISO 8601, with its offset, and fractional seconds if there are any | `"2026-12-04T14:30:00+01:00"` |
| `TimeSpan` | A string `[d.]hh:mm:ss[.fffffff]` (.NET's constant format) | `"1.02:03:04.5000000"` |
| An enum | The member's name in `snake_case`, as a string. Never a number. | `"on_motion"` |
| `Uuid` | Its 22 characters (W4) | `"Kc4bQK5MSCtgUjvi7aqpak"` |
| `Secret` | The secret as a string, where the server reads it; `true`, where an account reads that it is set (V3) | `true` |
| A record | An object with its members' names in `snake_case`, in declaration order, and `null` for a member that holds nothing. The members that a derived record declares itself come before those that it inherits. | `{"host":"10.0.0.8","port":null}` |
| `ImmutableArray<T>` | An array | `["a","b"]` |

Records have only members that cannot be set after construction (`init` properties, or the parameters of a positional record). A record can contain records of its own type, but no value contains a cycle. A member that a record computes from others is serialized like any other member, and what a client sends for it is ignored.

A module can give a member of a record or an enum a JSON name of its own, with `[JsonPropertyName("…")]` or `[JsonStringEnumMemberName("…")]`. It can also leave a member of a record out of the JSON, with `[JsonIgnore]`. Such a member is not part of the value: it is neither stored nor sent, what a client sends for it is ignored, and two records that differ only there are equal (W8).

A type that is not serialized as the table specifies is not a type of value, and a module that declares a property of such a type is not loaded (M3). Examples are an enum with the attribute `[Flags]`, whose combined values .NET serializes as several names in one string; a record with a JSON converter of its own; and `ImmutableArray<int?>`, whose elements can be `null`.

**W8.** Every value has **one JSON text**: the text that Strom serializes it to, with the settings below. Two values are equal if their JSON texts are equal (as the core says). Lookups (`Where`), `Choices`, `Expect`, and the rule that writing the value a cell already holds changes nothing (F2) all compare this text. At startup, a stored value is deserialized as its declared type, and from then on counts as the JSON text of the value it deserializes to; what is on disk changes only when the value does.

**W9.** JSON that comes from outside the server (from a client, a tool or an import) becomes a value only after it has been deserialized as the declared type and serialized again. JSON that cannot be deserialized as the declared type is refused (`Invalid`). *(The kernel deserializes JSON in this way for every property that holds values. Its public entry point, which the [Gateway](strom_gateway.md#names-and-values-from-clients) uses, accepts names and JSON and deserializes them strictly (G9).)*

**W10.** A value whose JSON text takes more than **64 KiB** in UTF-8 is refused (`Invalid`), and so is a value that cannot be serialized, such as a `double` that is NaN. So is a value whose JSON text does not read back as a value with the same JSON text: Strom reads every value back when it is written. A string that contains an unpaired surrogate is such a value: .NET's JSON writer writes the escape of U+FFFD in place of the unpaired surrogate, which reads back as U+FFFD itself, and that character is then written unescaped. Such a value is refused as `Strom.NoValue`, with a text that says it would change when read back.

The settings are those of `StromJson.Options`:

- member names and enum members in `snake_case` (`JsonNamingPolicy.SnakeCaseLower`); enums never as numbers;
- a member that holds nothing is serialized as `null`;
- characters are escaped only where JSON requires it, or where .NET's relaxed encoder escapes them anyway (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`), because Strom's JSON is never embedded in HTML. The encoder still escapes characters outside the Basic Multilingual Plane (such as emoji) as `\uXXXX` pairs;
- deserializing ignores members that the record does not declare; a missing member that the record requires, `null` where the record allows none, or `null` in an array makes the value unreadable, and an unreadable value reads as if there were none (as the core says under [Values](strom_core_reference.md#values)).

### Lengths, limits and patterns

- `MaxLength` counts UTF-16 code units in a string or a secret, as .NET and JavaScript do, and elements in an array. JSON Schema counts code points instead, so a client that checks lengths with a schema validator accepts some texts with emoji that the server refuses.
- `Min` and `Max` compare values as .NET compares their type: numbers by value, and a `DateTimeOffset` by the instant it represents, regardless of its offset.
- A `Pattern` is a .NET regular expression without lookarounds or backreferences. It is matched against the whole string, culture-invariantly, with `RegexOptions.NonBacktracking`. Most such patterns mean the same in JavaScript, but this is not checked.
- Keys of a map are strings of 1 to 255 UTF-16 code units that contain no unpaired surrogate, because such a key could neither be stored as UTF-8 nor sent as JSON. Other keys are refused (`Invalid`). No text is normalized: `é` as one character and `e` followed by a combining accent are two different keys, and two different logins.

### What follows

- **A value written twice is the same value.** Whoever writes it, and whatever JSON a client sent for it, the cell holds the same JSON text, so a repeated write changes nothing and produces no message for any follower.
- **A record that gains a member needs no migration, if the member has a default.** A value stored before has no key for the new member, so it reads as holding the default there, which is what the same value holds when written now: `Expect` with it holds, and writing it again changes nothing (W8). A member without a default (a constructor parameter that has none, or a `required` property) is required, so a value stored before is unreadable, and reads as if there were none.
- **An older version of a module can read what a newer version wrote,** if the newer version only added members to a record: the older version ignores them. It drops them only from a value that it changes.
- **Truncating text to a length can split a surrogate pair.** `text[..n]` can end with the first half of an emoji, which W10 refuses. Cut one character earlier where `char.IsHighSurrogate(text[n - 1])`: the text still fits `MaxLength`.
- **A decimal keeps its scale.** .NET serializes `1.0` and `1.00` differently, so they are two different values: where a cell holds one, `Expect` with the other is refused.
- **Numbers above 2^53 lose precision in JavaScript.** JavaScript clients read `long` and `ulong` values as big integers, or modules hold such numbers in strings.

---

## Facts

**W11.** A fact is stored and sent as four parts, `Fact(Node, Property, Key, Json)`:

| Part | Holds |
|---|---|
| `Node` | The node's id |
| `Property` | The property's name, or one of Strom's three reserved names (below) |
| `Key` | For an element: the key in a `Map`, or the id (22 characters) of the node that a `Refs` or `Refs<T>` element refers to. Otherwise none. |
| `Json` | What the cell holds, in the form that the shape determines (below). None if the cell holds nothing. |

| Shape | `Json` |
|---|---|
| `Property<T>`, `Map<T>`, `Refs<T>` | The value (W7) |
| `Ref` | The id of the node it refers to, as a JSON string |
| `Refs` | The element's rank (W13), as a JSON string |

**W12.** Strom's own facts have the same form:

| Name | Of | `Json` |
|---|---|---|
| `Strom.Type` | Every node | The name of its type, as a JSON string |
| `Strom.Parent` | Every node but the root | The parent's id, as a JSON string |
| `Strom.May` | Only in the messages of an account's follower | One element for each permission the account holds on the node: the permission's name as `Key`, and `true` |

A fact whose name no loaded module declares is stored unchanged, and returned unchanged (as the core says under [Values](strom_core_reference.md#values)).

### Ranks

**W13.** A **rank** is a string of the 62 digits `0-9A-Za-z`, and ranks are compared character by character. No rank ends in `0`, so there is always another rank between any two. The elements of a `Refs` are ordered by rank, and elements with the same rank by id.

Only the server generates ranks. A client inserts an element at the end of a list, or before or after an element that is in it, and the server computes the rank. A rank generated by the kernel has six characters for its position, which leaves room for 100 000 elements added at either end before ranks grow longer, followed by four characters taken from the id of the node that the element refers to. Two people who insert different nodes at the same position at the same time therefore do not give them the same rank.

### What follows

- **A fact without JSON has two meanings,** depending on where it appears. In a stored commit (`StoredCommit.Written`), it is a cell to which "nothing" was written, which is not the same as a cell that was never written (F3). In a follower's message, it means that the fact is no longer there for that reader. A reader cannot tell the two cases apart anyway, so followers do not distinguish them.
- **A secret is in clear text in a fact** that the server holds or that a follower for the server delivers. The store is told which properties of a commit hold secrets (`StoredCommit.Secrets`, in the core's [Modules](strom_core_reference.md#modules)), so that it can encrypt them on disk, as [Persistence](strom_persistence.md) specifies, and so that the audit log can leave them out: the log records that a secret changed, never its value. The store is never given what a secret held before. A follower for an account delivers `true`.
- **A client needs no arithmetic for ranks.** It sorts by them as strings, and never generates one.

---

## Testing the laws

| Test | Checks |
|---|---|
| Random values of every type in W7, including nested records and arrays, are serialized, deserialized and serialized again. | The second JSON text equals the first (W8). Each value equals the value it was deserialized as. |
| Random JSON with different spacing, member order and escaping, members that the record does not declare, and other forms of numbers is submitted in place of a value. | What the cell holds is the JSON text that Strom serializes the value to (W9), or the JSON is refused. |
| Values are stored in the JSON of an older and of a newer version of their record, and the server starts. | Each value is what it deserializes to: `Expect` with that value holds, writing it again changes nothing, and what is on disk does not change (W8). |
| Arrays that contain `null` are written, sent as JSON, and stored. | What is written or sent is refused, and what is stored reads as if there were none (W7). |
| A record is written and sent that has a member with a JSON name of its own, a computed member, and members that are left out. | Its JSON has the names that the module gives and the computed value. What is left out makes no difference, and what is sent for a computed or left-out member is ignored (W7, W8). |
| Strings with unpaired surrogates are written in every kind of value that holds text, sent as JSON, and used as keys. | They are refused (W10), while U+FFFD itself and complete pairs are accepted. |
| Random 128-bit numbers are formatted and parsed; random 22-character strings, strings of other lengths, characters outside the alphabet, and values of 2^128 and above are parsed. | Formatting and parsing return the original number (W4). Only the 22-character spelling of a number below 2^128 is accepted. Ids sort as strings in the same order as their numbers. |
| `Uuid` is converted to bytes and to a `Guid`, and back, and compared with the RFC's examples. | W5 |
| Random strings are tried as names. | The kernel accepts exactly those that are formed as W1 specifies, which are those that the regular expression under W3 matches. |
| Handlers refuse with names that are formed otherwise, or that do not start with the name of a loaded module. | Their callers receive `Failed`, and the fault is reported (W3). |
| Elements are inserted at random positions in a list, as in the core's tests. | No rank ends in `0`, and the ranks give the order in which the elements were inserted (W13). |

---

## Decisions

All of these decisions are confirmed. The one about unknown members was confirmed on 2026-12-08, with the Gateway's G9. The last four were confirmed on 2026-12-19: equality by JSON text, no normalization of text, no ids derived from names, and 64-bit integers as JSON numbers.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **Every part of a name starts with a capital** (W1). | Translation keys of members, which start with a lower-case letter, are never names, and names look as they do in .NET. | `Cctv.iPhone` and `Cctv.2Way` are not valid names. Allowing them later would break nothing; requiring the capital later would. |
| **Translation keys of record and enum members are derived from the property's name** and the member's JSON key, however deeply the member is nested. | Each property can word the translations for its own context, as in Strom 4. A member has one key even in a record that contains records of its own type, where a path would never end. | An enum used by ten properties is translated ten times, and two members with the same JSON key in one property share a translation. |
| **A stored value is deserialized as its type at startup** (W8), and written again only when it changes. | A record that gains a member needs no rewriting, and an older version of a module strips nothing from values that it does not change. Writing every value again at startup would strip a newer version's members everywhere. | Startup deserializes every value once. |
| **Values are equal if their JSON texts are equal** (W8), and JSON from outside the server is serialized again first (W9). | One comparison for lookups, `Expect`, `Choices`, and writes that change nothing, with no code for each type. | A decimal keeps its scale: `1.0` is not `1.00`. Comparing deserialized values would avoid that, at the cost of deserializing each fact for every comparison. |
| **What would not come back unchanged is refused** (W10): a value whose JSON text reads back as a different value, and a key that contains an unpaired surrogate. | The JSON text in a cell is always that of the value it deserializes to, whatever .NET's writer produces, so W8 needs no rule for each type, and a key is the same after a restart and for every client. A value that would come back as a different value, or not at all, is refused when it is written, rather than changed or lost at the next startup. This also covers records whose constructors change what they are given, which no check of the type can detect. An unpaired surrogate comes from code that cut text in the middle of a pair, never from a person, and JSON cannot bring one in, because .NET's reader refuses it. Refusing it reveals the mistake where it is made, and the server accepts the same text from its own code as from clients. | Reading back takes about 0.1 µs per write of a number or a short text, 3 µs for a small record, and 0.3 ms for a value near 64 KiB, compared with 12 µs for a whole in-memory commit. The time is spent in the writer's scope, outside the commit lock, and the deserialized value is cached, so whoever reads the value next does not deserialize it again. Storing U+FFFD in place of the unpaired surrogate instead, as UTF-8 does, can be decided later without breaking anything; refusing after that could not. |
| **Deserializing ignores unknown members.** Strom 4 deserialized what clients sent strictly. | An older module reads what a newer one wrote, and vice versa. | A client that misspelled a member would lose it silently, so the Gateway deserializes what clients send strictly (its G9), which preserves W8. |
| **No text is normalized,** and names, keys, tags and logins are case-sensitive. Strom 4 required logins and tag names in Unicode normalization form C, and compared tags case-insensitively. | One way to compare text. | A rule can forbid text that is not in form C, as the core already does for capital letters in logins. |
| **No ids are derived from names.** | Names are the identifiers (M1). | Nothing outside the server can compute the id of a declaration, because a declaration has none. |
| **64-bit integers are JSON numbers.** | This is what .NET's JSON writer produces. | JavaScript clients need big integers for values above 2^53. |

---

## Open questions

1. **How JSON enters the kernel** (W9): settled by the [Gateway](strom_gateway.md)'s G9 (2026-12-08). The Gateway passes every value to the kernel as JSON, and what clients send is deserialized strictly, so a member that the type does not declare, or a member that appears twice, is refused.
2. **Patterns that JavaScript can check:** settled by [Type descriptions](strom_type_descriptions.md#decisions) (2026-12-19). Modules are not limited to the patterns that mean the same in .NET and in JavaScript. The server checks every value, and a client's own check is only a hint.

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
| Strict deserialization of what clients send | The same ([Gateway](strom_gateway.md)'s G9). Stored values ignore members that their record does not declare (the settings under W10). |
| `NodeRefList` order held in the properties | Ranks (W13) |
| `[Sensitive]` values never sent, nor written to audit records; encrypted on disk | `Secret`: `true` for accounts (W7), and never in the audit log (under Facts); encryption is specified by Persistence |
| Size limits: 1 MiB of properties per node | 64 KiB per value (W10); 10 000 elements per property (core) |
