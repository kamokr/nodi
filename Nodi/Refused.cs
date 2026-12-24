namespace Nodi;

/// <summary>Why something is refused.</summary>
public enum Why
{
    /// <summary>A node is not there for whoever asks.</summary>
    NotFound,

    /// <summary>The caller sees the node but does not hold the permission, or would change a role or an account that can do more than the caller can.</summary>
    Forbidden,

    /// <summary>The request does not fit the declarations, or makes a rule worse.</summary>
    Invalid,

    /// <summary>What the request was based on has changed, an id is already taken, or data that the caller cannot see are in the way.</summary>
    Conflict,

    /// <summary>The node is not in a state that allows it, or it is not possible at the moment.</summary>
    NotNow,
}

/// <summary>One reason why something is refused, or would be.</summary>
/// <param name="Name">The translation key. For a broken rule, the rule's name.</param>
/// <param name="Text">In English.</param>
public sealed record Problem(Why Why, string Name, string Text, Uuid? Node = null, string? Property = null);

/// <summary>Thrown when something is refused. None of it has taken effect.</summary>
public sealed class Refused : Exception
{
    /// <param name="name">The translation key. It starts with the module's name and a dot.</param>
    /// <param name="text">In English.</param>
    public Refused(Why why, string name, string text, Uuid? node = null, Property? property = null) : this(new Problem(why, name, text, node, property?.Name)) { }

    /// <param name="problems">At least one.</param>
    /// <param name="retryAfter">Set when sign-in attempts are refused for a while.</param>
    public Refused(IReadOnlyList<Problem> problems, TimeSpan? retryAfter = null) : base(string.Join(' ', problems.Select(p => p.Text)))
    {
        ArgumentOutOfRangeException.ThrowIfZero(problems.Count, nameof(problems));
        (Problems, RetryAfter) = (problems, retryAfter);
    }

    internal Refused(params IReadOnlyList<Problem> problems) : this(problems, null) { }

    internal Refused(Problem problem, TimeSpan retryAfter) : this([problem], retryAfter) { }

    /// <summary>Everything that is wrong, as far as the caller is allowed to know. At least one.</summary>
    public IReadOnlyList<Problem> Problems { get; }

    /// <summary>Why the first problem is refused.</summary>
    public Why Why => Problems[0].Why;
    /// <summary>The translation key of the first problem.</summary>
    public string Name => Problems[0].Name;

    /// <summary>When to try again, if sign-in attempts are refused for a while. Null: trying again changes nothing by itself.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>Thrown to the caller of a handler that failed. The cause is written only to the log.</summary>
public sealed class Failed(string what) : Exception($"An error occurred in {what}.");

/// <summary>The problems that the core reports. Anything that the caller does not see is refused with the same text as anything that never existed.</summary>
internal static class Refusals
{
    public static Problem NotFound(Uuid id, Property? property = null) => new(Why.NotFound, "Nodi.NotFound", $"There is no node {id}.", id, property?.Name);

    /// <summary>The same for a file that never existed and for one that is not there for whoever asks (Files' B5).</summary>
    public static Problem NoFile(Uuid file, Uuid? id = null, Property? property = null) => new(Why.NotFound, "Nodi.NoFile", $"There is no file {file}.", id, property?.Name);

    // ---- what an account may not do ----

    public static Problem Disabled() => new(Why.Forbidden, "Nodi.Disabled", "The account is disabled or deleted.");
    public static Problem MayNot(Uuid id, string what, Permission needed, Property? property = null) => new(Why.Forbidden, "Nodi.Forbidden", $"{what} requires {needed} on {id}.", id, property?.Name);
    public static Problem MayNotReadLog() => new(Why.Forbidden, "Nodi.Forbidden", $"Reading the audit log requires {Core.Audit}.");
    public static Problem DoesMore(Uuid id) => new(Why.Forbidden, "Nodi.DoesMore", $"{id} can do more than you can.", id);

    // ---- what does not fit the declarations ----

    public static Problem NoType(string type) => new(Why.Invalid, "Nodi.NoType", $"There is no type {type}.");
    public static Problem NotRandom(Uuid id) => new(Why.Invalid, "Nodi.NotRandom", $"{id} is not a random id.", id);
    public static Problem NoProperty(Uuid? id, string of, string property) => new(Why.Invalid, "Nodi.NoProperty", $"{of} has no {property}.", id, property);
    public static Problem NoAction(Uuid id, NodeType type, NodeAction action) => NoAction(id, type, action.Name);
    public static Problem NoAction(Uuid id, NodeType type, string action) => new(Why.Invalid, "Nodi.NoAction", $"{type} has no {action}.", id);
    public static Problem NoSignal(Uuid id, NodeType type, Signal signal) => new(Why.Invalid, "Nodi.NoSignal", $"{type} has no {signal}.", id);
    public static Problem NoValue(Property property) => new(Why.Invalid, "Nodi.NoValue", $"This is not a valid value for {property}.", Property: property.Name);
    public static Problem WouldChange(Property property) => new(Why.Invalid, "Nodi.NoValue", $"The value for {property} would not read back unchanged, as text with an unpaired surrogate would not.", Property: property.Name);
    public static Problem TooLong(Property property) => new(Why.Invalid, "Nodi.TooLong", $"The value for {property} is larger than {Bounds.ValueBytes / 1024} KiB.", Property: property.Name);
    public static Problem NoKey(Property property) => new(Why.Invalid, "Nodi.NoKey", $"A key in {property} has 1 to {Bounds.KeyLength} characters and contains no unpaired surrogate.", Property: property.Name);
    public static Problem NotLookedUp(Property property) => new(Why.Invalid, "Nodi.NotLookedUp", $"Nodes cannot be looked up by {property}.", Property: property.Name);
    public static Problem WrongTarget(Uuid? id, Property property, Uuid target, NodeType type) => new(Why.Invalid, "Nodi.WrongTarget", $"{property} cannot refer to {target}, a {type}.", id, property.Name);
    public static Problem WrongParent(Uuid id, NodeType type, NodeType parent) => new(Why.Invalid, "Nodi.WrongParent", $"A {type} cannot be under a {parent}.", id);
    public static Problem TooDeep(Uuid id) => new(Why.Invalid, "Nodi.TooDeep", $"{id} would be more than {Bounds.Depth} levels below the root.", id);
    public static Problem IsEssential(Uuid id, Property property) => new(Why.Invalid, "Nodi.Essential", $"{id} cannot exist without the node that {property} refers to.", id, property.Name);
    public static Problem WouldNotExist(Uuid id) => new(Why.Invalid, "Nodi.WouldNotExist", $"{id} would not exist.", id);
    public static Problem WrongPlace(Property property) => new(Why.Invalid, "Nodi.WrongPlace", $"{property} does not hold files.", Property: property.Name);
    public static Problem NoFiles() => new(Why.Invalid, "Nodi.NoFiles", "The server does not hold files.");
    public static Problem NoLog() => new(Why.Invalid, "Nodi.NoLog", "The server has no audit log.");
    public static Problem IsRoot() => new(Why.Invalid, "Nodi.IsRoot", "The root cannot be deleted.", Core.RootId);
    public static Problem Broken(Uuid id, Rule rule) => new(Why.Invalid, rule.Name, $"No longer true: {id} {rule.Text}.", id);
    public static Problem Broken(Uuid? id, Property property, Limit limit) => new(Why.Invalid, limit.Name, limit.Text, id, property.Name);

    // ---- conflicts ----

    public static Problem HasChanged() => new(Why.Conflict, "Nodi.HasChanged", "What this was based on has changed.");
    public static Problem NotAsSeen(Uuid id, Property property) => new(Why.Conflict, "Nodi.NotAsSeen", $"{property} of {id} does not hold what you saw.", id, property.Name);
    public static Problem NotInList(Uuid id, Property list, Uuid other) => new(Why.Conflict, "Nodi.NotInList", $"{list} of {id} no longer contains {other}.", id, list.Name);
    public static Problem IsTaken(Uuid id) => new(Why.Conflict, "Nodi.IsTaken", $"The id {id} is already taken.", id);
    public static Problem InTheWay() => new(Why.Conflict, "Nodi.InTheWay", "Data that you cannot see are in the way.");

    // ---- what is not possible now ----

    public static Problem TooManyUploads() => new(Why.NotNow, "Nodi.TooManyUploads", "You have too many uploads, or too many files that nothing uses yet.");

    public static Problem NotNow(Uuid id, NodeAction action, Condition condition)
        => new(Why.NotNow, "Nodi.NotNow", $"{action} requires {condition.Property} to be {string.Join(" or ", condition.Values)}.", id, condition.Property.Name);
}
