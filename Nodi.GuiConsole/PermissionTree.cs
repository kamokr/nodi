namespace Nodi.GuiConsole;

/// <summary>A permission at one of its places in a <see cref="PermissionTree"/>.</summary>
/// <param name="Children">The permissions that it implies directly.</param>
internal sealed record PermissionItem(string Name, string DisplayName, IReadOnlyList<PermissionItem> Children);

/// <summary>
/// The permissions that a role can grant, as a tree: below each permission are those that it implies (A1), and at the top is
/// <c>*</c>, which stands for all of them (V4). A permission that several others imply is below each of them. Holding everything
/// below a permission is not holding the permission itself, which can do more.
/// </summary>
internal sealed class PermissionTree
{
    private readonly Dictionary<string, HashSet<string>> _implied = [];   // by permission: everything that is granted with it, directly or not
    private readonly List<PermissionInfo> _permissions;

    /// <param name="permissions">The permissions that the modules declare, in the order of the description.</param>
    /// <param name="listed">What the role lists. A name that the description does not have, such as that of a permission whose module is not loaded, is directly below <c>*</c>, after the others.</param>
    public PermissionTree(IReadOnlyList<PermissionInfo> permissions, IEnumerable<string> listed)
    {
        var described = permissions.ToDictionary(p => p.Name, StringComparer.Ordinal);
        _permissions = [.. permissions, .. listed.Where(n => n != Permission.All && !described.ContainsKey(n)).Distinct().Order(StringComparer.Ordinal).Select(n => new PermissionInfo(n, n, []))];
        foreach (var permission in permissions)
            ImpliedBy(permission);
        var below = permissions.SelectMany(p => p.Implies).ToHashSet();
        Root = new PermissionItem(Permission.All, Strings.AllPermissions, [.. _permissions.Where(p => !below.Contains(p.Name)).Select(ItemOf)]);

        HashSet<string> ImpliedBy(PermissionInfo permission)
        {
            if (!_implied.TryGetValue(permission.Name, out var implied))
                _implied.Add(permission.Name, implied = [.. permission.Implies, .. permission.Implies.SelectMany(n => ImpliedBy(described[n]))]);
            return implied;
        }

        PermissionItem ItemOf(PermissionInfo permission) => new(permission.Name, permission.DisplayName, [.. permission.Implies.Select(n => ItemOf(described[n]))]);
    }

    /// <summary><c>*</c>, with every permission below it.</summary>
    public PermissionItem Root { get; }

    /// <summary>The display names of the listed permissions with which a permission is granted, whether or not it is listed itself. If <c>*</c> is listed, it is the only one.</summary>
    /// <param name="listed">What the role lists.</param>
    public IReadOnlyList<string> GrantedWith(string name, IReadOnlySet<string> listed)
    {
        if (name == Permission.All)
            return [];
        if (listed.Contains(Permission.All))
            return [Root.DisplayName];
        return [.. _permissions.Where(p => listed.Contains(p.Name) && _implied.TryGetValue(p.Name, out var implied) && implied.Contains(name)).Select(p => p.DisplayName)];
    }
}
