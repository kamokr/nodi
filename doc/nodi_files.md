# Nodi: files

## What this is

Systems built on Nodi also hold pictures, documents and other files, such as the floor plan of a site or the firmware for a recorder. Their bytes do not belong in the world: a value takes at most 64 KiB (W10), the whole world is in memory, and every client that may read a property receives its value. This document specifies where the bytes are instead, and how they get there. A property holds a small value that names a file, clients upload and download the bytes over HTTPS, and the store writes them to a folder next to the database. The permissions that govern the property also govern the bytes.

It builds on the [core](nodi_core_reference.md), and uses the [Gateway](nodi_gateway.md) for the endpoints and [Persistence](nodi_persistence.md) for the folder. It is written for those who build the kernel, the store, the Gateway, `Nodi.Client` and `Nodi.Hosting`; for authors of modules and clients; and for those who operate servers.

Its decisions are confirmed (2026-12-24, [Decisions](#decisions)). The parts of the kernel, the store, the Gateway and `Nodi.Client` are built. The part of `Nodi.Hosting` is not, so a server that runs with it does not serve files yet. The changes that this document needs in others are written there, and those that are not built are marked *(not built yet)*:

| Document | Changes |
|---|---|
| [Core](nodi_core_reference.md) | The type of value `FileRef`, the settings `MaxSize`, `Accept` and `AuditDownloads`, the declarations that do not fit (M3), three names of problems, and what the store is told |
| [Values and names](nodi_values_and_names.md) | The JSON of a `FileRef` (W7) |
| [Type descriptions](nodi_type_descriptions.md) | The value type `file` (T4), the members `max_size` and `accept`, and what the description leaves out (T2) |
| [Gateway](nodi_gateway.md) | Two endpoints (G1), which take the token in a header, and the records of downloads (G12) |
| [Persistence](nodi_persistence.md) | The folder of the files (P9), a column that says which cells name files (P2), and backups that contain files (P8) |
| [Running a server](nodi_running.md) | Stopping (H8), backups (H9), the server's own log (H10), a setting, and restoring a backup |
| [Audit](nodi_audit.md) | The nodes that the record of a download concerns (E6) |

### How to read it

As in the core, the numbered statements (B1, B2, ...) are the laws, and the text and tables around them define their terms. The paths, the headers and the names of members in tables and examples are part of the Gateway's protocol. The items under *What follows* are consequences of the laws.

---

## Files

**B1.** A **file** consists of its **bytes** and of its id, its name, its media type and its size. None of these ever changes. The bytes are not part of the world. A cell holds a value of the type `FileRef`, which **names** the file, and the store holds the bytes.

| `FileRef` | JSON | Holds |
|---|---|---|
| `Id` | `id` | A random id (W6), which the server generates |
| `Name` | `name` | The name that the file had where it came from: 1 to 255 characters, without control characters, `/`, `\` and unpaired surrogates, and neither `.` nor `..`. It is only a label. Two files can have the same name, and the server never uses it as a path on its disk. |
| `MediaType` | `media_type` | A media type in lower case and without parameters, such as `image/png`, as whoever uploaded the file stated it. The server does not check that the bytes are of this type. |
| `Size` | `size` | The number of bytes |

**B2.** A property **holds files** if its values are of the type `FileRef`. It is a `Property<FileRef>`, a `Map<FileRef>` or a `Refs<FileRef>`, and belongs to a type or is an argument of an action. A module does not fit (M3) if it declares a `FileRef` inside a record or an array, in the results of an action, in the payload of a signal, in a `Memory` property, or in a property of a `Memory` type.

Two settings apply to such a property. Both are rules about each value, like `Max`, and need only the `FileRef`:

| Setting | Meaning | Default |
|---|---|---|
| `MaxSize` | The file has at most this many bytes. | 16 MiB |
| `Accept` | The media type of the file is in this list. `image/*` stands for every media type that starts with `image/`. | Every media type |

```csharp
public static readonly Property<FileRef> FloorPlan = new("Cctv.FloorPlan")          // a property that the module adds to ambits
    { Read = LiveView, Write = Management, Accept = ["image/png", "image/jpeg"] };

public static readonly Property<FileRef> Image = new("Cctv.Image") { Required = true, MaxSize = 256 * 1024 * 1024 };
public static readonly NodeAction InstallFirmware = new("Cctv.InstallFirmware", Management)
    { When = [State.Is(RecorderState.Online)], Arguments = [Image] };
```

### What follows

- **A file that no one opens costs a client almost nothing.** The copy of a client holds the `FileRef`, which takes about 90 bytes of JSON, and the client requests the bytes when it shows them.
- **Everything that works for a value works for a file:** permissions, `Required`, `MaxCount`, `Expect`, forms, initial values that are computed from another property, and the audit log.
- **Replacing a file is a write.** The new file has a new id, so a client that has downloaded a file never has to ask whether its bytes have changed.
- **Renaming a file takes a new upload.** A title that people edit is therefore a property of its own, such as `Nodi.Name` on a node for each document.
- **A rule can read the size and the media type of a file,** but not its bytes, because a rule has no access to files (R1). What depends on the bytes, such as the width of a picture, is checked by the handler of an action.

---

## Uploading

**B3.** An account uploads a file **for a place**, which the path of the request names. The server refuses the upload before it reads any of the bytes, unless the account may use a file in that place at that moment, and the size and the media type fit the `MaxSize` and the `Accept` of the property.

| Place | Path | The account may use a file there if |
|---|---|---|
| A property of a node | `POST /files/{node}/{property}` | It sees the node, and may write the property there (S4, A3). |
| A property of a node that is yet to be created | `POST /files/{parent}/{type}/{property}` | It sees the parent, may create a node of the type under it, and may write the property on that node. |
| An argument of an action | `POST /files/{node}/{action}/{argument}` | It may invoke the action on the node, and the action's `When` holds (C1). |

A request carries a token (L3) in the header `Authorization`, the name of the file in the query, and the bytes as its body. The headers `Content-Type` and `Content-Length` state the media type and the size, and both are required. The answer is the `FileRef`, which the client then sends in a `write`, a `form` or an `invoke`:

```http
POST /files/Ba7UANom3Auhs3vGtwoa2W/Cctv.FloorPlan?name=north.png
Authorization: Bearer …
Content-Type: image/png
Content-Length: 482133
```

```json
{"id": "5RoJ5mPcn2HfT8XgKsEuVD", "name": "north.png", "media_type": "image/png", "size": 482133}
```

```json
{"id": 31, "op": "write",
 "writes": [{"do": "set", "node": "Ba7UANom3Auhs3vGtwoa2W", "property": "Cctv.FloorPlan",
             "value": {"id": "5RoJ5mPcn2HfT8XgKsEuVD", "name": "north.png", "media_type": "image/png", "size": 482133}}]}
```

A refused upload has the same body as a refused `POST /sign-in` ([Gateway](nodi_gateway.md#refusals)):

| Status | Refusal | When |
|---|---|---|
| 201 | None: the body is the `FileRef`. | The file was uploaded. |
| 400 | `Nodi.Malformed` | The path does not have one of the three forms, the query does not have exactly one `name`, B1 does not allow the name, or `Content-Type` is missing or is not a media type in the form that B1 specifies: in lower case and without parameters. |
| 400 | `Nodi.NoType`, `Nodi.NoProperty`, `Nodi.NoAction`, `Nodi.WrongParent` or `Nodi.WrongPlace` | The path names something that the loaded modules do not declare there. `Nodi.WrongPlace`: the property or the argument does not hold files. |
| 400 | `Nodi.NoFiles` | The server's store does not hold files (B5). |
| 401 | `Nodi.NotSignedIn` | The request carries no valid token. The answer has the header `WWW-Authenticate: Bearer`. |
| 403 | `Nodi.Forbidden` | The account sees the node, but may not use a file in the place. |
| 404 | `Nodi.NotFound` | The node, or the parent, is not there for the account. |
| 409 | `Nodi.NotNow` | The action's `When` does not hold. |
| 411 | `Nodi.Malformed` | `Content-Length` is missing. |
| 413 | `Nodi.MaxSize` | The file is larger than `MaxSize`. |
| 415 | `Nodi.Accept` | The media type is not in `Accept`. |
| 429 | `Nodi.TooManyUploads` | The account has reached one of the limits below. |
| 500 | `Nodi.Failed` | The store failed to write the file, for example because the disk is full. |
| 503 | None | The server does not admit clients (G1). |

If the client does not send all of the bytes, or the server stops while the upload runs (H8), the server closes the connection without an answer, and nothing remains of the file.

**B4.** An upload changes nothing in the world. A file is **unused** from its upload until a commit stores a `FileRef` that names it. While an uploaded file is unused, it is there only for the account that uploaded it, and only in the place for which it was uploaded. If that place is an argument, the file is there for the handler that receives it too (B5). The server deletes a file that is still unused after 1 hour, but not while a handler that received it as an argument is running. An unused file does not survive a restart.

For each account, the server limits:

| Limit | Default |
|---|---|
| Uploads at the same time | 4 |
| Unused files, including those that are being uploaded | 1 000 |
| The size of the unused files together, in which an upload counts with its `Content-Length` as soon as it starts | 1 GiB |

These limits, and the time after which an unused file is deleted, are settings of the server: `Uploads`, `UnusedFiles`, `UnusedBytes` and `UnusedLifetime` in `Files`.

**B5.** A scope writes a `FileRef` into a cell that does not already hold it only if the file is **there for the scope**, and the `FileRef` is exactly the one that the server returned. Otherwise, the commit is refused as `NotFound` (`Nodi.NoFile`). A file is there for a scope if one of these holds:

- The file is unused, and the scope's account uploaded it for this place.
- A cell that the scope reads names the file. What the commit itself writes does not count.
- The file is an argument of the action whose handler has the scope, and has not been deleted since the action was invoked.
- The scope created the file itself, before or after a `Renew`.

An argument of an action takes a `FileRef` under the first two conditions, judged for the caller.

An initial value that is computed from other properties names a file only if a property holds that file already, or holds it because of the same scope. If it names any other file, that is a fault of the module, and the property has no initial value.

In the kernel:

| | |
|---|---|
| `engine.UploadAsync(account, place, name, mediaType, size, content)` | Uploads a file for an account (B3, B4) and returns its `FileRef`. `FilePlace` has a method for each of the three kinds of place, `Of`, `OfNew` and `OfArgument`, and one that takes names from outside the server, `Named`. |
| `engine.FindFile(account, node, property, file)` | The `FileRef` that an account reads there, by the id of the file (B6) |
| `engine.OpenFile(account, node, property, file)`, `engine.OpenFile(file)` | The bytes as a stream, for an account (B6) and for the server |
| `c.OpenFile(argument)`, `c.OpenFile(file)` | The bytes of an argument, and of any other file, in a handler |
| `scope.CreateFileAsync(name, mediaType, content)` | A file that server code creates, such as a snapshot from a camera. It is unused until the scope commits it (B4). The limits for each account do not apply to it. |

A server whose store does not hold files refuses every upload (`Nodi.NoFiles`).

### What follows

- **No permission is needed for uploading as such.** Whoever may write the floor plan may upload one, and no one can put bytes on the server that they could not use there.
- **A refusal comes before the bytes.** A client that sends `Expect: 100-continue` sends none of the bytes of a refused upload. Browsers do not send this header. The server answers them without reading the rest, but a browser can then report a lost connection instead of the refusal. A web client therefore first checks what it can tell from its copy and the description: the permission, `max_size` and `accept`.
- **Permissions are judged twice,** when the upload starts and when the commit is made (S5). If a permission is revoked during a long upload, the commit is refused, and the file is deleted after an hour.
- **An upload reveals no more than a `form` does.** A hidden node gives the same answer as one that never existed (V1).
- **The second part of a path says what the third one is,** because a name has one meaning on a server (W2): it names either a property, a type or an action.
- **A node can be created together with its files,** in one commit, even if the property is `Required`. The client uploads the files for the parent and the type, and sends each `FileRef` in the `values` of the creation.
- **A refused invocation does not use up the file.** If the device does not answer, the client invokes the action again with the same `FileRef`, until the hour has passed.
- **A file can be in several cells.** Whoever reads a file in one cell can write it into another without uploading it again. This reveals nothing new, because they could also download the file and upload it for the other place.
- **Knowing the id of a file gives no one the file.** A `FileRef` that is not there for the writer is refused in the same way as one that never existed.
- **An upload cannot be resumed.** A client whose connection is lost uploads the file again, which creates another file. A `write` that is sent again changes nothing, because the cell already holds the `FileRef`.
- **The limits bound only what is unused.** Whoever may create nodes with files can fill the disk with them, just as with facts. An operator watches the free space on the disk.

---

## Downloading

**B6.** An account downloads a file **from a property of a node**. The server sends the bytes if, when the request arrives, the account reads a cell of that property on that node (V3), and the cell names the file. Otherwise the file is not there for the account, and the server answers 404 (`Nodi.NoFile`).

The path is `GET /files/{node}/{property}/{file}`, where `{file}` is the id of the file. The request carries a token, as an upload does, and is answered with 401 if the token is not valid. The answer has these headers:

| Header | Value |
|---|---|
| `Content-Type`, `Content-Length` | The media type and the size |
| `Content-Disposition` | `attachment`, with the name of the file |
| `X-Content-Type-Options` | `nosniff` |
| `ETag` | The id of the file |
| `Cache-Control` | `private, no-cache` |

The server supports requests for a part of a file (`Range`), and answers `If-None-Match` with 304 if the client already has the file.

If the path does not have this form, the server answers 400 (`Nodi.Malformed`). If it cannot read the file from its disk, it answers 500 (`Nodi.Failed`). If it has already sent a part of the file when reading fails, or stops while the download runs (H8), it closes the connection, so that the client does not take the part for the whole file.

### What follows

- **The property's `Read` protects the bytes.** An account that reads the `FileRef` can download the file, and no other account can. An account that holds `Nodi.Audit` on the node therefore can too, unless the property's `Read` is `Permission.Nobody` (V3).
- **A client never receives another file than the one it asked for.** If the file has been replaced in the meantime, the client receives 404, and its copy holds the new `FileRef` or is about to.
- **A download that has started completes,** even if the account loses the permission or the file is deleted in the meantime. Only a server that stops, or whose disk fails, does not complete it. A change message that has already been sent cannot be recalled either.
- **A browser's cache does not bypass the permission.** `no-cache` makes the browser ask before it uses what it has, and the server judges that request like any other.
- **An `<img>` element cannot load a file by its URL,** because it sends no token, and no token appears in a URL ([Gateway](nodi_gateway.md#endpoints)). A web client requests the file with the header, and shows the bytes from an object URL.
- **A client does not trust a file because the server sent it.** Its bytes, name and media type come from another user. A web client shows pictures in an `<img>`, where an SVG runs no scripts, and never opens a file as a page of its own origin.

---

## Storing and deleting

**B7.** The bytes of a file are on disk before the server returns its `FileRef`, and therefore before any commit can name the file.

**B8.** The server **deletes** a file as soon as no fact names it, unless the file is unused (B4). It deletes the file only once the commit that removed the last such fact is on disk. A backup, or a commit that could not be stored, delays the deletion (P9). Facts that are not there for anyone count too, such as those of a module that is not loaded (N3).

[Persistence](nodi_persistence.md) specifies the folder, how the store writes and deletes files (P9), and how a backup contains them (P8).

### What follows

- **A commit and its files need no common transaction.** A crash at any moment leaves at most files that no fact names, and the next startup deletes them.
- **Deleting a node deletes its files,** and so does everything else that removes the last `FileRef`: replacing a file, clearing a property, removing an element, and forgetting a module (N6).
- **Deletes are final for files too** (N4). The audit log still shows the name, the media type and the size of a file that was replaced, and who replaced it, but no one can see its bytes there. They remain in backups until those are deleted.
- **The files of a module that is not loaded stay on disk,** and are there again when the module is loaded.
- **The bytes are not encrypted.** Whoever can read the server's disk or a backup can read them, as with all facts except secrets. A file therefore contains no password or key.
- **A deleted file is not overwritten,** unlike a deleted fact (P7). What the file system retains of it is beyond the store's control.

---

## Recording downloads

**B9.** A property that holds files can be declared with **`AuditDownloads = true`**. The Gateway then makes a record for the audit log (G12) of each request to download a file from this property of a node that exists, if the request carries a valid token. This includes requests that are refused, requests for a part of a file, and requests that are answered with 304. Uploads, and downloads from all other properties, are not recorded.

The Gateway makes the record when the download ends. If the server could not read the file, or not all of it, the record holds the refusal `failed` (`Nodi.Failed`) and no `value`. A download that the client ends early, or that a stopping server cuts off, is recorded like a complete one, because the client has received a part of the file. A request that names a node whose type does not have the property is recorded too, as refused.

```csharp
public static readonly Property<FileRef> Contract = new("Cctv.Contract")
    { Read = Management, Accept = ["application/pdf"], AuditDownloads = true };
```

The record holds a request in the form of the Gateway's other requests, with the `op` `download`. Its `value` is the `FileRef` that the cell held. A refused download has no `value`:

```json
{"op": "download", "node": "Ba7UANom3Auhs3vGtwoa2W", "property": "Cctv.Contract", "file": "5RoJ5mPcn2HfT8XgKsEuVD",
 "value": {"id": "5RoJ5mPcn2HfT8XgKsEuVD", "name": "contract.pdf", "media_type": "application/pdf", "size": 91022}}
```

### What follows

- **The log shows who asked for a file, when and from where,** and whether the server sent it. It cannot show whether they received all of it or read it, nor to whom they gave it.
- **The entry concerns the node** ([Audit](nodi_audit.md), E6). Whoever holds `Nodi.Audit` there reads it, and also reads the attempts of accounts that do not see the node.
- **A viewer that requests a file in parts makes many entries.** A module therefore records the downloads of documents, for example, and not those of pictures that every client shows.
- **An upload is recorded through the request that uses it.** The `write` or `invoke` holds the `FileRef`, and so the name and the size of the file. A refused upload leaves no trace, like a refused `form`.
- **A download inside the server is not recorded,** such as one by a handler or a service, because it is not a request of a client.

---

## Nodi.Client

`Nodi.Client` uploads and downloads with the token of the connection:

```csharp
await using var picture = File.OpenRead("north.png");
FileRef plan = await connection.UploadAsync(FilePlace.Of(site, Cctv.FloorPlan), "north.png", "image/png", picture);
await connection.WriteAsync(w =>
{
    w.Expect(site, Cctv.FloorPlan, seen);              // the FileRef that the user saw, or null
    w.Set(site, Cctv.FloorPlan, plan);
});

await using Stream bytes = await connection.DownloadAsync(site, Cctv.FloorPlan, plan);
```

Both methods also accept names, like the rest of the library, and both report their progress if the application asks for it. A refused upload or download throws the same `Refused` as a refused write. The stream that is uploaded has to know its length.

`UploadAsync` sends the stream from its position to its end, and does not close it. If B1 does not allow the name or the media type, it throws an `ArgumentException` and sends nothing. If the server cannot be reached, does not admit clients or closes the connection, both methods throw an `HttpRequestException`. If the connection is lost later, while the application reads the stream that `DownloadAsync` returned, reading throws an `IOException`. If the application disposes the connection before the server has answered, both methods throw an `ObjectDisposedException`. The library repeats no upload and no download by itself.

---

## Recipes

**Several pictures of one node** are a `Map<FileRef>`, by a key that the user chooses. If each has a title, a date or permissions of its own, each is a node instead, with a `Required` property that holds the file.

**A file that a device needs.** The action takes the file as an argument, and its handler sends the bytes to the device. Nothing in the world names the file, so the server deletes it when the hour has passed.

```csharp
server.Handle(Cctv.InstallFirmware, async c =>
{
    await using var image = c.OpenFile(Cctv.Image);
    await SendFirmwareAsync(c.Node.Get(Host), image, c.Cancelled);
});
```

**A library of files,** such as firmware that many recorders use, consists of nodes that hold one file each. A client passes the `FileRef` of such a node as an argument, without uploading the file again, because its user reads it there (B5).

**A file that comes from a device.** The handler creates the file and writes it in its scope:

```csharp
server.Handle(Cctv.TakeSnapshot, async c =>
{
    await using var picture = await SnapshotAsync(c.Node.Get(Host), c.Cancelled);      // takes a while
    var file = await c.Scope.CreateFileAsync("snapshot.jpg", "image/jpeg", picture);
    c.Renew();
    c.Scope.Set(c.Node.Id, Cctv.Snapshot, file);
});
```

**Video, and exports of video,** do not become files of Nodi. A handler returns the address of a download that the program serves, as [Audit](nodi_audit.md#recipes) describes.

---

## Testing the laws

The tests of the kernel, the store, the Gateway and `Nodi.Client` are written. Those of `Nodi.Hosting` are to be written with the code:

| Test | Checks |
|---|---|
| In random worlds, accounts with random roles upload for every kind of place, and then write, create or invoke with the file. | The server refuses an upload exactly where it would refuse the write, the creation or the invocation for lack of a permission, because of a node that is not there, or because of `When` (B3) |
| Refused uploads are sent with `Expect: 100-continue`, and by clients that send the bytes at once. | The server has read none of the bytes, and nothing is on disk (B3) |
| Uploads have sizes and media types within and beyond the settings, no `Content-Length`, or a body that ends early. | The statuses in the table under B3, and no file remains of an upload that did not complete |
| Accounts write every `FileRef` that they do not read: one of another account, one uploaded for another place, one that was deleted, one that never existed, and one with another name, media type or size. | Each is refused as `Nodi.NoFile`, with the same text (B5, V1) |
| Permissions are revoked, and nodes deleted, while uploads run. | The commit is refused, and the file is deleted after an hour (B4, S5) |
| Accounts exceed each limit, and a clock that the test advances passes the hour, once while a handler reads the file. | The uploads beyond the limit are refused; unused files are deleted, except for the one that the handler reads (B4) |
| In random worlds, accounts request every file from every property of every node, by the ids of files that exist and of files that do not. | An account receives the bytes exactly where its view holds the `FileRef`, and the same 404 everywhere else (B6) |
| Random commits write, move, share, replace and remove files, and delete nodes that hold them. | After each commit, the files on disk are those that a fact names and those that are unused (B8) |
| A server in another process receives uploads and commits, and is killed at random moments, hundreds of times. | After each startup, every file that a fact names is on disk and complete, and no other file is (B7, B8) |
| The disk is full, or fails at random points of an upload and of a transaction, including one that the disk stored but reported as failed. | No fact names a file that is not on disk (B7, P3, P9) |
| A server starts without the module of a property that holds files, commits, and starts again with it. | The files are still there; those in an ambit that was deleted in between are not (B8) |
| Backups are made while files are uploaded, replaced and deleted, and old backups are deleted; each remaining backup is restored. | Each restored server has every file that its facts name. The folder of the backups contains no file that none of them names (P8, H9) |
| Requests for files carry no token, a token that is not valid, or a token in another form; they arrive over plain HTTP, or while the server does not admit clients. | They are answered with 401, 403 and 503, whatever their paths are (B3, B6, G1) |
| The disk fails before a download starts, and in the middle of one. | The client receives 500 or loses the connection, but never a part that looks like the whole file (B6), and the record says `failed` (B9) |
| Applications upload and download with `Nodi.Client`: files larger than 30 MB, with declarations and with names, refused, given up, and while the server stops. | They receive the same bytes, the refusals of the server and the exceptions stated under [Nodi.Client](#nodiclient), and their progress is reported |
| A server is asked to stop while uploads and downloads run. | It stops as H8 specifies, and nothing remains of the uploads that did not complete |
| Accounts download files from properties with and without `AuditDownloads`: whole, in parts, with `If-None-Match`, refused, from nodes that they do not see and from nodes that do not exist. | The records are those of B9, and each account that reads the log reads those that concern its nodes (E6) |
| Modules declare a `FileRef` in each of the ways that B2 excludes. | They are not loaded (M3) |
| Random names of files, with every kind of character, are uploaded and downloaded. | Each is refused or returned unchanged, and no path on the server's disk depends on it (B1) |
| Statements are removed from the code written for this document, one at a time (mutation testing). | At least one test fails for each |

---

## Decisions

All of these decisions are confirmed (2026-12-24).

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **Files belong to Nodi, but their bytes are not in the world** (B1). | The permissions of the property govern the bytes, and the kernel can refuse a `FileRef` whose file is not there for the writer, which a rule cannot do (R1). A generic client can tell from the description that a value is a file. | Nodi stores and serves the bytes. The core's list of what is not in Nodi becomes shorter: video remains on it, and pictures and documents do not. |
| **The bytes are in a folder next to the database** (P9). | A large upload does not compete with commits for SQLite's only writer, and a daily backup does not copy every file again. | One database still contains everything else, but the folder belongs to it: both are backed up and restored together. Without a common transaction, the order of B7 and B8 is what ensures that no fact names a file that is not on disk. |
| **An upload names the place where the file will be used,** and is judged before its bytes are read (B3). | No one can put bytes on the server that they could not use there, and no permission for uploading has to be granted. | A client has to know the place before it uploads, and paths have three forms. |
| **An upload and the write that uses it are two requests** (B4). | The write can create the node, contain `Expect`, and store several files in one commit. Clients still have a single way to write. | Unused files, with their limits and their deletion. An upload that writes the property itself would need neither, but could not create a node with a `Required` file. |
| **An unused file is deleted after 1 hour. An account has at most 4 uploads at the same time, and 1 000 unused files of 1 GiB in total** (B4). | A user has time to complete a form, and no one can fill the disk with files that nothing names. | A form that stays open for longer needs its files again. No file larger than 1 GiB can be uploaded, whatever its `MaxSize`. All of these numbers are settings. |
| **`MaxSize` is 16 MiB unless the property sets it** (B2). | A module whose author did not think about sizes accepts pictures and documents, but not everything. | A property for larger files has to say so. |
| **Whoever reads a file can write its `FileRef` elsewhere** (B5). | A file can be moved, copied, and passed to an action without another upload. It is the same law as for references to nodes (N5). | A file can be in several cells, so the store looks for others before it deletes one. If a file could be used only in the place for which it was uploaded, each file would have one cell. |
| **The path of a download names the file, not the key of the element** (B6). | A client never receives another file than the one that its copy names. Keys can contain `/`, which proxies treat differently in paths. | The server looks for the file among the elements of the property. |
| **The body of an upload is the file itself, and its size is stated in advance** (B3). | The size can be judged before the bytes arrive, and neither side needs code for `multipart/form-data`. | An HTML form cannot upload without a script. A client that generates a file has to know its size first. |
| **The server does not examine the bytes** (B1). | Recognizing types reliably takes a library for each of them, and each such library is something to attack. | A file can be something other than what its media type says. Clients have to be prepared for this, as under [Downloading](#downloading). |
| **`Memory` properties, results, payloads, records and arrays hold no files** (B2). | Every file that is in use is named by a stored fact, so the store alone can tell which files to delete. A client can download every file that it is told about. | An action that produces a file writes it into a property. A snapshot that is replaced every few seconds is a stored commit each time. |
| **A file that is replaced or removed is deleted at once** (B8). | Deletes are final in Nodi (N4), and nothing has to be cleaned up later. | A user who replaces a picture by mistake needs the original or a backup. Retaining files for as long as the audit log names them would show what was replaced, but would take disk space that no one sees. |
| **The backups in a folder share one folder of files** (P8, H9). | A file never changes, so each is copied once, and seven backups do not take seven times the space. | A backup is no longer a single file: whoever copies one elsewhere copies `files` with it. If a file in the shared folder is damaged, it is damaged for every backup that names it. |
| **Uploads are not recorded in the audit log, and downloads only from properties that ask for it** (B9). | An upload changes nothing, like a `form`, and the `write` or `invoke` that uses the file is recorded with its name and size (G12). Clients download most pictures only to show them, but for some documents it matters who has read them. | The module's author decides, not the operator, as for actions (E2). The log does not show refused uploads. |
| **The record of a download is that of a request,** and every request makes one, including refused ones, those for a part of a file, and those answered with 304 (B9). | The log needs no new kind of record, and is searched and read as before. A browser that already has the file can show it after a 304, so that answer counts as reading too. | A viewer that loads a file in parts makes an entry for each part. Recording only the first part would take a definition of what belongs to one download. |

---

## Open questions

1. **Recording downloads:** whether a property can ask for its downloads to be recorded in the audit log, for documents where it matters who has read them. Settled (2026-12-24): it can, with `AuditDownloads` (B9).
2. **Encrypting files:** whether the store should seal files with the server's keys, as it seals secrets (P5). A copy of the folder would then reveal nothing without the keys, but every file would have to be encrypted again when a key is replaced. Settled (2026-12-24): the store does not encrypt files.
3. **The folder:** whether a server needs a setting that puts the files on another disk than the database. Settled for now (2026-12-24): the folder is always next to the database (P9), and a setting can be added later.
4. **Smaller versions of pictures:** whether the server should make them for lists and trees, or whether a module that needs them has the client upload them into a property of their own. Settled (2026-12-24): the server makes none.

---

## Not in this document

| What | Where |
|---|---|
| What tokens are, and how long they are valid | [Sign-in](nodi_sign_in.md) |
| HTTPS, proxies and the form of refusals | [Gateway](nodi_gateway.md) |
| The folder on disk, and how a backup contains files | [Persistence](nodi_persistence.md) (P8, P9) |
| When backups are made, and how one is restored | [Running a server](nodi_running.md) |
| The origins from which browsers may call the endpoints, and limits of proxies on the size of a request | [Running a server](nodi_running.md) |
| Video | The program |
