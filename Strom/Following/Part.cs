namespace Strom;

/// <summary>Part of what a follower follows: a node, and the nodes at most <see cref="Depth"/> levels under it.</summary>
/// <param name="node">It need not be there. It is sent when it is.</param>
public sealed class Part(Uuid node)
{
    public Uuid Node => node;

    /// <summary>The number of levels under the node: from 0, none, to <see cref="Bounds.Depth"/>, all, which is the default.</summary>
    public int Depth
    {
        get;
        init => field = value is >= 0 and <= Bounds.Depth ? value : throw new ArgumentOutOfRangeException(nameof(Depth), value, $"A depth is from 0 to {Bounds.Depth}.");
    } = Bounds.Depth;

    /// <summary>Only these, of all that the nodes have. Null: all of them.</summary>
    public IReadOnlyList<Property>? Properties { get; init; }

    public override string ToString() => $"{node} to depth {Depth}" + (Properties is null ? "" : $" with {string.Join(", ", Properties.Select(p => p.Name))}");
}

/// <summary>The parts that a follower follows, found by their nodes.</summary>
internal sealed class Parts
{
    private readonly Dictionary<Uuid, List<(int Depth, HashSet<string>? Properties)>> _at = [];
    private readonly int _deepest = -1;

    public Parts(IReadOnlyList<Part> list)
    {
        List = list;
        foreach (var part in list)
        {
            if (!_at.TryGetValue(part.Node, out var here))
                _at.Add(part.Node, here = []);
            here.Add((part.Depth, part.Properties?.Select(p => p.Name).ToHashSet()));
            _deepest = Math.Max(_deepest, part.Depth);
        }
    }

    public IReadOnlyList<Part> List { get; }

    /// <summary>Whether a part covers a node, as it lies in this world.</summary>
    /// <param name="properties">Of the node, those that the parts that cover it list. Null: all of them.</param>
    public bool Covers(World world, Uuid id, out IReadOnlySet<string>? properties)
    {
        var (covered, all, own) = (false, false, false);
        HashSet<string>? listed = null;   // until another one is added, that of a part
        for (var level = 0; level <= _deepest && !id.IsEmpty; level++)
        {
            foreach (var (depth, names) in _at.TryGetValue(id, out var here) ? here : [])
            {
                if (depth < level)
                    continue;
                covered = true;
                if (names is null)
                    all = true;
                else if (listed is null)
                    listed = names;
                else if (!own)
                    (listed, own) = ([.. listed, .. names], true);
                else
                    listed.UnionWith(names);
            }
            id = world.Find(id)?.Parent ?? default;
        }
        properties = all ? null : listed;
        return covered;
    }
}
