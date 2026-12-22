namespace Strom;

/// <summary>A client's copy of its account's view, which changes only through the messages that it applies. It is read like a world on the server.</summary>
/// <param name="schema">The server's, or one that is built from its description.</param>
public sealed class Copy(Schema schema)
{
    private volatile World _world = World.Empty;

    /// <summary>The commit that it has reached.</summary>
    public long Sequence => _world.Sequence;

    /// <summary>The copy as it is now. A later message does not change what is read here.</summary>
    public Reader Read() => new OfCopy(schema, _world);

    /// <summary>Each message once, in their order.</summary>
    public void Apply(Change change)
    {
        var (world, gone) = (_world, new Queue<Uuid>(change.Gone));
        while (gone.TryDequeue(out var id))
        {
            foreach (var child in world.Having(EveryNode.Parent, id))
                gone.Enqueue(child);
            world = world.Write((world.Find(id)?.All ?? []).Select(f => new Write(Cell.Fact(id, f.Property, f.Key), null)).ToList());
        }
        _world = world.Write(change.Facts.Select(f => Write.Of(f, schema) is var write && f.Json is null ? write with { Held = null } : write)).At(change.Sequence);
    }

    /// <summary>Everything in it is there: the server has decided that, and what may be done on it.</summary>
    private sealed class OfCopy(Schema schema, World world) : Reader(schema)
    {
        internal override Existence Existence { get; } = new(schema, world);
        internal override bool Contains(Uuid id) => MembersOf(id) is not null;
        internal override Held? Shown(Property declared, Key key, Held? held) => held;
        internal override bool ShowsMay => true;   // the Strom.May facts that it was sent, of which a copy of what the server sees has none
        internal override IReadOnlyCollection<Permission> MayOn(Node node) => [.. World.Find(node.Id)!.Elements(EveryNode.May).Keys.Select(p => Schema.FindPermission(p.Text!)).OfType<Permission>()];
    }
}
