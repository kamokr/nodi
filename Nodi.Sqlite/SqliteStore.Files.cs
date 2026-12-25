using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Nodi;

/// <summary>The bytes of files, in a folder next to the database (P9).</summary>
public sealed partial class SqliteStore
{
    private readonly FileFolder _files;
    private readonly List<Fact> _missingFiles = [];

    private readonly Lock _filesLock = new();              // for the fields below; never held while the disk is used
    private readonly Queue<Uuid> _unnamed = new();         // files to delete: no fact names them, or ever will
    private readonly List<Uuid> _notDeleted = [];          // those that could not be deleted
    private Task _deleting = Task.CompletedTask;
    private bool _isDeleting, _isClosing;
    private bool _isUncertain;                             // the last commit failed, but the disk may have stored it
    private int _creating, _backingUp;

    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource _noneCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _copying = new(1, 1);   // backups in the same folder share their files

    /// <summary>The facts that name a file which was not in the folder when the store was opened (P9). The program that starts the server reports them.</summary>
    public IReadOnlyList<Fact> MissingFiles => _missingFiles;

    /// <summary>Called when a file that nothing needs any more could not be deleted, with its id and the reason. The store tries again when it deletes the next one, and at the next start. One that a start could not delete is reported when that next try fails too.</summary>
    public Action<Uuid, Exception>? FileNotDeleted { get; set; }

    /// <summary>For tests: a disk that may fail before each step of writing a file, also into a backup, and after the last.</summary>
    internal Action? FileDisk { set => _files.Disk = value; }

    /// <summary>Where the bytes are.</summary>
    internal FileFolder Files => _files;

    // ---- the engine's IFileStore ----

    /// <inheritdoc/>
    public async Task<long> CreateAsync(Uuid file, Stream content, CancellationToken cancelled)
    {
        lock (_filesLock)
        {
            ObjectDisposedException.ThrowIf(_isClosing, this);
            _creating++;
        }
        try
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancelled, _closing.Token);
            return await _files.WriteAsync(file, content, either.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            DeleteNow(file);
            ObjectDisposedException.ThrowIf(e is OperationCanceledException && !cancelled.IsCancellationRequested, this);
            throw;
        }
        finally
        {
            lock (_filesLock)
            {
                if (--_creating == 0 && _isClosing)
                    _noneCreated.TrySetResult();
            }
        }
    }

    /// <inheritdoc/>
    public Stream? Open(Uuid file) => _files.Open(file);

    /// <inheritdoc/>
    public void Delete(Uuid file) => DeleteSoon([file]);

    // ---- deleting ----

    /// <summary>
    /// Deletes files that no fact names any more, or has ever named, while commits continue. It waits while a backup is being made,
    /// which may still copy them, and after a commit that failed, because a fact that the disk stored may name them (P9).
    /// </summary>
    /// <param name="files">None: only those that have been waiting.</param>
    private void DeleteSoon(IReadOnlyCollection<Uuid> files)
    {
        lock (_filesLock)
        {
            if (files.Count > 0)
            {
                foreach (var file in files.Concat(_notDeleted))
                    _unnamed.Enqueue(file);
                _notDeleted.Clear();
            }
            if (_isDeleting)
                return;
            _isDeleting = true;
            _deleting = Task.Run(DeleteUnnamed);
        }
    }

    private void DeleteUnnamed()
    {
        while (Next(out var file))
        {
            try
            {
                if (!IsNamed(file))
                    _files.Delete(file);
            }
            catch (ObjectDisposedException)   // the store is closed: the next start deletes it
            {
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
            {
                lock (_filesLock)
                    _notDeleted.Add(file);
                FileNotDeleted?.Invoke(file, e);
            }
        }

        bool Next(out Uuid next)
        {
            next = default;
            lock (_filesLock)
            {
                return _isDeleting &= _backingUp == 0 && !_isUncertain && _unnamed.TryDequeue(out next);
            }
        }
    }

    /// <summary>What is left of an upload that did not complete. No fact can name it.</summary>
    private void DeleteNow(Uuid file)
    {
        try
        {
            _files.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DeleteSoon([file]);
        }
    }

    private bool IsNamed(Uuid file)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            Bind(_named, null, [file.ToByteArray()]);
            return _named.ExecuteScalar() is not null;
        }
    }

    // ---- storing ----

    /// <summary>The id of the file that a fact names, if its property holds files.</summary>
    private static byte[]? FileOf(StoredCommit commit, Fact fact)
        => fact.Json is not null && commit.Files.Contains(fact.Property) ? JsonSerializer.Deserialize<FileRef>(fact.Json, NodiJson.Options)!.Id.ToByteArray() : null;

    /// <summary>After a commit that is on disk, or one that failed.</summary>
    /// <param name="replaced">The files that a cell named before the commit. Another cell can still name them.</param>
    private void Stored(bool hasFailed, IReadOnlyCollection<Uuid> replaced)
    {
        lock (_filesLock)
            _isUncertain = hasFailed;
        DeleteSoon(replaced);
    }

    // ---- opening ----

    /// <summary>A new database names no files, so opening it would delete those that another one has left in the folder.</summary>
    private void RefuseFilesOfAnother()
    {
        if (Directory.Exists(_files.Path) && _files.Files().Any())
            throw new InvalidOperationException($"{_path} is new, but {_files.Path} already holds files. Restore the database that they belong to, or move the folder elsewhere.");
    }

    /// <summary>P9: a folder that is not there, although facts name files in it, is on a disk that is not mounted, for example.</summary>
    private void RequireFolder()
    {
        if (!Directory.Exists(_files.Path) && Scalar(_db, "SELECT 1 FROM Facts WHERE File IS NOT NULL LIMIT 1") is not null)
            throw new DirectoryNotFoundException($"{_files.Path} does not exist, but facts in {_path} name files in it.");
    }

    /// <summary>P9: deletes every file that no fact names, and finds the facts whose file is not there.</summary>
    private void TidyFolder()
    {
        Directory.CreateDirectory(_files.Path);
        var named = NamedIn(_db);
        foreach (var (file, isComplete) in _files.Files().ToList())
        {
            try
            {
                if (!named.Contains(file))
                    _files.Delete(file);
                else if (!isComplete)
                    _files.Complete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && !named.Contains(file))
            {
                _notDeleted.Add(file);   // which does not stop the server
            }
        }

        using var read = Command(_db, null, "SELECT Node, Property, Key, Json, File FROM Facts WHERE File IS NOT NULL");
        using var row = read.ExecuteReader();
        while (row.Read())
        {
            if (!_files.Holds(new Uuid(row.GetFieldValue<byte[]>(4))))
                _missingFiles.Add(Fact(new Uuid(row.GetFieldValue<byte[]>(0)), row.GetString(1), row.GetString(2), row.GetString(3)));
        }
    }

    private static HashSet<Uuid> NamedIn(SqliteConnection db)
    {
        HashSet<Uuid> named = [];
        using var read = Command(db, null, "SELECT File FROM Facts WHERE File IS NOT NULL");
        using var row = read.ExecuteReader();
        while (row.Read())
            named.Add(new Uuid(row.GetFieldValue<byte[]>(0)));
        return named;
    }

    // ---- backups ----

    /// <summary>P8: copies the files that a copy of the database names into the folder next to it, except for those that an earlier backup has copied. One that is not in the store's folder cannot be copied.</summary>
    private async Task CopyFilesAsync(string backup)
    {
        var named = NamedInBackup(backup);
        var copies = CopiesIn(Path.GetDirectoryName(Path.GetFullPath(backup))!);
        copies.Disk = _files.Disk;
        await _copying.WaitAsync(_closing.Token).ConfigureAwait(false);
        try
        {
            foreach (var file in named.Where(f => !copies.Holds(f)))
            {
                await using var bytes = _files.Open(file);
                _closing.Token.ThrowIfCancellationRequested();   // from then on, another server can have deleted it
                if (bytes is not null)
                    await copies.WriteAsync(file, bytes, _closing.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            _copying.Release();
        }
    }

    /// <summary>Deletes from the folder <c>files</c>, which the backups in a folder share, those that none of these backups names (P8). No backup may be made in the folder meanwhile.</summary>
    /// <param name="folder">The folder of the backups.</param>
    /// <param name="backups">The paths of all the backups that remain. If one of them cannot be read, this throws, and deletes nothing.</param>
    /// <param name="notDeleted">Called for each file that could not be deleted, with its path and the reason.</param>
    public static void DeleteFilesOfOldBackups(string folder, IEnumerable<string> backups, Action<string, Exception> notDeleted)
    {
        var copies = CopiesIn(folder);
        if (!Directory.Exists(copies.Path))
            return;
        HashSet<Uuid> named = [];
        foreach (var backup in backups)
        {
            try
            {
                named.UnionWith(NamedInBackup(backup));
            }
            catch (SqliteException e)
            {
                throw new InvalidDataException($"{backup} cannot be read as a backup: {e.Message}", e);
            }
        }
        foreach (var file in copies.Files().Select(f => f.File).Where(f => !named.Contains(f)).ToList())
        {
            try
            {
                copies.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                notDeleted(copies.PathOf(file), e);
            }
        }
    }

    private static FileFolder CopiesIn(string backups) => new(Path.Combine(backups, "files"));

    /// <returns>None, if it was made before the upgrade to the layout with files.</returns>
    private static HashSet<Uuid> NamedInBackup(string path)
    {
        using var db = Connect(path, SqliteOpenMode.ReadOnly);
        return (long)Scalar(db, "PRAGMA user_version")! < LayoutWithFiles ? [] : NamedIn(db);
    }

    // ---- closing ----

    /// <summary>Gives up the uploads that are running, and stops deleting.</summary>
    private async Task CloseFilesAsync()
    {
        Task deleting;
        lock (_filesLock)
        {
            _isClosing = true;
            if (_creating == 0)
                _noneCreated.TrySetResult();
            deleting = _deleting;
        }
        await _closing.CancelAsync().ConfigureAwait(false);
        await _noneCreated.Task.ConfigureAwait(false);
        await deleting.ConfigureAwait(false);
    }
}
