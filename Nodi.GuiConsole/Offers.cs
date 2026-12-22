namespace Nodi.GuiConsole;

/// <summary>
/// What the console offers the user, worked out from the description and the copy alone (Type descriptions, "What a client does
/// with it"). The server judges every request again, so an offer is only advice.
/// </summary>
internal static class Offers
{
    /// <summary>The fact that lists what the account may do on a node (V5). The kernel's own name for it is internal.</summary>
    public const string May = "Nodi.May";

    private static readonly string Anyone = Permission.Anyone.Name, Nobody = Permission.Nobody.Name, Audit = Core.Audit.Name;

    /// <summary>Whether the account holds the permission on the node: it is <c>Nodi.Anyone</c>, or <c>Nodi.May</c> lists it there (V5). No account holds <c>Nodi.Nobody</c> (V4).</summary>
    public static bool Holds(Node node, string permission) => permission == Anyone || node.May.Any(p => p.Name == permission);

    /// <summary>Whether the user may edit the property of the node: the account holds its <c>write</c>.</summary>
    public static bool MayEdit(Node node, PropertyInfo property) => property.Write is { } write && Holds(node, write);

    /// <summary>Whether the node can be the target of the reference: the account holds the reference's <c>needs</c> on it, and its <c>to</c>, if it has one, lists the node's type.</summary>
    public static bool MayReferTo(Node target, PropertyInfo reference)
        => (reference.To is not { } to || to.Contains(target.Type.Name)) && Holds(target, reference.Needs ?? Anyone);

    /// <summary>Whether the user may create a node of the type under the parent: the type's <c>under</c> lists the parent's type, and the account holds the type's <c>manage</c> on the parent.</summary>
    public static bool MayCreate(Node parent, TypeInfo type) => type.Under.Contains(parent.Type.Name) && Holds(parent, type.Manage);

    /// <summary>Whether the user may delete the node: the account holds its type's <c>manage</c> on it, and it is not the root (N4).</summary>
    public static bool MayDelete(Node node, TypeInfo type) => node.Id != Core.RootId && Holds(node, type.Manage);

    /// <summary>Whether the user may invoke the action on the node: the account holds its <c>permission</c>, and the node's property has one of the values of each condition.</summary>
    /// <returns>Null: the account does not read what a condition depends on (V3), so the console cannot tell.</returns>
    public static bool? MayInvoke(Node node, TypeInfo type, ActionInfo action)
    {
        if (!Holds(node, action.Permission))
            return false;
        var unknown = false;
        foreach (var condition in action.When)
        {
            if (type.FindProperty(condition.Property) is not { } property || !Reads(node, property))
            {
                unknown = true;
                continue;
            }
            var json = node.Facts().FirstOrDefault(f => f.Property == condition.Property && f.Key is null)?.Json ?? "null";
            if (!condition.Values.Contains(json))
                return false;
        }
        return unknown ? null : true;
    }

    /// <summary>Whether the account reads the property of the node: it holds the property's <c>read</c>, or <c>Nodi.Audit</c> where the property's <c>read</c> is not <c>Nodi.Nobody</c> (V3).</summary>
    public static bool Reads(Node node, PropertyInfo property)
        => property.Read is { } read && (Holds(node, read) || (read != Nobody && Holds(node, Audit)));
}
