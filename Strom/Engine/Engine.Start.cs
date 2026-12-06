namespace Strom;

public sealed partial class Engine
{
    internal static async Task<Engine> StartAsync(Server server, Schema schema, IStore? store, IReadOnlyDictionary<string, Func<ActionContext, Task>> handlers, CancellationToken cancelled)
    {
        List<Fact> facts = [];
        var last = store is null ? 0 : await store.LoadAsync(facts.Add, cancelled).ConfigureAwait(false);
        var world = World.Empty.Write(facts.Select(f => Write.Kept(f, schema))).At(last);

        var engine = new Engine(server, schema, store, handlers, world);
        await engine.TakeOutMemoryAsync().ConfigureAwait(false);
        await engine.WriteInitialValuesAsync().ConfigureAwait(false);
        engine.AcceptWhatIsBroken();
        return engine;
    }

    /// <summary>F4, for what was kept until a module said that it is <c>Memory</c>.</summary>
    private async Task TakeOutMemoryAsync()
    {
        var transition = new Transition(Schema, _world, [.. _world.Nodes.SelectMany(n => n.Value.All.Select(f => Cell.Fact(n.Key, f.Property, f.Key))).Where(c => !IsKept(_world, c)).Select(c => new Write(c, null))]);
        await HappenAsync(transition, [], [], isKept: _ => true).ConfigureAwait(false);
    }

    /// <summary>F3: also of what does not exist, as it may again. Each formula reads everything, the values of those before it included.</summary>
    private async Task WriteInitialValuesAsync()
    {
        var (world, writes) = (_world, new List<Write>());
        if (world.Find(Core.RootId) is null)
            Write(Cell.Fact(Core.RootId, EveryNode.Type), new Held(Schema.Find(Core.Root)!.TypeJson));
        foreach (var members in Schema.Types)
        {
            foreach (var id in world.Having(EveryNode.Type, members.TypeJson))
            {
                foreach (var property in members.Properties.Where(p => p.HasInitial && world.Find(id)![p.Name] is null))
                {
                    if (InitialOf(property, new Node(new WorldReader(Schema, world), id, members)) is { } initial)
                        Write(Cell.Fact(id, property.Name), initial);
                }
            }
        }
        await HappenAsync(new Transition(Schema, _world, writes), [], []).ConfigureAwait(false);

        void Write(Cell cell, Held held)
        {
            writes.Add(new(cell, held));
            world = world.Write([new(cell, held)]);
        }
    }

    /// <summary>R2: all rules are evaluated once, to know what they read. What they say is accepted.</summary>
    private void AcceptWhatIsBroken()
    {
        var existence = new Existence(Schema, _world);
        foreach (var (id, rule) in Schema.Types.SelectMany(t => new WorldReader(Schema, existence).OfType(t.Type).SelectMany(n => t.Rules.Select(r => (n.Id, r)))))
        {
            var reads = new HashSet<Cell>();
            BrokenOn(new WorldReader(Schema, existence, reads: reads).Find(id)!, rule);
            _ruleReads.Set((id, rule), reads);
        }
    }
}
