using System.Text.Json;

namespace Nodi.Tests;

/// <summary>What a database is to the kernel: it stores facts, and returns them at the next start.</summary>
internal sealed class MemoryStore : IStore, IFileStore
{
    private readonly Dictionary<(Uuid Node, string Property, string? Key), Fact> _facts = [];
    private long _number;

    public IReadOnlyCollection<Fact> Facts => _facts.Values;

    /// <summary>Runs before a commit is stored: to inspect it, to wait, or to fail.</summary>
    public Func<StoredCommit, Task>? Saving { get; set; }

    /// <summary>With the same facts and files.</summary>
    public MemoryStore Copy()
    {
        var copy = new MemoryStore { _number = _number };
        foreach (var (cell, fact) in _facts)
            copy._facts.Add(cell, fact);
        foreach (var (cell, file) in _naming)
            copy._naming.Add(cell, file);
        lock (_files)
        {
            foreach (var (file, bytes) in _files)
                copy._files.Add(file, bytes);
        }
        return copy;
    }

    // ---- files (Files), by the contract of IFileStore ----

    private readonly Dictionary<Uuid, byte[]> _files = [];
    private readonly Dictionary<(Uuid Node, string Property, string? Key), Uuid> _naming = [];   // the cells that name files, whether or not their module is loaded

    /// <summary>The files that it holds.</summary>
    public HashSet<Uuid> Files
    {
        get { lock (_files) return [.. _files.Keys]; }
    }

    /// <summary>The files that its facts name.</summary>
    public HashSet<Uuid> Named => [.. _naming.Values];

    /// <summary>Runs before the bytes of a file are read: to wait, or to fail.</summary>
    public Func<Uuid, Task>? Creating { get; set; }

    /// <summary>What a file is read from in place of its bytes, or fails. Null: the file is not there.</summary>
    public Func<Uuid, Stream?>? Opening { get; set; }

    public async Task<long> CreateAsync(Uuid file, Stream content, CancellationToken cancelled)
    {
        if (Creating is { } creating)
            await creating(file);
        using var bytes = new MemoryStream();
        await content.CopyToAsync(bytes, cancelled);
        lock (_files)
            _files.Add(file, bytes.ToArray());
        return bytes.Length;
    }

    public Stream? Open(Uuid file)
    {
        if (Opening is { } opening)
            return opening(file);
        lock (_files)
            return _files.TryGetValue(file, out var bytes) ? new MemoryStream(bytes, writable: false) : null;
    }

    public void Delete(Uuid file)
    {
        Assert.DoesNotContain(file, Named, "the engine deletes only what no fact names");
        lock (_files)
            Assert.IsTrue(_files.Remove(file), "a file is deleted once");
    }

    /// <summary>B8: the store deletes what no fact names any more. At the start, that is also what none has ever named.</summary>
    private void DeleteUnnamed(IEnumerable<Uuid> files)
    {
        var named = Named;
        lock (_files)
        {
            foreach (var file in files.Where(f => !named.Contains(f)).ToList())
                _files.Remove(file);
        }
    }

    /// <summary>As if a server had stored it: what an older or a newer version wrote, for the next start.</summary>
    public void Keep(Fact fact) => _facts[(fact.Node, fact.Property, fact.Key)] = fact;

    public Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled)
    {
        foreach (var fact in _facts.Values)
            found(fact);
        DeleteUnnamed(Files);
        return Task.FromResult(_number);
    }

    public async Task SaveAsync(StoredCommit commit)
    {
        if (Saving is { } saving)
            await saving(commit);
        Assert.IsGreaterThan(_number, commit.Number);
        Assert.IsGreaterThan(0, commit.Written.Count + commit.TakenOut.Count);
        var cells = commit.Written.Concat(commit.TakenOut).Select(f => (f.Node, f.Property, f.Key)).ToHashSet();
        Assert.IsTrue(commit.Before.All(f => f.Json is not null && cells.Contains((f.Node, f.Property, f.Key)) && _facts.ContainsKey((f.Node, f.Property, f.Key))), "what was before belongs to cells that the commit writes, and was stored");
        Assert.IsFalse(commit.Before.Any(f => commit.Secrets.Contains(f.Property)), "no secret is given as what was before");
        Assert.IsTrue(commit.TakenOut.All(f => f.Json is null && _facts.Remove((f.Node, f.Property, f.Key))), "what was removed had been stored");
        _number = commit.Number;
        List<Uuid> were = [];
        foreach (var fact in commit.Written.Concat(commit.TakenOut))
        {
            var cell = (fact.Node, fact.Property, fact.Key);
            if (_naming.Remove(cell, out var was))
                were.Add(was);
            if (fact.Json is not null && commit.Files.Contains(fact.Property))
            {
                var file = JsonSerializer.Deserialize<FileRef>(fact.Json, NodiJson.Options)!;
                Assert.Contains(file.Id, Files, "B7: the bytes are on disk before a fact names the file");
                _naming.Add(cell, file.Id);
            }
        }
        foreach (var fact in commit.Written)
            _facts[(fact.Node, fact.Property, fact.Key)] = fact;
        DeleteUnnamed(were);
    }
}
