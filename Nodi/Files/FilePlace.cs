namespace Nodi;

/// <summary>Where a file that is uploaded will be used (Files' B3): in a property of a node, in a property of a node that is yet to be created, or in an argument of an action.</summary>
public sealed record FilePlace
{
    private FilePlace(Uuid node, string? typeOrAction, string property) => (Node, TypeOrAction, Property) = (node, typeOrAction, property);

    /// <summary>The node that holds the property or has the action. For a node that is yet to be created: its parent.</summary>
    public Uuid Node { get; }

    /// <summary>The name of the type of the node that is yet to be created, or of the action. Null: the place is a property of the node.</summary>
    public string? TypeOrAction { get; }

    /// <summary>The name of the property or of the argument.</summary>
    public string Property { get; }

    /// <summary>A property of a node.</summary>
    public static FilePlace Of(Uuid node, Valued<FileRef> property) => new(node, null, property.Name);

    /// <summary>A property of a node of this type that is yet to be created under the parent.</summary>
    public static FilePlace OfNew(Uuid parent, NodeType type, Valued<FileRef> property) => new(parent, type.Name, property.Name);

    /// <summary>An argument of an action on a node.</summary>
    public static FilePlace OfArgument(Uuid node, NodeAction action, Valued<FileRef> argument) => new(node, action.Name, argument.Name);

    /// <summary>Any of the three, with names from outside the server.</summary>
    /// <param name="typeOrAction">Which of the two it is follows from the name, because a name has one meaning on a server (W2). Null: the place is a property of the node.</param>
    public static FilePlace Named(Uuid node, string? typeOrAction, string property) => new(node, typeOrAction, property);
}
