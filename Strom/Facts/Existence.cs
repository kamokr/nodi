namespace Strom;

/// <summary>
/// N2 in one world. A node exists if it is fit to: it is not deleted, its type is loaded, and its parent is of a type it may be
/// under. And if all it needs exists too: its parent, and what its essential references name. Nodes that need only each other
/// hold each other up.
/// </summary>
internal sealed class Existence(Schema schema, World world)
{
    private Dictionary<Uuid, bool>? _known;   // only of nodes that need more than what is above them, which are few

    public World World => world;

    public bool Of(Uuid id)
    {
        var (at, needsMore) = (id, false);
        for (var level = 0; level <= Bounds.Depth; level++)
        {
            if (at == Core.RootId)
                return !needsMore || Search(id);
            if (world.Find(at) is not { } node || !IsFit(node, out var type))
                return false;
            needsMore |= type.Essentials.Count > 0;
            at = node.Parent;
        }
        return false;
    }

    private bool IsFit(NodeFacts node, out Members type)
    {
        type = schema.Find(node)!;
        return type is not null && !node.IsDeleted && schema.Find(world.Find(node.Parent)) is { } above && type.MayBeUnder(above.Type);
    }

    /// <summary>Looks at each node once, however long the way is, and remembers what it has learned about them.</summary>
    private bool Search(Uuid id)
    {
        _known ??= new() { [Core.RootId] = true };
        var (path, asked) = (new Stack<(Uuid Id, Queue<Uuid> Needs)>(), new HashSet<Uuid>());
        path.Push((default, new([id])));
        while (path.Count > 0)
        {
            if (!path.Peek().Needs.TryDequeue(out var need))
            {
                path.Pop();
                continue;
            }
            if (_known.TryGetValue(need, out var exists) ? exists : !asked.Add(need))
                continue;   // it is there, or is being asked about already
            if (!_known.ContainsKey(need) && NeedsOf(need) is { } needs)
            {
                path.Push((need, needs));
                continue;
            }
            foreach (var (needing, _) in path)
                _known[needing] = false;
            return _known[need] = false;
        }
        foreach (var there in asked)
            _known[there] = true;
        return true;
    }

    /// <summary>Null: it is not fit to exist, whatever the others do.</summary>
    private Queue<Uuid>? NeedsOf(Uuid id)
    {
        if (world.Find(id) is not { } node || !IsFit(node, out var type))
            return null;
        var needs = new Queue<Uuid>([node.Parent]);
        foreach (var essential in type.Essentials)
        {
            if (node[essential.Name] is not { } held || schema.Find(world.Find(held.Target)) is not { } named || !((IReference)essential).Allows(named.Type))
                return null;
            needs.Enqueue(held.Target);
        }
        return needs;
    }
}
