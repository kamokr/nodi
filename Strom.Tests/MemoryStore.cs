namespace Strom.Tests;

/// <summary>What a database is to the kernel: it stores facts, and returns them at the next start.</summary>
internal sealed class MemoryStore : IStore
{
    private readonly Dictionary<(Uuid Node, string Property, string? Key), Fact> _facts = [];
    private long _number;

    public IReadOnlyCollection<Fact> Facts => _facts.Values;

    /// <summary>Runs before a commit is stored: to inspect it, to wait, or to fail.</summary>
    public Func<StoredCommit, Task>? Saving { get; set; }

    /// <summary>With the same facts.</summary>
    public MemoryStore Copy()
    {
        var copy = new MemoryStore { _number = _number };
        foreach (var (cell, fact) in _facts)
            copy._facts.Add(cell, fact);
        return copy;
    }

    /// <summary>As if a server had stored it: what an older or a newer version wrote, for the next start.</summary>
    public void Keep(Fact fact) => _facts[(fact.Node, fact.Property, fact.Key)] = fact;

    public Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled)
    {
        foreach (var fact in _facts.Values)
            found(fact);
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
        foreach (var fact in commit.Written)
            _facts[(fact.Node, fact.Property, fact.Key)] = fact;
    }
}
