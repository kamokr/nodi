namespace Strom;

/// <summary>A type of nodes.</summary>
public sealed class NodeType(string name)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>The types of its nodes' parents. A function, because types can refer to each other.</summary>
    public required Func<NodeType[]> Under { get; init; }

    /// <summary>The permission that creates and deletes its nodes, and writes the properties that name no other permission.</summary>
    public required Permission Manage { get; init; }

    /// <summary>The permission that reads the properties that name no other permission.</summary>
    public Permission Read { get; init; } = Permission.Anyone;

    /// <summary>Its nodes are not stored.</summary>
    public bool Memory { get; init; }

    public IReadOnlyList<Property> Properties { get; init; } = [];
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    public IReadOnlyList<Signal> Signals { get; init; } = [];

    public override string ToString() => name;
}

/// <summary>What a module adds to a type of another module.</summary>
public sealed class Extension(NodeType of)
{
    public NodeType Of => of;

    /// <summary>The permission that reads the properties it adds, if they name no other permission.</summary>
    public required Permission Read { get; init; }

    /// <summary>The permission that writes the properties it adds, if they name no other permission.</summary>
    public required Permission Manage { get; init; }

    public IReadOnlyList<Property> Properties { get; init; } = [];
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    public IReadOnlyList<Signal> Signals { get; init; } = [];
}

/// <summary>
/// Returns how badly the rule is broken on a node, or 0 if it holds. No commit makes that worse (R2). It is a pure function of the node
/// and of what can be reached from it: it uses no clock, no device and no file. It reads everything, whoever commits.
/// </summary>
/// <param name="text">What is true when the rule holds, completing "The node ... .": "has a host and port of its own".</param>
public sealed class Rule(string name, string text, Func<Node, int> broken)
{
    public string Name => name;
    public string Text => text;
    internal int Broken(Node node) => broken(node);
    public override string ToString() => name;
}

/// <summary>An operation on a node that does more than write it. The server has a handler for it.</summary>
public sealed class NodeAction(string name, Permission permission)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>The permission that invokes it on a node. It is also needed on each node that an argument refers to, unless the argument has its own <c>Needs</c>.</summary>
    public Permission Permission => permission;

    public IReadOnlyList<Property> Arguments { get; init; } = [];
    public IReadOnlyList<Property> Results { get; init; } = [];

    /// <summary>Conditions that all hold when it is invoked.</summary>
    public IReadOnlyList<Condition> When { get; init; } = [];

    /// <summary>Its handler's scope sees everything, and may write what the caller may not.</summary>
    public bool AsServer { get; init; }

    public override string ToString() => name;
}

/// <summary>A condition that a node holds one of several values in one of its own properties. It is data, so that clients can show why an action is not available.</summary>
public sealed class Condition
{
    internal Condition(Property property, IReadOnlyList<string> values) => (Property, Values) = (property, values);

    public Property Property { get; }

    /// <summary>As JSON.</summary>
    public IReadOnlyList<string> Values { get; }

    internal bool Holds(Held? held) => held?.Json is { } json && Values.Contains(json);
}

/// <summary>Something that happens to a node. Followers of the node deliver it, and it is not stored.</summary>
public sealed class Signal(string name, Permission permission)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>A follower delivers it only if the follower's account holds this permission on the node.</summary>
    public Permission Permission => permission;

    /// <summary>Its payload.</summary>
    public IReadOnlyList<Property> Payload { get; init; } = [];

    public override string ToString() => name;
}

/// <summary>What is loaded together. The name of everything it declares starts with the module's name and a dot.</summary>
public sealed class Module(string name)
{
    public string Name => name;
    public IReadOnlyList<Permission> Permissions { get; init; } = [];
    public IReadOnlyList<NodeType> Types { get; init; } = [];
    public IReadOnlyList<Extension> Extensions { get; init; } = [];

    public override string ToString() => name;
}
