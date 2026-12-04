namespace Strom;

/// <summary>A type of nodes.</summary>
public sealed class NodeType(string name)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>The types of its nodes' parents. A function, as types may name each other.</summary>
    public required Func<NodeType[]> Under { get; init; }

    /// <summary>The permission that creates, deletes and restores its nodes, and writes the properties that name no other one.</summary>
    public required Permission Manage { get; init; }

    /// <summary>The permission that reads the properties that name no other one.</summary>
    public Permission Read { get; init; } = Permission.Anyone;

    /// <summary>Its nodes are gone after a restart.</summary>
    public bool Memory { get; init; }

    public IReadOnlyList<Property> Properties { get; init; } = [];
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    public IReadOnlyList<Signal> Signals { get; init; } = [];

    public override string ToString() => name;
}

/// <summary>What a module adds to a type of another one.</summary>
public sealed class Extension(NodeType of)
{
    public NodeType Of => of;

    /// <summary>The permission that reads the properties it adds, if they name no other one.</summary>
    public required Permission Read { get; init; }

    /// <summary>The permission that writes the properties it adds, if they name no other one.</summary>
    public required Permission Manage { get; init; }

    public IReadOnlyList<Property> Properties { get; init; } = [];
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    public IReadOnlyList<NodeAction> Actions { get; init; } = [];
    public IReadOnlyList<Signal> Signals { get; init; } = [];
}

/// <summary>
/// Says how badly it is broken on a node, or 0 if it holds. No commit makes that worse (R2). It is a pure function of the node
/// and of what can be reached from it: no time, no device, no file. It reads everything, whoever commits.
/// </summary>
/// <param name="text">What holds, for "The node ... .": "has a host and port of its own".</param>
public sealed class Rule(string name, string text, Func<Node, int> broken)
{
    public string Name => name;
    public string Text => text;
    internal int Broken(Node node) => broken(node);
    public override string ToString() => name;
}

/// <summary>Something to do with a node that is more than writing it. The server has a handler for it.</summary>
public sealed class NodeAction(string name, Permission permission)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>Invokes it on a node. It is also needed on each node that an argument names, unless the argument has its own <c>Needs</c>.</summary>
    public Permission Permission => permission;

    public IReadOnlyList<Property> Arguments { get; init; } = [];
    public IReadOnlyList<Property> Results { get; init; } = [];

    /// <summary>Conditions that all hold when it is invoked.</summary>
    public IReadOnlyList<Condition> When { get; init; } = [];

    /// <summary>Its handler's scope sees everything, and may write what the caller may not.</summary>
    public bool AsServer { get; init; }

    public override string ToString() => name;
}

/// <summary>That a node holds one of some values in a property of its own. It is data, so that clients can say why an action is not available.</summary>
public sealed class Condition
{
    internal Condition(Property property, IReadOnlyList<string> values) => (Property, Values) = (property, values);

    public Property Property { get; }

    /// <summary>As JSON.</summary>
    public IReadOnlyList<string> Values { get; }

    internal bool Holds(Held? held) => held?.Json is { } json && Values.Contains(json);
}

/// <summary>Something that happens to a node. It is told to those who follow the node, and not kept.</summary>
public sealed class Signal(string name, Permission permission)
{
    public string Name => name;
    public string DisplayName { get => field ?? Names.Display(name); init; }

    /// <summary>It is told to those who hold this on the node.</summary>
    public Permission Permission => permission;

    /// <summary>What it tells.</summary>
    public IReadOnlyList<Property> Payload { get; init; } = [];

    public override string ToString() => name;
}

/// <summary>What is loaded together. The names of all that it declares start with its own and a dot.</summary>
public sealed class Module(string name)
{
    public string Name => name;
    public IReadOnlyList<Permission> Permissions { get; init; } = [];
    public IReadOnlyList<NodeType> Types { get; init; } = [];
    public IReadOnlyList<Extension> Extensions { get; init; } = [];

    public override string ToString() => name;
}
