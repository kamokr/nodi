using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Nodi;

/// <summary>Stores a server's facts, and the audit log, in one SQLite file that only this store uses, and the bytes of files in a folder next to it (Persistence).</summary>
public sealed partial class SqliteStore : IStore, IAuditLog, IFileStore, IAsyncDisposable
{
    /// <summary>P2: each step upgrades a file by one layout, in one transaction. A file's layout is the number of steps it has had.</summary>
    private static readonly string[] Steps =
    [
        """
        CREATE TABLE Facts (Node BLOB NOT NULL, Property TEXT NOT NULL, Key TEXT NOT NULL, Json TEXT, Sealed BLOB, PRIMARY KEY (Node, Property, Key)) WITHOUT ROWID;
        CREATE TABLE Commits (Number INTEGER PRIMARY KEY, Time TEXT NOT NULL, Account BLOB, AsServer INTEGER NOT NULL, Action TEXT, ActionNode BLOB);
        CREATE INDEX CommitsInTime ON Commits (Time);
        CREATE TABLE Changes (Number INTEGER NOT NULL, Node BLOB NOT NULL, Property TEXT NOT NULL, Key TEXT NOT NULL, Before TEXT, After TEXT, PRIMARY KEY (Number, Node, Property, Key)) WITHOUT ROWID;
        CREATE INDEX ChangesOfNodes ON Changes (Node);
        CREATE TABLE Store (Name TEXT PRIMARY KEY, Value) WITHOUT ROWID;
        INSERT INTO Store VALUES ('Last', 0);
        """,
        """
        ALTER TABLE Commits ADD COLUMN Request BLOB;
        CREATE INDEX CommitsOfRequests ON Commits (Request) WHERE Request IS NOT NULL;
        CREATE INDEX CommitsOfAccounts ON Commits (Account) WHERE Account IS NOT NULL;
        CREATE INDEX CommitsOfActions ON Commits (ActionNode) WHERE ActionNode IS NOT NULL;
        CREATE INDEX LivesOfNodes ON Changes (Node, Number, Before, After) WHERE Property = 'Nodi.Parent';
        CREATE INDEX DeletedUnder ON Changes (Before) WHERE Property = 'Nodi.Parent' AND Before IS NOT NULL;
        CREATE TABLE Records (Id INTEGER PRIMARY KEY, Kind TEXT NOT NULL, Time TEXT NOT NULL, Last INTEGER NOT NULL, Refused INTEGER NOT NULL, Account BLOB, Address TEXT,
            Arrived TEXT, Request TEXT, Size INTEGER, Why TEXT, Name TEXT, Login TEXT, Outcome TEXT, Count TEXT, Until TEXT, Lost INTEGER, Number INTEGER);
        CREATE INDEX RecordsInTime ON Records (Time);
        CREATE INDEX RefusedInTime ON Records (Time) WHERE Refused = 1;
        CREATE INDEX RecordsOfAccounts ON Records (Account) WHERE Account IS NOT NULL;
        CREATE INDEX RecordsOfCommits ON Records (Number) WHERE Number IS NOT NULL;
        CREATE TABLE RecordNodes (Node BLOB NOT NULL, Record INTEGER NOT NULL, PRIMARY KEY (Node, Record)) WITHOUT ROWID;
        CREATE INDEX NodesOfRecords ON RecordNodes (Record);
        """,
        """
        ALTER TABLE Facts ADD COLUMN File BLOB;
        CREATE INDEX FactsOfFiles ON Facts (File) WHERE File IS NOT NULL;
        """,
    ];

    /// <summary>The first layout in which facts name files.</summary>
    private const int LayoutWithFiles = 3;

    private const string TokensName = "Tokens";

    /// <summary>P1: how long a server that starts waits for another process to release the file.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly string _path;
    private readonly FileStream _taken;
    private readonly SqliteConnection _db;
    private readonly Sealing _sealing;
    private readonly List<Fact> _lost = [];
    private readonly SqliteCommand _last, _find, _put, _remove, _commit, _change, _check, _named;
    private readonly SqliteCommand _record, _recordNode, _oldestCommit, _deleteChanges, _deleteCommit, _oldestRecord, _deleteNodes, _deleteRecord;

    /// <summary>For the connection: a commit is finished before the store is closed (P3).</summary>
    private readonly Lock _lock = new();
    private bool _closed;

    /// <summary>The number of the last commit that the server knows to be in the file: that of the last one when the store was opened, and then of each one that it has confirmed.</summary>
    private long _confirmed;

    /// <summary>The newest key has its check value in the file (P6).</summary>
    private bool _checked;

    private SqliteStore(string path, FileStream taken, SqliteConnection db, Sealing sealing)
    {
        (_path, _taken, _db, _sealing, _files) = (path, taken, db, sealing, new FileFolder(path + "-files"));
        _last = Command(db, null, "UPDATE Store SET Value = $number WHERE Name = 'Last' AND Value = $confirmed");
        _find = Command(db, null, "SELECT Sealed IS NOT NULL, Json IS NOT NULL, File FROM Facts WHERE Node = $node AND Property = $property AND Key = $key");
        _put = Command(db, null, "INSERT INTO Facts VALUES ($node, $property, $key, $json, $sealed, $file) ON CONFLICT DO UPDATE SET Json = excluded.Json, Sealed = excluded.Sealed, File = excluded.File");
        _remove = Command(db, null, "DELETE FROM Facts WHERE Node = $node AND Property = $property AND Key = $key");
        _commit = Command(db, null, "INSERT INTO Commits VALUES ($number, $time, $account, $asServer, $action, $actionNode, $request)");
        _change = Command(db, null, "INSERT INTO Changes VALUES ($number, $node, $property, $key, $before, $after)");
        _check = Command(db, null, "INSERT INTO Store VALUES ($name, $value)");
        _named = Command(db, null, "SELECT 1 FROM Facts WHERE File = $file LIMIT 1");

        // a record that the disk stored, although it reported a failure, is there already when it is written again (Audit's E4)
        _record = Command(db, null, "INSERT OR IGNORE INTO Records VALUES ($id, $kind, $time, $last, $refused, $account, $address, $arrived, $request, $size, $why, $name, $login, $outcome, $count, $until, $lost, (SELECT Number FROM Commits WHERE Request = $commitOf))");
        _recordNode = Command(db, null, "INSERT OR IGNORE INTO RecordNodes VALUES ($node, $record)");
        _oldestCommit = Command(db, null, "SELECT Number FROM Commits WHERE Time < $before ORDER BY Time LIMIT 1");
        _deleteChanges = Command(db, null, "DELETE FROM Changes WHERE (Number, Node, Property, Key) IN (SELECT Number, Node, Property, Key FROM Changes WHERE Number = $number LIMIT $most)");
        _deleteCommit = Command(db, null, "DELETE FROM Commits WHERE Number = $number");
        _oldestRecord = Command(db, null, "SELECT Id FROM Records WHERE Time < $before ORDER BY Time LIMIT 1");
        _deleteNodes = Command(db, null, "DELETE FROM RecordNodes WHERE (Node, Record) IN (SELECT Node, Record FROM RecordNodes WHERE Record = $record LIMIT $most)");
        _deleteRecord = Command(db, null, "DELETE FROM Records WHERE Id = $record");
    }

    /// <summary>The facts returned as holding nothing since the store was opened, because their secrets are lost: sealed with a key that was forgotten, or sealed values that cannot be unsealed (P5, P6).
    /// The program that starts the server reports them.</summary>
    public IReadOnlyList<Fact> Lost => _lost;

    /// <summary>The key that signs tokens (Sign-in's L4), for the server's settings.</summary>
    public byte[] TokenKey { get; private set; } = [];

    /// <summary>For tests: a disk that may fail before each step of a transaction, including the end, and once after the end. It is told which step comes.</summary>
    internal Action<bool>? Disk { get; set; }

    /// <summary>Takes exclusive use of the file, for which it waits up to 10 seconds (P1), creates it or upgrades its layout (P2), checks the keys (P6), generates a token key if one does not already exist (Sign-in's L4), and deletes the files that no fact names (P9).</summary>
    /// <param name="keys">The server's 256-bit keys, newest first.</param>
    /// <param name="forgetLost">Replace with nothing what a key that is not among <paramref name="keys"/> sealed, rather than fail to start.</param>
    /// <param name="endSessions">Generate a new token key, so that no token issued before is valid.</param>
    /// <param name="beforeUpgrade">Called before the layout of a file that exists is upgraded, with a function that makes a backup of it. If it throws, the file is not upgraded.</param>
    public static async Task<SqliteStore> OpenAsync(string path, IReadOnlyList<byte[]> keys, bool forgetLost = false, bool endSessions = false, Func<Func<string, Task>, Task>? beforeUpgrade = null)
    {
        for (var waiting = Stopwatch.StartNew(); ;)
        {
            try
            {
                return await OpenOnceAsync(path, keys, forgetLost, endSessions, beforeUpgrade ?? (_ => Task.CompletedTask)).ConfigureAwait(false);
            }
            catch (Exception e) when (IsInUse(e) && waiting.Elapsed < Patience)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Whether another process has the lock file open, or has the <c>-shm</c> file mapped, which Windows then does not let SQLite truncate.</summary>
    private static bool IsInUse(Exception e)
    {
        const int CannotTruncate = 1546;   // SQLITE_IOERR_TRUNCATE
        const int SharingViolation = unchecked((int)0x80070020), WouldBlockOnLinux = 11, WouldBlockOnMac = 35;
        return e is SqliteException { SqliteExtendedErrorCode: CannotTruncate } or IOException { HResult: SharingViolation or WouldBlockOnLinux or WouldBlockOnMac };
    }

    private static async Task<SqliteStore> OpenOnceAsync(string path, IReadOnlyList<byte[]> keys, bool forgetLost, bool endSessions, Func<Func<string, Task>, Task> beforeUpgrade)
    {
        var sealing = new Sealing(keys);
        FileStream? taken = null;
        SqliteConnection? db = null;
        try
        {
            taken = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);   // a second server does not start
            db = Connect(path, SqliteOpenMode.ReadWriteCreate);
            Run(db, null, "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA secure_delete = ON;");
            var store = new SqliteStore(path, taken, db, sealing);
            await store.BringUpAsync(beforeUpgrade).ConfigureAwait(false);
            store.RequireFolder();
            store.CheckKeys(forgetLost, endSessions);
            store.TidyFolder();
            store._confirmed = (long)Scalar(db, "SELECT Value FROM Store WHERE Name = 'Last'")!;
            store._lastRecord = (long)Scalar(db, "SELECT coalesce(max(Id), 0) FROM Records")!;
            return store;
        }
        catch
        {
            db?.Dispose();
            taken?.Dispose();
            sealing.Dispose();
            throw;
        }
    }

    /// <summary>P3: every fact as it was last stored, unsealed where it is sealed (P5).</summary>
    public Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled) => Now(() =>
    {
        using (var read = Command(_db, null, "SELECT Node, Property, Key, Json, Sealed FROM Facts"))
        using (var row = read.ExecuteReader())
        {
            while (row.Read())
            {
                cancelled.ThrowIfCancellationRequested();
                var (node, property, key) = (new Uuid(row.GetFieldValue<byte[]>(0)), row.GetString(1), row.GetString(2));
                var json = row.IsDBNull(4) ? row.IsDBNull(3) ? null : row.GetString(3) : Opened(row.GetFieldValue<byte[]>(4), node, property, key);
                found(Fact(node, property, key, json));
            }
        }
        return _confirmed;
    });

    /// <summary>P3: in one transaction, the facts, the record (P4), and the number, which must be greater than that of the last commit stored.</summary>
    /// <exception cref="RestartNeededException">The last commit in the file is one that the disk stored but reported as failed.</exception>
    /// <exception cref="ObjectDisposedException">The store is closed.</exception>
    public Task SaveAsync(StoredCommit commit)
    {
        Interlocked.Increment(ref _saving);   // which the store's other work lets go first
        try
        {
            return Now(() => Save(commit));
        }
        finally
        {
            Interlocked.Decrement(ref _saving);
        }
    }

    private void Save(StoredCommit commit)
    {
        if (commit.Number <= _confirmed)
            throw new InvalidOperationException($"Commit {commit.Number} does not come after commit {_confirmed}, the last one stored.");
        List<Uuid> replaced = [];
        try
        {
            Save(commit, replaced);
        }
        catch
        {
            Stored(hasFailed: true, []);
            throw;
        }
        Stored(hasFailed: false, replaced);
    }

    /// <param name="replaced">Receives the files that the commit's cells named before it.</param>
    private void Save(StoredCommit commit, List<Uuid> replaced)
    {
        using var transaction = _db.BeginTransaction();
        if (Execute(_last, transaction, commit.Number, _confirmed) == 0)
            throw new RestartNeededException();
        var told = commit.Before.ToDictionary(f => (f.Node, f.Property, f.Key ?? ""), f => f.Json);
        var sealedSome = false;
        foreach (var fact in commit.Written)
            sealedSome |= Keep(transaction, commit, told, replaced, fact, written: true);
        foreach (var fact in commit.TakenOut)
            Keep(transaction, commit, told, replaced, fact, written: false);
        Execute(_commit, transaction, commit.Number, Time(commit.Time), commit.Account?.ToByteArray(), commit.AsServer, commit.Action?.Name, commit.Action?.Node.ToByteArray(), commit.Request?.ToByteArray());
        if (sealedSome && !_checked)
            Execute(_check, transaction, _sealing.Newest, _sealing.Check());
        Disk?.Invoke(false);
        transaction.Commit();
        _checked |= sealedSome;
        Disk?.Invoke(true);
        _confirmed = commit.Number;
    }

    /// <summary>
    /// P8: a copy of the file as it was after one commit, made while commits continue, without free pages, and without the token key.
    /// The files that its facts name are copied into the folder <c>files</c> next to it, which the backups there share. It returns when all of it is on disk.
    /// </summary>
    public async Task BackupAsync(string path)
    {
        lock (_lock)
            ObjectDisposedException.ThrowIf(_closed, this);
        await BackUpAsync(path).ConfigureAwait(false);
    }

    private async Task BackUpAsync(string path)
    {
        lock (_filesLock)
            _backingUp++;   // from now on, no file is deleted that the copy may name
        try
        {
            Backup(path);   // on a connection of its own, so that commits continue
            await CopyFilesAsync(path).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new ObjectDisposedException(nameof(SqliteStore));
        }
        finally
        {
            lock (_filesLock)
                _backingUp--;
            DeleteSoon([]);
        }
    }

    private void Backup(string path)
    {
        using (var db = Connect(_path, SqliteOpenMode.ReadOnly))
            Run(db, null, "VACUUM INTO $path", path);
        using (var db = Connect(path, SqliteOpenMode.ReadWrite))   // its journal in memory, and deleted content overwritten, so that the key is nowhere on the disk
            Run(db, null, "PRAGMA journal_mode = MEMORY; PRAGMA secure_delete = ON; DELETE FROM Store WHERE Name = 'Tokens'");
        using var copy = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        copy.Flush(flushToDisk: true);   // SQLite does not sync what VACUUM INTO writes
    }

    /// <summary>Finishes the commit that is being stored, writes the records that are waiting, gives up the files that are being created, and releases the database. Every later commit is refused, and later records are dropped (P3).</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (!_closed)
            {
                _closed = true;
                WriteLastRecords();
                _db.Dispose();
                _sealing.Dispose();
            }
        }
        await CloseFilesAsync().ConfigureAwait(false);
        _taken.Dispose();   // last, because the next server deletes what it finds in the folder
    }

    // ---- opening ----

    private async Task BringUpAsync(Func<Func<string, Task>, Task> beforeUpgrade)
    {
        var layout = (long)Scalar(_db, "PRAGMA user_version")!;
        if (layout > Steps.Length)
            throw new NotSupportedException($"{_path} has layout {layout}, newer than this store's layout {Steps.Length}.");
        if (layout == 0)
            RefuseFilesOfAnother();
        else if (layout < Steps.Length)
        {
            try
            {
                await beforeUpgrade(BackUpAsync).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"The layout of {_path} has not been upgraded, because what comes before the upgrade failed: {e.Message}", e);
            }
        }
        for (; layout < Steps.Length; layout++)
        {
            using var step = _db.BeginTransaction();
            Run(_db, step, Steps[layout] + $"PRAGMA user_version = {layout + 1};");
            step.Commit();
        }
    }

    /// <summary>P6: each key that has sealed something is among the server's, or is forgotten; what an older key sealed is sealed again with the newest, including the token key.</summary>
    private void CheckKeys(bool forgetLost, bool endSessions)
    {
        List<(string Name, byte[] Value)> checks = [];
        using (var read = Command(_db, null, "SELECT Name, Value FROM Store WHERE Name LIKE 'Key.%'"))
        using (var row = read.ExecuteReader())
        {
            while (row.Read())
                checks.Add((row.GetString(0), row.GetFieldValue<byte[]>(1)));
        }
        var missing = checks.Where(c => !_sealing.Opens(c.Name, c.Value)).Select(c => c.Name).ToList();   // a check value that cannot be unsealed counts as a missing key
        if (missing.Count > 0 && !forgetLost)
            throw new CryptographicException($"{_path} holds secrets sealed with keys that the server does not have: {string.Join(", ", missing)}.");
        var present = checks.Select(c => c.Name).Except(missing).ToList();
        _checked = present.Contains(_sealing.Newest);

        using var transaction = _db.BeginTransaction();
        foreach (var name in missing)   // which is not a commit, and has no record
        {
            _lost.AddRange(SealedWith(transaction, name).Select(s => Fact(new Uuid(s.Node), s.Property, s.Key, null)));
            Run(_db, transaction, "UPDATE Facts SET Json = NULL, Sealed = NULL WHERE substr(Sealed, 1, 4) = $id; DELETE FROM Store WHERE Name = $name OR Name = 'Tokens' AND substr(Value, 1, 4) = $id", Sealing.IdOf(name), name);
        }
        foreach (var name in present.Where(name => name != _sealing.Newest))
        {
            foreach (var (node, property, key, sealedValue) in SealedWith(transaction, name))
            {
                var cell = Sealing.Cell(new Uuid(node), property, key);
                if (_sealing.Open(sealedValue, cell) is not { } json)
                    continue;   // returned as nothing, and reported, when the facts are read
                Run(_db, transaction, "UPDATE Facts SET Sealed = $sealed WHERE Node = $node AND Property = $property AND Key = $key", _sealing.Seal(json, cell), node, property, key);
                if (!_checked)
                    Execute(_check, transaction, _sealing.Newest, _sealing.Check());
                _checked = true;
            }
            Run(_db, transaction, "DELETE FROM Store WHERE Name = $name", name);
        }
        KeepTokenKey(transaction, endSessions);
        transaction.Commit();
    }

    /// <summary>Sign-in's L4: the token key, sealed with the newest key. A new one is generated if there is none, if it cannot be unsealed because the key that sealed it was forgotten, or to end every session.</summary>
    private void KeepTokenKey(SqliteTransaction transaction, bool endSessions)
    {
        var boundTo = Encoding.UTF8.GetBytes(TokensName);
        using (var read = Command(_db, transaction, "SELECT Value FROM Store WHERE Name = $name", TokensName))
        {
            TokenKey = !endSessions && read.ExecuteScalar() is byte[] sealedKey && _sealing.Open(sealedKey, boundTo) is { } text
                ? Convert.FromBase64String(text)
                : RandomNumberGenerator.GetBytes(32);
        }
        Run(_db, transaction, "INSERT INTO Store VALUES ($name, $value) ON CONFLICT DO UPDATE SET Value = excluded.Value", TokensName, _sealing.Seal(Convert.ToBase64String(TokenKey), boundTo));
        if (!_checked)
            Execute(_check, transaction, _sealing.Newest, _sealing.Check());
        _checked = true;
    }

    private List<(byte[] Node, string Property, string Key, byte[] Sealed)> SealedWith(SqliteTransaction transaction, string name)
    {
        List<(byte[], string, string, byte[])> found = [];
        using var read = Command(_db, transaction, "SELECT Node, Property, Key, Sealed FROM Facts WHERE substr(Sealed, 1, 4) = $id", Sealing.IdOf(name));
        using var row = read.ExecuteReader();
        while (row.Read())
            found.Add((row.GetFieldValue<byte[]>(0), row.GetString(1), row.GetString(2), row.GetFieldValue<byte[]>(3)));
        return found;
    }

    /// <summary>P5: a sealed value that cannot be unsealed is returned as nothing, and reported.</summary>
    private string? Opened(byte[] sealedValue, Uuid node, string property, string key)
    {
        var json = _sealing.Open(sealedValue, Sealing.Cell(node, property, key));
        if (json is null)
            _lost.Add(Fact(node, property, key, null));
        return json;
    }

    // ---- storing ----

    /// <summary>One cell of a commit, and its change in the record.</summary>
    /// <param name="replaced">Receives the file that the cell named before.</param>
    /// <returns>Whether a secret was sealed.</returns>
    private bool Keep(SqliteTransaction transaction, StoredCommit commit, Dictionary<(Uuid, string, string), string?> told, List<Uuid> replaced, Fact fact, bool written)
    {
        var (node, key, secret) = (fact.Node.ToByteArray(), fact.Key ?? "", commit.Secrets.Contains(fact.Property));
        var was = Find(transaction, node, fact.Property, key);
        var sealedValue = written && secret && fact.Json is not null ? _sealing.Seal(fact.Json, Sealing.Cell(fact.Node, fact.Property, key)) : null;
        if (written)
            Execute(_put, transaction, node, fact.Property, key, sealedValue is null ? fact.Json : null, sealedValue, FileOf(commit, fact));
        else
            Execute(_remove, transaction, node, fact.Property, key);
        if (was?.File is { } file)
            replaced.Add(file);

        // P4: where a secret was set, before or after, the record holds true and never the secret, which the store is not told
        var before = was is { Sealed: true } || (secret && was is { Held: true }) ? "true" : told.GetValueOrDefault((fact.Node, fact.Property, key));
        var after = fact.Json is null ? null : secret ? "true" : fact.Json;
        Execute(_change, transaction, commit.Number, node, fact.Property, key, before, after);
        return sealedValue is not null;
    }

    /// <returns>Null: the cell has no row.</returns>
    private (bool Sealed, bool Held, Uuid? File)? Find(SqliteTransaction transaction, byte[] node, string property, string key)
    {
        Disk?.Invoke(false);
        Bind(_find, transaction, [node, property, key]);
        using var row = _find.ExecuteReader();
        return row.Read() ? (row.GetBoolean(0), row.GetBoolean(1), row.IsDBNull(2) ? null : new Uuid(row.GetFieldValue<byte[]>(2))) : null;
    }

    /// <summary>As W7 serializes a <see cref="DateTimeOffset"/>, in UTC, so that times sort as text.</summary>
    private static string Time(DateTimeOffset time) => JsonSerializer.Serialize(time.ToUniversalTime(), NodiJson.Options)[1..^1];

    private static Fact Fact(Uuid node, string property, string key, string? json) => new(node, property, key.Length == 0 ? null : key, json);

    // ---- SQLite ----

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    /// <summary>Its parameters are the names in it that begin with $, in their order.</summary>
    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? transaction, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var name in Parameter().Matches(sql).Select(m => m.Value).Distinct())
            command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        Bind(command, transaction, values);
        return command;
    }

    private static void Bind(SqliteCommand command, SqliteTransaction? transaction, object?[] values)
    {
        command.Transaction = transaction;
        for (var i = 0; i < values.Length; i++)
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
    }

    /// <summary>One step of a transaction, before which the disk may fail.</summary>
    private int Execute(SqliteCommand command, SqliteTransaction transaction, params object?[] values)
    {
        Disk?.Invoke(false);
        Bind(command, transaction, values);
        return command.ExecuteNonQuery();
    }

    private static void Run(SqliteConnection db, SqliteTransaction? transaction, string sql, params object?[] values)
    {
        using var command = Command(db, transaction, sql, values);
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using var command = Command(db, null, sql);
        return command.ExecuteScalar();
    }

    [GeneratedRegex(@"\$\w+")]
    private static partial Regex Parameter();

    /// <summary>Work on the store's own connection, unless the store is closed.</summary>
    private Task<T> Now<T>(Func<T> work) => Try(() =>
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return work();
        }
    });

    private Task Now(Action work) => Now(() =>
    {
        work();
        return true;
    });

    /// <summary>Microsoft.Data.Sqlite does its work on the caller's thread; its exceptions are captured in the task.</summary>
    private static Task<T> Try<T>(Func<T> work)
    {
        try
        {
            return Task.FromResult(work());
        }
        catch (Exception e)
        {
            return Task.FromException<T>(e);
        }
    }
}
