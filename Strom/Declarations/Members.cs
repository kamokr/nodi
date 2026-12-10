namespace Strom;

/// <summary>The members of a type once the modules are loaded: what the type declares, and what extensions add.</summary>
internal sealed class Members
{
    private readonly Dictionary<string, Property> _properties;
    private HashSet<NodeType>? _under;

    public Members(NodeType type, IReadOnlyList<Extension> extensions)
    {
        Type = type;
        TypeJson = $"\"{type.Name}\"";
        Properties =
        [
            .. type.Properties.Select(p => p with { Read = p.Read ?? type.Read, Write = p.Write ?? type.Manage }),
            .. extensions.SelectMany(e => e.Properties.Select(p => p with { Read = p.Read ?? e.Read, Write = p.Write ?? e.Manage })),
        ];
        Essentials = [.. Properties.OfType<Ref>().Where(r => r.Essential)];
        Rules = [.. type.Rules, .. extensions.SelectMany(e => e.Rules)];
        Actions = [.. type.Actions, .. extensions.SelectMany(e => e.Actions)];
        Signals = [.. type.Signals, .. extensions.SelectMany(e => e.Signals)];
        _properties = Properties.ToDictionary(p => p.Name);
    }

    public NodeType Type { get; }

    /// <summary>The name, as the fact <c>Strom.Type</c> holds it.</summary>
    public string TypeJson { get; }

    /// <summary>With their permissions filled in.</summary>
    public IReadOnlyList<Property> Properties { get; }

    public IReadOnlyList<Ref> Essentials { get; }
    public IReadOnlyList<Rule> Rules { get; }
    public IReadOnlyList<NodeAction> Actions { get; }
    public IReadOnlyList<Signal> Signals { get; }

    /// <summary>The permissions that do something on its nodes, or create something under them (V5).</summary>
    public IReadOnlyCollection<Permission> Here { get; internal set; } = [];

    /// <summary>The names of those that do something on its nodes, or on a node that may be under them (V2).</summary>
    public HashSet<string> Meaning { get; } = [];

    public Property? Find(string property) => _properties.GetValueOrDefault(property);

    public bool MayBeUnder(NodeType parent) => (_under ??= [.. Type.Under()]).Contains(parent);

    /// <summary>The permissions that its declarations name: those that read and write its properties, invoke its actions, receive its signals and manage it.</summary>
    internal IEnumerable<Permission> Uses() => Properties.SelectMany(p => new[] { p.Read!, p.Write! })
        .Concat(Actions.Select(a => a.Permission)).Concat(Signals.Select(s => s.Permission)).Append(Type.Manage)
        .Where(p => p != Permission.Anyone && p != Permission.Nobody);
}
