namespace Strom;

public sealed partial class Engine
{
    /// <summary>Takes out for good what was deleted too long ago to be restored (N6). No one's view changes.</summary>
    /// <returns>The number of nodes.</returns>
    public Task<int> CleanUpAsync()
    {
        var until = Time.GetUtcNow() - _keepDeleted;
        return TakeOutAsync(world => world.Nodes.Where(n => n.Value[EveryNode.Deleted] is { } held && held.TryRead<DateTimeOffset>(out var at) && at <= until).Select(n => n.Key), _ => false);
    }

    /// <summary>Takes out for good what a module that is not loaded has left: its nodes, and its properties of other nodes (N6). No one's view changes.</summary>
    /// <returns>The number of nodes.</returns>
    public Task<int> ForgetAsync(string module)
    {
        if (Schema.Modules.Any(m => m.Name == module))
            throw new Refused(Why.Invalid, "Strom.IsLoaded", $"{module} is loaded.");
        return TakeOutAsync(world => world.Nodes.Where(n => n.Value.TypeJson?.Trim('"') is { } type && Names.IsOf(type, module)).Select(n => n.Key), property => Names.IsOf(property, module));
    }

    /// <summary>The nodes, what cannot exist without them, and the references to all of it.</summary>
    private async Task<int> TakeOutAsync(Func<World, IEnumerable<Uuid>> nodes, Func<string, bool> andProperty)
    {
        await _commits.WaitAsync().ConfigureAwait(false);
        try
        {
            var world = _world;
            var gone = nodes(world).ToHashSet();
            for (var next = new Queue<Uuid>(gone); next.TryDequeue(out var id);)
            {
                var needing = world.Having(EveryNode.Parent, id).Concat(Schema.Essentials.SelectMany(p => world.Having(p, id).Where(n => Schema.Find(world.Find(n))?.Find(p) is Ref { Essential: true })));
                foreach (var one in needing.Where(gone.Add))
                    next.Enqueue(one);
            }

            var writes = world.Nodes.SelectMany(n => n.Value.All.Where(f => gone.Contains(n.Key) || andProperty(f.Property) || gone.Contains(f.Held.Target) || gone.Contains(f.Key.Node)).Select(f => new Write(Cell.Fact(n.Key, f.Property, f.Key), null)));
            var transition = new Transition(Schema, world, [.. writes]);
            await HappenAsync(transition, Check(transition, out _), []).ConfigureAwait(false);
            return gone.Count;
        }
        finally
        {
            _commits.Release();
        }
    }
}
