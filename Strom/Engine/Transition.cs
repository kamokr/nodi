namespace Strom;

/// <summary>What writes make of a world: the next one, the cells that say something else there, and the nodes that came or went.</summary>
internal sealed class Transition
{
    private readonly Schema _schema;

    public Transition(Schema schema, World before, IEnumerable<Write> writes)
    {
        _schema = schema;
        (Was, Is) = (new Existence(schema, before), new Existence(schema, before.Write(writes, before.Sequence + 1, Changed)));
        Written = [.. Changed.Where(c => c.Kind == CellKind.Fact)];
        FindWhoCameAndWent();
    }

    public World Before => Was.World;
    public World After => Is.World;

    /// <summary>Which nodes existed before.</summary>
    public Existence Was { get; }

    /// <summary>Which nodes exist after it.</summary>
    public Existence Is { get; }

    public HashSet<Cell> Changed { get; } = [];

    /// <summary>The facts among them.</summary>
    public IReadOnlyList<Cell> Written { get; }

    public List<Uuid> Came { get; } = [];
    public List<Uuid> Went { get; } = [];

    /// <summary>The nodes that can look different to someone who may do the same as before: those that were written, those that came or went, and those that name these.</summary>
    public IReadOnlyCollection<Uuid> Touched()
        => Written.Select(c => c.Node).Concat(Came).Concat(Went).Concat(Came.Concat(Went).SelectMany(id => _schema.References.SelectMany(r => Having(r, id)))).ToHashSet();

    /// <summary>Those that hold it before or after.</summary>
    public IEnumerable<Uuid> Having(string property, Key value) => Before.Having(property, value).Union(After.Having(property, value));

    /// <summary>It begins with the nodes of which something was written that they cannot be without, and goes on with those that cannot be without these.</summary>
    private void FindWhoCameAndWent()
    {
        var next = new Queue<Uuid>(Written.Where(c => c.Property is EveryNode.Type or EveryNode.Parent or EveryNode.Deleted || _schema.Essentials.Contains(c.Property)).Select(c => c.Node));
        var asked = new HashSet<Uuid>();
        while (next.TryDequeue(out var id))
        {
            if (!asked.Add(id) || Was.Of(id) == Is.Of(id))
                continue;
            (Was.Of(id) ? Went : Came).Add(id);
            Changed.Add(Cell.Existence(id));
            foreach (var needing in _schema.Essentials.Prepend(EveryNode.Parent).SelectMany(p => Having(p, id)))
                next.Enqueue(needing);
        }
    }
}
