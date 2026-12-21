namespace Strom;

/// <summary>A type of nodes.</summary>
public sealed class NodeType(string name) : Descriptor(name)
{
    /// <summary>The name that a client shows where it has no translation. By default, it is derived from the name.</summary>
    public string DisplayName { get => field ?? Names.Display(Name); init; }

    /// <summary>The types of its nodes' parents. A function, because types can refer to each other.</summary>
    public required Func<NodeType[]> Under { get; init; }

    /// <summary>The permission that creates and deletes its nodes, and writes the properties that name no other permission.</summary>
    public required Permission Manage { get; init; }

    /// <summary>The permission that reads the properties that name no other permission.</summary>
    public Permission Read { get; init; } = Permission.Anyone;

    /// <summary>Its nodes are not stored.</summary>
    public bool Memory { get; init; }

    /// <summary>The properties of its nodes.</summary>
    public IReadOnlyList<Property> Properties { get; init; } = [];
    /// <summary>The rules that hold on its nodes (R2).</summary>
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    /// <summary>The actions that can be invoked on its nodes.</summary>
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    /// <summary>The signals that its nodes send.</summary>
    public IReadOnlyList<Signal> Signals { get; init; } = [];
}

/// <summary>What a module adds to a type of another module.</summary>
public sealed class Extension(NodeType of)
{
    /// <summary>The type that it extends.</summary>
    public NodeType Of => of;

    /// <summary>The permission that reads the properties it adds, if they name no other permission.</summary>
    public required Permission Read { get; init; }

    /// <summary>The permission that writes the properties it adds, if they name no other permission.</summary>
    public required Permission Manage { get; init; }

    /// <summary>The properties that it adds to the type.</summary>
    public IReadOnlyList<Property> Properties { get; init; } = [];
    /// <summary>The rules that it adds to the type.</summary>
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    /// <summary>The actions that it adds to the type.</summary>
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    /// <summary>The signals that it adds to the type.</summary>
    public IReadOnlyList<Signal> Signals { get; init; } = [];
}

/// <summary>
/// Returns how badly the rule is broken on a node, or 0 if it holds. No commit makes that worse (R2). It is a pure function of the node
/// and of what can be reached from it: it uses no clock, no device and no file. It reads everything, whoever commits.
/// </summary>
/// <param name="text">What is true when the rule holds, completing "The node ... .": "has a host and port of its own".</param>
public sealed class Rule(string name, string text, Func<Node, int> broken) : Descriptor(name)
{
    /// <summary>What is true when the rule holds, completing "The node ... .".</summary>
    public string Text => text;
    internal int Broken(Node node) => broken(node);
}

/// <summary>An operation on a node that does more than write it. The server has a handler for it.</summary>
public sealed class NodeAction(string name, Permission permission) : Descriptor(name)
{
    /// <summary>The name that a client shows where it has no translation. By default, it is derived from the name.</summary>
    public string DisplayName { get => field ?? Names.Display(Name); init; }

    /// <summary>The permission that invokes it on a node. It is also needed on each node that an argument refers to, unless the argument has its own <c>Needs</c>.</summary>
    public Permission Permission => permission;

    /// <summary>What the caller passes to it.</summary>
    public IReadOnlyList<Property> Arguments { get; init; } = [];
    /// <summary>What its handler returns to the caller.</summary>
    public IReadOnlyList<Property> Results { get; init; } = [];

    /// <summary>Conditions that all hold when it is invoked.</summary>
    public IReadOnlyList<Condition> When { get; init; } = [];

    /// <summary>Its handler's scope sees everything, and may write what the caller may not.</summary>
    public bool AsServer { get; init; }

    /// <summary>Whether its invocations are recorded in the audit log (Audit's E2). What its handler stores has a record in any case.</summary>
    public bool Audit { get; init; } = true;
}

/// <summary>A condition that a node holds one of several values in one of its own properties. It is data, so that clients can show why an action is not available.</summary>
public sealed class Condition
{
    internal Condition(Property property, IReadOnlyList<string> values) => (Property, Values) = (property, values);

    /// <summary>The property that holds the value.</summary>
    public Property Property { get; }

    /// <summary>As JSON.</summary>
    public IReadOnlyList<string> Values { get; }

    internal bool Holds(Held? held) => held?.Json is { } json && Values.Contains(json);
}

/// <summary>Something that happens to a node. Followers of the node deliver it, and it is not stored.</summary>
public sealed class Signal(string name, Permission permission) : Descriptor(name)
{
    /// <summary>The name that a client shows where it has no translation. By default, it is derived from the name.</summary>
    public string DisplayName { get => field ?? Names.Display(Name); init; }

    /// <summary>A follower delivers it only if the follower's account holds this permission on the node.</summary>
    public Permission Permission => permission;

    /// <summary>Its payload.</summary>
    public IReadOnlyList<Property> Payload { get; init; } = [];
}

/// <summary>What is loaded together. The name of everything it declares starts with the module's name and a dot.</summary>
public sealed class Module(string name)
{
    /// <summary>The start of every name that it declares, before the dot.</summary>
    public string Name => name;
    /// <summary>The permissions that it declares.</summary>
    public IReadOnlyList<Permission> Permissions { get; init; } = [];
    /// <summary>The types of nodes that it declares.</summary>
    public IReadOnlyList<NodeType> Types { get; init; } = [];
    /// <summary>What it adds to the types of other modules (M2).</summary>
    public IReadOnlyList<Extension> Extensions { get; init; } = [];

    /// <summary>Its name.</summary>
    public override string ToString() => name;
}
