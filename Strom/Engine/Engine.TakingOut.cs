namespace Strom;

public sealed partial class Engine
{
    /// <summary>Permanently removes what a module that is not loaded has left: its nodes, as a delete removes them, and its properties of other nodes (N6). No one's view changes.</summary>
    /// <returns>The number of nodes.</returns>
    public async Task<int> ForgetAsync(string module)
    {
        if (Schema.Modules.Any(m => m.Name == module))
            throw new Refused(Why.Invalid, "Strom.IsLoaded", $"{module} is loaded.");
        await _commits.WaitAsync().ConfigureAwait(false);
        try
        {
            var world = _world;
            var (writes, nodes) = TakingOut(world, world.Nodes.Where(n => n.Value.TypeJson?.Trim('"') is { } type && Names.IsOf(type, module)).Select(n => n.Key));
            writes.AddRange(world.Nodes.SelectMany(n => n.Value.All.Where(f => Names.IsOf(f.Property, module)).Select(f => new Write(Cell.Fact(n.Key, f.Property, f.Key), null))));
            var transition = new Transition(Schema, world, writes);
            await HappenAsync(transition, Check(transition, out _), []).ConfigureAwait(false);
            return nodes;
        }
        finally
        {
            _commits.Release();
        }
    }

    /// <summary>N4: the nodes, what cannot exist without them, and the references to all of it, removed permanently.</summary>
    /// <returns>The writes that remove them, and the number of nodes.</returns>
    private (List<Write> Writes, int Nodes) TakingOut(World world, IEnumerable<Uuid> nodes)
    {
        var gone = nodes.Where(id => world.Find(id) is not null).ToHashSet();
        for (var next = new Queue<Uuid>(gone); next.TryDequeue(out var id);)
        {
            var needing = world.Having(EveryNode.Parent, id).Concat(Schema.Essentials.SelectMany(p => world.Having(p, id).Where(n => Schema.Find(world.Find(n))?.Find(p) is Ref { Essential: true })));
            foreach (var one in needing.Where(gone.Add))
                next.Enqueue(one);
        }

        // references are found by the node they refer to; to the kernel, a property that no loaded module declares holds only a value (W12), so it stays
        List<Write> writes = [];
        foreach (var id in gone)
        {
            writes.AddRange(world.Find(id)!.All.Select(f => new Write(Cell.Fact(id, f.Property, f.Key), null)));
            foreach (var property in Schema.References)
            {
                foreach (var naming in world.Having(property, id))
                    writes.Add(new(world[Cell.Fact(naming, property)]?.Target == id ? Cell.Fact(naming, property) : Cell.Fact(naming, property, id), null));
            }
        }
        return (writes, gone.Count);
    }
}
