using System.Collections.Immutable;

namespace Nodi;

/// <summary>All facts at one moment (F1). A world never changes: a commit makes the next one.</summary>
internal sealed class World
{
    public static readonly World Empty = new(ImmutableDictionary<Uuid, NodeFacts>.Empty, ImmutableDictionary<(string, Key), Ids>.Empty, ImmutableDictionary<Uuid, ImmutableHashSet<Cell>>.Empty, 0);

    private readonly ImmutableDictionary<Uuid, NodeFacts> _nodes;
    private readonly ImmutableDictionary<(string Property, Key Value), Ids> _having;

    private readonly ImmutableDictionary<Uuid, ImmutableHashSet<Cell>> _naming;

    private World(ImmutableDictionary<Uuid, NodeFacts> nodes, ImmutableDictionary<(string, Key), Ids> having, ImmutableDictionary<Uuid, ImmutableHashSet<Cell>> naming, long sequence)
        => (_nodes, _having, _naming, Sequence) = (nodes, having, naming, sequence);

    /// <summary>The number of the last commit in it.</summary>
    public long Sequence { get; }

    public IEnumerable<KeyValuePair<Uuid, NodeFacts>> Nodes => _nodes;

    public NodeFacts? Find(Uuid id) => _nodes.GetValueOrDefault(id);

    public Held? this[Cell cell] => Find(cell.Node)?[cell.Property, cell.Key];

    /// <summary>The nodes that hold a value (as JSON), have an element with a key, or refer to a node. Not for secrets, files, records and arrays.</summary>
    public Ids Having(string property, Key value) => _having.GetValueOrDefault((property, value), Ids.None);

    /// <summary>The cells that name the file with this id.</summary>
    public IReadOnlyCollection<Cell> Naming(Uuid file) => _naming.GetValueOrDefault(file, []);

    /// <summary>Whether a cell holds exactly this.</summary>
    public bool Names(FileRef file) => Naming(file.Id).Any(c => this[c]!.File == file);

    /// <summary>The node and those above it, as they are written, whether they exist or not. Never more than the depth of a tree allows.</summary>
    public IEnumerable<Uuid> UpFrom(Uuid id)
    {
        for (var level = 0; level <= Bounds.Depth && Find(id) is { } node; level++)
        {
            yield return id;
            id = node.Parent;
        }
    }

    public bool IsUnder(Uuid id, Uuid top) => UpFrom(id).Contains(top);

    /// <summary>The same facts, after another commit.</summary>
    public World At(long sequence) => new(_nodes, _having, _naming, sequence);

    /// <param name="sequence">The number of the commit that writes. Null: not a commit yet, but a scope.</param>
    /// <param name="changed">Receives every cell to which a commit has written something different, and the cells that follow from them. <see cref="Existence"/> decides which nodes exist.</param>
    public World Write(IEnumerable<Write> writes, long? sequence = null, ICollection<Cell>? changed = null)
    {
        var (nodes, having, naming) = (_nodes.ToBuilder(), _having.ToBuilder(), _naming);   // few commits name files
        foreach (var (cell, held) in writes)
        {
            var facts = nodes.GetValueOrDefault(cell.Node) ?? NodeFacts.None;
            var old = facts[cell.Property, cell.Key];
            if (held is null == old is null && Held.AreSame(old, held))
                continue;   // F2: writing what is there already changes nothing

            facts = facts.With(cell.Property, cell.Key, held);
            if (facts.IsEmpty)
                nodes.Remove(cell.Node);
            else
                nodes[cell.Node] = facts;
            changed?.Add(cell);
            if (!cell.Key.IsNone)
                changed?.Add(Cell.Elements(cell.Node, cell.Property));

            if (old?.File is { } replaced)
                naming = naming[replaced.Id].Remove(cell) is { IsEmpty: false } others ? naming.SetItem(replaced.Id, others) : naming.Remove(replaced.Id);
            if (held?.File is { } file)
                naming = naming.SetItem(file.Id, naming.GetValueOrDefault(file.Id, []).Add(cell));

            var (was, now) = (LookedUpBy(cell.Key, old), LookedUpBy(cell.Key, held));
            if (was.Equals(now))
                continue;
            if (!was.IsNone)
                Put(cell.Property, was, having.GetValueOrDefault((cell.Property, was), Ids.None).Remove(cell.Node));
            if (!now.IsNone)
                Put(cell.Property, now, having.GetValueOrDefault((cell.Property, now), Ids.None).Add(cell.Node));
        }
        return new World(nodes.ToImmutable(), having.ToImmutable(), naming, sequence ?? Sequence);

        void Put(string property, Key value, Ids ids)
        {
            if (ids.Count == 0)
                having.Remove((property, value));
            else
                having[(property, value)] = ids;
            changed?.Add(Cell.Having(property, value));
        }
    }

    private static Key LookedUpBy(Key key, Held? held) => held switch
    {
        null or { IsNothing: true } => default,
        _ when !key.IsNone => key,
        { Json: null } => held.Target,
        { IsSecret: true } or { Json: ['{' or '[', ..] } => default,
        _ => held.Json,
    };
}
