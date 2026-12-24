namespace Nodi;

/// <summary>The files that no commit has stored a <see cref="FileRef"/> for yet, and those that are being uploaded (Files' B4).</summary>
/// <param name="delete">Called with each file that was not used in time.</param>
internal sealed class UnusedFiles(FileSettings settings, TimeProvider time, Action<Uuid> delete)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Uuid, Unused> _files = [];

    /// <summary>A file whose bytes will now arrive.</summary>
    /// <param name="account">Null: server code creates it, for which there are no limits.</param>
    /// <exception cref="Refused">The account has reached one of its limits.</exception>
    public void Begin(Uuid file, long size, Uuid? account, FilePlace? place)
    {
        lock (_lock)
        {
            var others = account is null ? [] : _files.Values.Where(f => f.Account == account).ToList();
            if (account is not null && (others.Count(f => f.File is null) >= settings.Uploads || others.Count >= settings.UnusedFiles || size > settings.UnusedBytes - others.Sum(f => f.Size)))
                throw new Refused(Refusals.TooManyUploads());
            _files.Add(file, new Unused(account, place, size));
        }
    }

    /// <summary>The bytes are on disk. The file can be used now, and is deleted after a while if it is not.</summary>
    public void Complete(FileRef file)
    {
        lock (_lock)
        {
            var unused = _files[file.Id];
            unused.File = file;
            unused.Timer = time.CreateTimer(_ => DeleteIf(unused, () => unused.IsDue = true), null, settings.UnusedLifetime, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The bytes did not arrive, or a commit has named the file. It is no longer unused.</summary>
    public void Remove(Uuid file)
    {
        lock (_lock)
        {
            if (_files.Remove(file, out var unused))
                unused.Timer?.Dispose();
        }
    }

    /// <summary>Whether it is there, and unused.</summary>
    public bool Contains(FileRef file) => Find(file) is not null;

    /// <summary>Whether this account uploaded it for this place, and it is there and unused.</summary>
    public bool IsFor(FileRef file, Uuid? account, FilePlace place) => Find(file) is { } unused && unused.Account == account && unused.Place == place;

    /// <summary>Those of the files that are unused are not deleted before the result is disposed.</summary>
    public IDisposable Hold(IEnumerable<FileRef> files)
    {
        lock (_lock)
        {
            var held = files.Select(Find).OfType<Unused>().ToList();
            foreach (var unused in held)
                unused.Holds++;
            return new Holding(() => held.ForEach(u => DeleteIf(u, () => u.Holds--)));
        }
    }

    /// <summary>Not one that is still arriving, and none with another name, media type or size.</summary>
    private Unused? Find(FileRef file)
    {
        lock (_lock)
            return _files.GetValueOrDefault(file.Id) is { } unused && unused.File == file ? unused : null;
    }

    /// <summary>Deletes it if, after a change, its time is over and nothing holds it.</summary>
    private void DeleteIf(Unused unused, Action change)
    {
        lock (_lock)
        {
            change();
            if (!unused.IsDue || unused.Holds > 0 || !_files.Remove(unused.File!.Id))
                return;
        }
        delete(unused.File.Id);
    }

    private sealed class Unused(Uuid? account, FilePlace? place, long size)
    {
        public Uuid? Account => account;
        public FilePlace? Place => place;
        public long Size => size;

        /// <summary>Null: its bytes are still arriving.</summary>
        public FileRef? File { get; set; }

        /// <summary>Handlers that received it, and commits that name it.</summary>
        public int Holds { get; set; }
        public bool IsDue { get; set; }
        public ITimer? Timer { get; set; }
    }

    private sealed class Holding(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}
