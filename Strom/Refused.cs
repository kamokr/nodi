namespace Strom;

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
    public static Problem NotFound(Uuid id, Property? property = null) => new(Why.NotFound, "Strom.NotFound", $"There is no node {id}.", id, property?.Name);

    // ---- what an account may not do ----

    public static Problem Disabled() => new(Why.Forbidden, "Strom.Disabled", "The account is disabled or deleted.");
    public static Problem MayNot(Uuid id, string what, Permission needed, Property? property = null) => new(Why.Forbidden, "Strom.Forbidden", $"{what} requires {needed} on {id}.", id, property?.Name);
    public static Problem MayNotReadLog() => new(Why.Forbidden, "Strom.Forbidden", $"Reading the audit log requires {Core.Audit}.");
    public static Problem DoesMore(Uuid id) => new(Why.Forbidden, "Strom.DoesMore", $"{id} can do more than you can.", id);

    // ---- what does not fit the declarations ----

    public static Problem NoType(string type) => new(Why.Invalid, "Strom.NoType", $"There is no type {type}.");
    public static Problem NotRandom(Uuid id) => new(Why.Invalid, "Strom.NotRandom", $"{id} is not a random id.", id);
    public static Problem NoProperty(Uuid? id, string of, string property) => new(Why.Invalid, "Strom.NoProperty", $"{of} has no {property}.", id, property);
    public static Problem NoAction(Uuid id, NodeType type, NodeAction action) => NoAction(id, type, action.Name);
    public static Problem NoAction(Uuid id, NodeType type, string action) => new(Why.Invalid, "Strom.NoAction", $"{type} has no {action}.", id);
    public static Problem NoSignal(Uuid id, NodeType type, Signal signal) => new(Why.Invalid, "Strom.NoSignal", $"{type} has no {signal}.", id);
    public static Problem NoValue(Property property) => new(Why.Invalid, "Strom.NoValue", $"This is not a valid value for {property}.", Property: property.Name);
    public static Problem WouldChange(Property property) => new(Why.Invalid, "Strom.NoValue", $"The value for {property} would not read back unchanged, as text with an unpaired surrogate would not.", Property: property.Name);
    public static Problem TooLong(Property property) => new(Why.Invalid, "Strom.TooLong", $"The value for {property} is larger than {Bounds.ValueBytes / 1024} KiB.", Property: property.Name);
    public static Problem NoKey(Property property) => new(Why.Invalid, "Strom.NoKey", $"A key in {property} has 1 to {Bounds.KeyLength} characters and contains no unpaired surrogate.", Property: property.Name);
    public static Problem NotLookedUp(Property property) => new(Why.Invalid, "Strom.NotLookedUp", $"Nodes cannot be looked up by {property}.", Property: property.Name);
    public static Problem WrongTarget(Uuid? id, Property property, Uuid target, NodeType type) => new(Why.Invalid, "Strom.WrongTarget", $"{property} cannot refer to {target}, a {type}.", id, property.Name);
    public static Problem WrongParent(Uuid id, NodeType type, NodeType parent) => new(Why.Invalid, "Strom.WrongParent", $"A {type} cannot be under a {parent}.", id);
    public static Problem TooDeep(Uuid id) => new(Why.Invalid, "Strom.TooDeep", $"{id} would be more than {Bounds.Depth} levels below the root.", id);
    public static Problem IsEssential(Uuid id, Property property) => new(Why.Invalid, "Strom.Essential", $"{id} cannot exist without the node that {property} refers to.", id, property.Name);
    public static Problem WouldNotExist(Uuid id) => new(Why.Invalid, "Strom.WouldNotExist", $"{id} would not exist.", id);
    public static Problem NoLog() => new(Why.Invalid, "Strom.NoLog", "The server has no audit log.");
    public static Problem IsRoot() => new(Why.Invalid, "Strom.IsRoot", "The root cannot be deleted.", Core.RootId);
    public static Problem Broken(Uuid id, Rule rule) => new(Why.Invalid, rule.Name, $"No longer true: {id} {rule.Text}.", id);
    public static Problem Broken(Uuid? id, Property property, Limit limit) => new(Why.Invalid, limit.Name, limit.Text, id, property.Name);

    // ---- conflicts ----

    public static Problem HasChanged() => new(Why.Conflict, "Strom.HasChanged", "What this was based on has changed.");
    public static Problem NotAsSeen(Uuid id, Property property) => new(Why.Conflict, "Strom.NotAsSeen", $"{property} of {id} does not hold what you saw.", id, property.Name);
    public static Problem NotInList(Uuid id, Property list, Uuid other) => new(Why.Conflict, "Strom.NotInList", $"{list} of {id} no longer contains {other}.", id, list.Name);
    public static Problem IsTaken(Uuid id) => new(Why.Conflict, "Strom.IsTaken", $"The id {id} is already taken.", id);
    public static Problem InTheWay() => new(Why.Conflict, "Strom.InTheWay", "Data that you cannot see are in the way.");

    public static Problem NotNow(Uuid id, NodeAction action, Condition condition)
        => new(Why.NotNow, "Strom.NotNow", $"{action} requires {condition.Property} to be {string.Join(" or ", condition.Values)}.", id, condition.Property.Name);
}
