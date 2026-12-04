namespace Strom;

/// <summary>Remembers who has read which cells, to know whom a commit affects.</summary>
internal sealed class Dependents<T> where T : notnull
{
    private readonly Dictionary<T, Cell[]> _reads = [];
    private readonly Dictionary<Cell, HashSet<T>> _readers = [];

    public void Set(T reader, IReadOnlyCollection<Cell> reads)
    {
        Remove(reader);
        _reads.Add(reader, [.. reads]);
        foreach (var cell in reads)
        {
            if (!_readers.TryGetValue(cell, out var readers))
                _readers.Add(cell, readers = []);
            readers.Add(reader);
        }
    }

    public void Remove(T reader)
    {
        if (!_reads.Remove(reader, out var reads))
            return;
        foreach (var cell in reads)
        {
            var readers = _readers[cell];
            readers.Remove(reader);
            if (readers.Count == 0)
                _readers.Remove(cell);
        }
    }

    public HashSet<T> Of(IEnumerable<Cell> changed) => [.. changed.SelectMany(c => _readers.GetValueOrDefault(c) ?? [])];
}
