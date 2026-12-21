namespace Strom;

/// <summary>Permissions on a node and on everything under it.</summary>
internal sealed record Grant(Uuid Node, IReadOnlySet<string> Permissions);

/// <summary>What is held on a node.</summary>
internal sealed class HeldPermissions(IReadOnlySet<string> names)
{
    public static readonly HeldPermissions None = new(new HashSet<string>());

    private readonly Dictionary<Members, bool> _doesSomething = [];

    /// <summary><c>*</c> stands for every permission except <see cref="Permission.Self"/> (V4).</summary>
    public bool Holds(string name) => names.Contains(name) || (names.Contains(Permission.All) && name != Permission.Self.Name);

    /// <summary>Whether it does something on a node of the type, or on a node that may be under it (V2).</summary>
    public bool DoesSomethingOn(Members type)
    {
        lock (_doesSomething)
        {
            if (!_doesSomething.TryGetValue(type, out var does))
                _doesSomething.Add(type, does = names.Contains(Permission.All) || names.Overlaps(type.Meaning));
            return does;
        }
    }
}

/// <summary>What an account may do. It is computed from the facts of the account and of its roles, like everything else.</summary>
internal sealed class Access : IEquatable<Access>
{
    private readonly Dictionary<Uuid, HashSet<string>> _granted = [];        // on the node itself
    private readonly Dictionary<Uuid, HeldPermissions> _held = [];           // for the same nodes, with what is granted above them
    private readonly HashSet<Uuid> _way = [];                                // the nodes above what the account sees, so that it can be shown the path to it

    /// <param name="ever">Including what has no effect now but may have one again: roles that are not there (A3).</param>
    public Access(Reader server, Uuid account, bool ever = false)
    {
        var grants = GrantsOf(server, account, ever).Append(new Grant(account, Permission.Self.Closure)).ToList();
        foreach (var grant in grants)
        {
            if (!_granted.TryGetValue(grant.Node, out var permissions))
                _granted.Add(grant.Node, permissions = []);
            permissions.UnionWith(grant.Permissions);
        }
        foreach (var node in _granted.Keys)
            _held.Add(node, new HeldPermissions(server.World.UpFrom(node).SelectMany(above => _granted.GetValueOrDefault(above) ?? []).ToHashSet()));
        foreach (var grant in grants.Where(g => server.Find(g.Node) is { } node && new HeldPermissions(g.Permissions).DoesSomethingOn(node.Members)))
            _way.UnionWith(server.World.UpFrom(grant.Node).Skip(1));
    }

    /// <summary>What is held on a node: what is granted on it and above it.</summary>
    public HeldPermissions On(World world, Uuid id)
    {
        for (var level = 0; level <= Bounds.Depth + 1; level++)   // a node that a commit would create too deep is judged as it would become, and is refused for that
        {
            if (_held.TryGetValue(id, out var held))
                return held;
            if (world.Find(id) is not { } node)
                break;
            id = node.Parent;
        }
        return HeldPermissions.None;
    }

    /// <summary>V2, for a node that exists.</summary>
    public bool Sees(Reader reader, Uuid id) => _way.Contains(id) || (reader.MembersOf(id) is { } type && On(reader.World, id).DoesSomethingOn(type));

    /// <summary>Whether it holds a permission on any node.</summary>
    public bool HoldsSomewhere(Permission permission) => _held.Values.Any(h => h.Holds(permission.Name));

    /// <summary>A3: whether it holds everything that a role or an account could ever do.</summary>
    public bool HoldsAllOf(Reader server, Uuid principal)
        => GrantsOf(server, principal, ever: true).All(g => On(server.World, g.Node) is var held && g.Permissions.All(held.Holds));

    /// <summary>A1 and A2: what a role grants, or an account's roles together. Nothing reaches beyond the node that the role or account is under.</summary>
    public static IReadOnlyList<Grant> GrantsOf(Reader server, Uuid principal, bool ever = false)
    {
        var world = server.World;
        if (world.Find(principal) is not { Parent: { IsEmpty: false } place } node)
            return [];
        IEnumerable<Grant> own;
        if (IsRole(principal))
        {
            var permissions = Elements(Core.Permissions).Where(p => !Permission.IsReserved(p.Text!))   // no role grants them (V4), even one that was stored before the rule
                .SelectMany(p => server.Schema.FindPermission(p.Text!)?.Closure ?? (IEnumerable<string>)[p.Text!]).ToHashSet();
            own = Elements(Core.Nodes).Select(n => new Grant(n.Node, permissions));
        }
        else
        {
            own = Elements(Core.Roles).Where(r => (server.Find(r.Node) is not null || ever) && IsRole(r.Node)).SelectMany(r => GrantsOf(server, r.Node, ever));
        }
        return [.. own.Select(g => world.IsUnder(g.Node, place) ? g : world.IsUnder(place, g.Node) ? g with { Node = place } : null).OfType<Grant>()];

        bool IsRole(Uuid id) => server.MembersOf(id)?.Type == Core.Role;

        // as they are written: what is not there now may be there again
        IEnumerable<Key> Elements(Property list)
        {
            server.Note(Cell.Elements(principal, list.Name));
            return node.Elements(list.Name).Keys;
        }
    }

    public bool Equals(Access? other) => ReferenceEquals(this, other) || (other is not null && _way.SetEquals(other._way) && _granted.Count == other._granted.Count
        && _granted.All(g => other._granted.TryGetValue(g.Key, out var theirs) && g.Value.SetEquals(theirs)));

    public override bool Equals(object? obj) => Equals(obj as Access);
    public override int GetHashCode() => _granted.Count;
}
