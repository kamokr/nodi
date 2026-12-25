# Nodi documentation style guide

This guide applies to every document in `doc/` and to the top-level [`README.md`](../README.md), both when a new document is drafted and when an existing one is edited. The documents in `doc/` are the specification of Nodi: the kernel implements what they say, and the tests check their laws. Their readers are software architects and developers who build modules, clients, stores and services on Nodi, and who need to know exactly what the framework guarantees.

The procedure for an editing session is in [`CLAUDE.md`](../CLAUDE.md), not here.

## 1. Register

Nodi documents are written in natural, precise technical English, as an experienced software architect would write for another architect. The documents have a concise, declarative character, which should be kept, but never at the cost of natural English.

The writing should be:

- natural and idiomatic,
- precise and unambiguous,
- concise without being compressed,
- professional without being bureaucratic,
- direct without being abrupt.

Word count is not a goal. A sentence that needs more words to read naturally gets them.

Established technical terms are preferred to paraphrases: *authenticate*, *generate*, *at startup*, *IP address*, *reset*, *lower case*, *CPU time*. The terms that Nodi defines for itself are listed in [section 4](#4-terminology).

### Examples

| Original | Preferred |
|---|---|
| The store makes one where there is none. | The store generates a key if one does not already exist. |
| A success does not take back the failures of an address. | A successful sign-in does not reset the failure counter for an IP address. |
| Who is connected is for the Gateway to say. | The Gateway is responsible for reporting which clients are connected. |

These examples show the direction of an edit. They are not templates.

## 2. Meaning comes first

Preserving meaning is more important than improving style. An edit keeps the exact meaning and force of every statement. In particular, it never turns:

- a requirement into a possibility,
- a prohibition into a recommendation,
- a mandatory behaviour into an optional one,
- a definite outcome into a possible one,
- a guarantee into an expectation,
- a restriction into a preference,
- a conditional statement into an unconditional one,
- an exception into a general rule.

For example, "The text is cut." describes what always happens. "The text may be cut." describes something that might happen. The second sentence may sound more natural, but it is a different statement.

An edit also keeps who performs each action, under which conditions, with which exceptions, with what scope, and when.

Where the meaning of a sentence is uncertain, the editor does not guess. The ambiguity is raised with the author.

## 3. Normative language

**Laws are written in the indicative.** A law (F1, N2, G5, …) states what Nodi guarantees: "The commit is refused", "No commit makes a rule worse". The indicative is the strongest form a statement can take in these documents, and a law is never rewritten with MUST, SHALL or "will".

**BCP 14 keywords are used only for obligations on others.** Where a document places a requirement on a party outside the kernel (a module author, a client implementation, an `IStore` implementation, or the program that hosts the server), it can use the keywords of [RFC 2119](https://www.rfc-editor.org/rfc/rfc2119) and [RFC 8174](https://www.rfc-editor.org/rfc/rfc8174) in capitals:

| Keyword | Meaning |
|---|---|
| MUST, REQUIRED | An absolute requirement |
| MUST NOT | An absolute prohibition |
| SHOULD, RECOMMENDED | A requirement that can be ignored only for a good reason, after weighing the consequences |
| SHOULD NOT, NOT RECOMMENDED | The same, against something |
| MAY, OPTIONAL | Genuinely optional behaviour |

A document that uses any of these keywords states so in its "How to read it" section, with the boilerplate sentence of RFC 8174.

Further rules:

- A keyword is used only where the original statement already has that force. It is never added to make a sentence sound more formal.
- A descriptive statement stays descriptive, and a consequence never gains a keyword.
- The difference between MUST and SHOULD is introduced only where the specification itself makes it.
- In lower case, *may* keeps its ordinary meaning. In Nodi it often refers to permissions ("an account may write the property" means that the account holds the permission), as in `May` (V5). Such sentences stay in lower case.

## 4. Terminology

A term defined in this table is used in that sense only, and a concept is always called by the same term. A paraphrase of a defined term ("is gone", "is not around") is replaced with the term.

| Term | Meaning | Notes |
|---|---|---|
| **fact**, **cell** | The value in a cell; a cell is a property of a node, or one element of a property that holds several (F1) | |
| **world** | All facts at one moment (F1) | Not "state" or "snapshot" |
| **commit** | What makes a new world (F2); also the number of that world | |
| **view** | The world as one account sees it (V1) | |
| **copy** | What a client or service holds of a view, brought up to date by a follower's messages (D1) | Not "replica" or "cache" |
| **follower**, **follow** | The kernel object that computes the differences of a view as change messages (D1) | A follower produces messages; a copy, of a client or a service, receives them. A follower is never "sent" anything. |
| **change message** | One message of a follower | "Message" alone is acceptable where no other message is meant |
| **signal** | D2 | Not "event" |
| **exists** | N2 | |
| **not there** | Does not exist, or (for a reader) is not in the reader's view (N3, V1) | A defined term; not "missing" or "gone" |
| **sees** | V2 | Not "can access" |
| **reads**, **writes** | Reading or writing a property, governed by its `Read` and `Write` | *Write* means a write to a cell. Producing JSON is *serializing* (see below), except where .NET's JSON writer is the subject. |
| **refused** | What happens to a request, commit or action call that fails for one of the reasons in the core's Errors | Not "rejected" or "denied" |
| **throttled** | An attempt refused at once because a count has too many failures (L5); a throttled attempt is not counted | |
| **invoke** | An account invokes an action (C1) | "Call" is used for a method of the API, or for one invocation ("the call is recorded") |
| **delete** | Deleting a node (N4) | |
| **remove** | Removing an element of a map or list (`Remove`) | |
| **case-sensitive** | Text compared exactly, so that `entrance` and `Entrance` differ | Not "tells capitals apart". A login is "in lower case". |
| **serialize**, **deserialize** | Converting between a value and JSON | Settled in Values and names |
| **read back** | Deserializing the JSON text of a value just serialized, and comparing the JSON text of the result with the first (W10) | |
| **JSON text** | The one JSON of a value, in the sense of RFC 8259 (W8) | |
| **unpaired surrogate** | Half of a UTF-16 surrogate pair without the other half | Not "half of a pair that stands alone" |
| **the server** | Acting for no account (V4, S4) | Not "the system" or "admin" |
| **description** | What a server tells its clients about everything that its loaded modules declare (T1) | Not "metadata" or "type information" |
| **generic client** | A client that does not have the modules' declarations, and works only from the description | Defined in Type descriptions. Not "generic UI". `Nodi.Client` always works from the description, and serves both generic applications and those that have declarations. |
| **audit log** | The records of commits, requests, sign-ins and gaps (Audit's E1) | "The log" alone means the audit log in Audit, and the server's own log in Running a server. Elsewhere, say which one is meant. |
| **the server's own log** | What the server writes to .NET's logging for operators (H10) | |
| **record** | In the audit log: what is stored about one commit, request, sign-in or gap | Not "entry" |
| **entry** | In the audit log: what a reader receives (E5). The record of a commit and that of its request are one entry. | In a follower's message, "entry" keeps its ordinary meaning |
| **file** | Bytes that the store holds outside the world, with an id, a name, a media type and a size that never change (Files' B1) | In Persistence and Running a server, "the file" can also be the database, and the key file is a file in the ordinary sense. Say which one is meant where both occur. |
| **unused** | Said of a file that no commit has stored a `FileRef` for yet (B4) | Not "temporary" or "pending" |
| **place** | Where an uploaded file will be used, as the path of the upload names it: a property of a node, a property of a node that is yet to be created, or an argument of an action (B3) | |
| **stored** | Written to the store by a commit, and so still there after a restart | Replaces *kept* in this sense: "a `Memory` fact is not stored" |
| **held** | Present in a world, a view or a copy, whether stored or not | Replaces *kept* in this sense: "everything the core holds is a fact". Not for where data are: say *in memory*, or *on disk* (for facts, *stored*). |
| **taken out** | Only as the identifier `TakenOut`. In prose, a delete *removes* the cells it takes out | |

*Kept* is not used for data at all, because the documents have used it in both of the senses above. It remains available in its ordinary sense where it refers to neither ("a name keeps its meaning").

## 5. Sentences

**Name the actor.** The server, the store, an account, a client, an administrator, the Gateway, a handler. "Whoever" and "someone who" are used only where the actor really can be anyone.

**Prefer "because" to a causal "as" or "since".** *As* is ambiguous: it can mean *because*, *while*, or *in the way that*.

**Do not chain clauses.** A sentence that links three ideas with *as*, *so*, *which* and *where* is split.

**Keep distinctions exact:** invalidated, expired and suspended; refused and throttled; hashed and encrypted; stored and held.

Avoid:

- missing articles or connecting words,
- literary expressions and unusual paraphrases,
- conversational or marketing language,
- ambiguous pronouns,
- describing software components as if they were people ("the follower wants"),
- passive constructions that hide an actor who matters,
- the same sentence structure in every paragraph,
- generic prose that could appear in any document.

The passive voice is acceptable, and often right in a specification, where the actor does not matter: "Commits are numbered."

## 6. Document structure

Each specification document keeps the same parts, in this order where they apply:

1. **What this is**, and **How to read it**.
2. **Sections**, each with its numbered **laws** in bold (F1, N2, …), the text and tables that define their terms, and code.
3. **What follows** under each section: consequences of the laws, written down so that nobody has to work them out. A consequence explains and never adds a requirement. Where one seems to contradict a law, the law is right.
4. **Recipes**: how the parts are combined.
5. **Testing the laws**: what the tests check, and against which law.
6. **Decisions**: a table with the columns Decision, Why, and What it costs and what changing it takes.
7. **Not in this document**, and **Open questions**, numbered. A question that is settled stays in place, marked as settled with a link to where, so that the numbers of the others do not change.

**Headings are linked.** Before a heading is renamed, every link to its anchor is found and changed with it (`grep -rn "#anchor" doc README.md`). For example, `doc/faq/rank.md` links to `nodi_values_and_names.md#ranks`, and the Gateway links to `nodi_core_reference.md#what-a-client-can-do`.

**A change that one document makes to another belongs to that other document.** When Sign-in or the Gateway needs the core to change, the change is described in the core.

## 7. Examples follow the laws

Every example agrees with the laws: code, JSON, module declarations and tables, in every document. When a law or a consequence changes, each example that contradicts it changes with it.

Each kind of information has one kind of data in Nodi (a property, a `Memory` property, a node, a signal or an action), as the core's Recipes table says, and examples use the right kind.

## 8. What an edit does not change

An editorial change is not a technical one. An edit preserves exactly:

- every requirement and guarantee, and every limitation,
- every number, threshold, limit and timeout,
- every cryptographic algorithm and parameter,
- every API name, identifier, type, property, permission and error name,
- every responsibility of a component,
- every decision and its rationale,
- every reference to another document or to a numbered law,
- every test and its expected result.

A technical error or inconsistency found while editing is reported separately, not fixed in the edit.

## 9. Tables and code

Each table cell that holds prose is a unit of its own. Its row, its column and its relation to the other cells stay as they are.

Code is changed only where it contradicts a law ([section 7](#7-examples-follow-the-laws)). Comments in code follow this guide. Refusal texts, exception messages and assertion messages follow this guide too. Test data, and the strings of the sample module that a document shows, change only with the document.
