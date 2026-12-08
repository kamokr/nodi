namespace Strom;

public enum Why
{
    /// <summary>A node is not there for whoever asks.</summary>
    NotFound,

    /// <summary>They see the node, but do not hold the permission, or would change what can do more than they can.</summary>
    Forbidden,

    /// <summary>It does not fit the declarations, or makes a rule worse.</summary>
    Invalid,

    /// <summary>What it was based on has changed, an id is taken, or data they cannot see are in the way.</summary>
    Conflict,

    /// <summary>Not in this state, or not possible at the moment.</summary>
    NotNow,
}

/// <summary>One thing that is refused, or would be.</summary>
/// <param name="Name">For translation. If a rule is broken, its name.</param>
/// <param name="Text">In English.</param>
public sealed record Problem(Why Why, string Name, string Text, Uuid? Node = null, string? Property = null);

/// <summary>Thrown for what is refused. Nothing of it has happened.</summary>
public sealed class Refused : Exception
{
    /// <param name="name">For translation. It starts with the name of the module and a dot.</param>
    /// <param name="text">In English.</param>
    public Refused(Why why, string name, string text, Uuid? node = null, Property? property = null) : this(new Problem(why, name, text, node, property?.Name)) { }

    /// <param name="problems">At least one.</param>
    /// <param name="retryAfter">Where attempts to sign in are refused for a while.</param>
    public Refused(IReadOnlyList<Problem> problems, TimeSpan? retryAfter = null) : base(string.Join(' ', problems.Select(p => p.Text)))
    {
        ArgumentOutOfRangeException.ThrowIfZero(problems.Count, nameof(problems));
        (Problems, RetryAfter) = (problems, retryAfter);
    }

    internal Refused(params IReadOnlyList<Problem> problems) : this(problems, null) { }

    internal Refused(Problem problem, TimeSpan retryAfter) : this([problem], retryAfter) { }

    /// <summary>All that is wrong, as far as the caller may know it. At least one.</summary>
    public IReadOnlyList<Problem> Problems { get; }

    public Why Why => Problems[0].Why;
    public string Name => Problems[0].Name;

    /// <summary>When to try again, where attempts to sign in are refused for a while. Null: trying again changes nothing by itself.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>Thrown to whoever called a handler that failed. What was wrong is only logged.</summary>
public sealed class Failed(string what) : Exception($"Something went wrong in {what}.");

/// <summary>What the core refuses. What a user does not see, and what there never was, are refused with the same words.</summary>
internal static class Refusals
{
    public static Problem NotFound(Uuid id, Property? property = null) => new(Why.NotFound, "Strom.NotFound", $"There is no node {id}.", id, property?.Name);

    // ---- what an account may not do ----

    public static Problem Disabled() => new(Why.Forbidden, "Strom.Disabled", "The account is disabled or deleted.");
    public static Problem MayNot(Uuid id, string what, Permission needed, Property? property = null) => new(Why.Forbidden, "Strom.Forbidden", $"{what} needs {needed} on {id}.", id, property?.Name);
    public static Problem DoesMore(Uuid id) => new(Why.Forbidden, "Strom.DoesMore", $"{id} can do more than you.", id);

    // ---- what does not fit the declarations ----

    public static Problem NoType(string type) => new(Why.Invalid, "Strom.NoType", $"There is no type {type}.");
    public static Problem NotRandom(Uuid id) => new(Why.Invalid, "Strom.NotRandom", $"{id} is no random id.", id);
    public static Problem NoProperty(Uuid? id, string of, string property) => new(Why.Invalid, "Strom.NoProperty", $"{of} has no {property}.", id, property);
    public static Problem NoAction(Uuid id, NodeType type, NodeAction action) => NoAction(id, type, action.Name);
    public static Problem NoAction(Uuid id, NodeType type, string action) => new(Why.Invalid, "Strom.NoAction", $"{type} has no {action}.", id);
    public static Problem NoSignal(Uuid id, NodeType type, Signal signal) => new(Why.Invalid, "Strom.NoSignal", $"{type} has no {signal}.", id);
    public static Problem NoValue(Property property) => new(Why.Invalid, "Strom.NoValue", $"That is no value for {property}.", Property: property.Name);
    public static Problem WouldChange(Property property) => new(Why.Invalid, "Strom.NoValue", $"The value for {property} would change when read back, as text with half of a surrogate pair does.", Property: property.Name);
    public static Problem TooLong(Property property) => new(Why.Invalid, "Strom.TooLong", $"The value for {property} takes more than {Bounds.ValueBytes / 1024} KiB.", Property: property.Name);
    public static Problem NoKey(Property property) => new(Why.Invalid, "Strom.NoKey", $"A key in {property} has 1 to {Bounds.KeyLength} characters, and no half of a surrogate pair alone.", Property: property.Name);
    public static Problem NotLookedUp(Property property) => new(Why.Invalid, "Strom.NotLookedUp", $"Nodes cannot be looked up by {property}.", Property: property.Name);
    public static Problem WrongTarget(Uuid? id, Property property, Uuid target, NodeType type) => new(Why.Invalid, "Strom.WrongTarget", $"{property} cannot name {target}, a {type}.", id, property.Name);
    public static Problem WrongParent(Uuid id, NodeType type, NodeType parent) => new(Why.Invalid, "Strom.WrongParent", $"A {type} cannot be under a {parent}.", id);
    public static Problem TooDeep(Uuid id) => new(Why.Invalid, "Strom.TooDeep", $"{id} would be more than {Bounds.Depth} levels below the root.", id);
    public static Problem IsEssential(Uuid id, Property property) => new(Why.Invalid, "Strom.Essential", $"{id} is nothing without the node that {property} names.", id, property.Name);
    public static Problem WouldNotExist(Uuid id) => new(Why.Invalid, "Strom.WouldNotExist", $"{id} would not exist.", id);
    public static Problem IsRoot() => new(Why.Invalid, "Strom.IsRoot", "The root cannot be deleted.", Core.RootId);
    public static Problem Broken(Uuid id, Rule rule) => new(Why.Invalid, rule.Name, $"Not so any more: {id} {rule.Text}.", id);
    public static Problem Broken(Uuid? id, Property property, Limit limit) => new(Why.Invalid, limit.Name, limit.Text, id, property.Name);

    // ---- conflicts ----

    public static Problem HasChanged() => new(Why.Conflict, "Strom.HasChanged", "What this was based on has changed.");
    public static Problem NotAsSeen(Uuid id, Property property) => new(Why.Conflict, "Strom.NotAsSeen", $"{property} of {id} is not what you saw.", id, property.Name);
    public static Problem NotInList(Uuid id, Property list, Uuid other) => new(Why.Conflict, "Strom.NotInList", $"{list} of {id} does not name {other} any more.", id, list.Name);
    public static Problem IsTaken(Uuid id) => new(Why.Conflict, "Strom.IsTaken", $"The id {id} is taken.", id);
    public static Problem InTheWay() => new(Why.Conflict, "Strom.InTheWay", "Data that you cannot see are in the way.");

    public static Problem NotNow(Uuid id, NodeAction action, Condition condition)
        => new(Why.NotNow, "Strom.NotNow", $"{action} needs {condition.Property} to be {string.Join(" or ", condition.Values)}.", id, condition.Property.Name);
}
