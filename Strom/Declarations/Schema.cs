using System.Reflection;
using System.Text.Json;

namespace Strom;

/// <summary>A module that does not fit, and why (M3).</summary>
public sealed record NotLoaded(Module Module, IReadOnlyList<string> Problems);

/// <summary>What the loaded modules declare. A server has one, and so has a client, which builds it from the server's description.</summary>
public sealed class Schema
{
    private readonly Dictionary<string, Members> _types = [];      // by the name, as the fact Strom.Type holds it
    private readonly Dictionary<string, Property> _properties = [];
    private readonly Dictionary<string, Permission> _permissions;
    private readonly Dictionary<string, NodeAction> _actions = [];
    private readonly Dictionary<string, Signal> _signals = [];
    private readonly HashSet<string> _unread;                      // the properties that no account reads on some type
    private string? _json;

    private Schema(IReadOnlyList<Module> modules, IReadOnlyList<NotLoaded> notLoaded, string? json = null)
    {
        (Modules, NotLoaded, _json) = (modules, notLoaded, json);
        foreach (var type in modules.SelectMany(m => m.Types))
        {
            var members = new Members(type, [.. modules.SelectMany(m => m.Extensions).Where(e => e.Of == type)]);
            _types.Add(members.TypeJson, members);
            foreach (var property in members.Properties)
                _properties.TryAdd(property.Name, property);
            foreach (var action in members.Actions)
                _actions.TryAdd(action.Name, action);
            foreach (var signal in members.Signals)
                _signals.TryAdd(signal.Name, signal);
        }
        _permissions = modules.SelectMany(m => m.Permissions).Append(Permission.Self).ToDictionary(p => p.Name);
        References = [.. _properties.Values.Where(p => p is IReference).Select(p => p.Name)];
        _unread = [.. Types.SelectMany(t => t.Properties).Where(p => p.Read == Permission.Nobody).Select(p => p.Name)];
        Essentials = [.. Types.SelectMany(t => t.Essentials).Select(e => e.Name).Distinct()];
        FindMeanings();
    }

    /// <summary>Strom's own, and those that fit.</summary>
    public IReadOnlyList<Module> Modules { get; }

    /// <summary>The modules that do not fit, and why (M3).</summary>
    public IReadOnlyList<NotLoaded> NotLoaded { get; }

    /// <summary>Takes the modules that fit. A module that does not fit is left out, and so is every module that uses what it declares (M3).</summary>
    public static Schema Of(params IEnumerable<Module> modules) => Of(modules, _ => true);

    internal static Schema Of(IEnumerable<Module> modules, Func<NodeAction, bool> isHandled)
    {
        List<Module> fit = [Core.Module, .. modules];
        List<NotLoaded> notLoaded = [];
        while (ModuleCheck.FirstThatDoesNotFit(fit, isHandled) is var (at, problems))
        {
            notLoaded.Add(new NotLoaded(fit[at], problems));
            fit.RemoveAt(at);
        }
        return new Schema(fit, notLoaded);
    }

    /// <summary>The description of what the loaded modules declare, from which clients without these declarations learn it (T1). It holds no initial values and no functions.</summary>
    public string ToJson() => _json ??= Description.Of(this);

    /// <summary>The schema that a description describes, for reading a copy (T2). Its types include what extensions add to them. It has no initial values and no functions of rules, and does not say which actions act as the server or are not recorded.</summary>
    /// <param name="description">What <see cref="ToJson"/> returned on the server.</param>
    /// <exception cref="ArgumentException">It is not a description.</exception>
    public static Schema FromJson(string description)
    {
        try
        {
            return new(Described.Read(description), [], description);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or TargetInvocationException)
        {
            throw new ArgumentException("This is not the description of a server's modules.", nameof(description), e);
        }
    }

    // ---- by name: clients send and receive names as text ----

    /// <summary>The type with this name. Null: no loaded module declares it.</summary>
    public NodeType? FindType(string name) => FindMembers(name)?.Type;

    /// <summary>The property as one of the types has it: its shape and its type of value are the same everywhere (W2).</summary>
    public Property? FindProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>The action with this name. Null: no loaded module declares it.</summary>
    public NodeAction? FindAction(string name) => _actions.GetValueOrDefault(name);
    /// <summary>The signal with this name. Null: no loaded module declares it.</summary>
    public Signal? FindSignal(string name) => _signals.GetValueOrDefault(name);
    /// <summary>The permission with this name. Null: no loaded module declares it.</summary>
    public Permission? FindPermission(string name) => _permissions.GetValueOrDefault(name);

    // ---- for the kernel ----

    /// <summary>What entries of the audit log hold of a property's values (Audit's E8).</summary>
    internal LoggedAs InLog(string property)
        => EveryNode.Names.Contains(property) ? LoggedAs.Value
            : FindProperty(property) is not { } declared || IsUnread(property) ? LoggedAs.Nothing
            : declared is Valued<Secret> ? LoggedAs.WhetherSet
            : LoggedAs.Value;

    /// <summary>Whether no account reads the property on some type.</summary>
    internal bool IsUnread(string property) => _unread.Contains(property);

    internal IReadOnlyCollection<Members> Types => _types.Values;

    /// <summary>The names of the properties that refer to nodes.</summary>
    internal IReadOnlyList<string> References { get; }

    /// <summary>Those that are essential to a type.</summary>
    internal IReadOnlyList<string> Essentials { get; }

    internal Members? Find(NodeFacts? node) => node?.TypeJson is { } type ? _types.GetValueOrDefault(type) : null;
    internal Members? Find(NodeType type) => FindMembers(type.Name);
    internal Members? FindMembers(string type) => _types.GetValueOrDefault($"\"{type}\"");

    /// <summary>V2 and V5: what each permission does on which types.</summary>
    private void FindMeanings()
    {
        foreach (var type in Types)
            type.Meaning.UnionWith(type.Uses().Append(Core.Audit).Select(p => p.Name));

        // what is needed on a node to refer to it
        var references = Types.SelectMany(t => t.Properties).Select(p => (Reference: p as IReference, Otherwise: (Permission?)null))
            .Concat(Types.SelectMany(t => t.Actions).SelectMany(a => a.Arguments.Select(p => (p as IReference, (Permission?)a.Permission))));
        foreach (var (reference, otherwise) in references)
        {
            if (reference is null || (reference.Needs ?? otherwise) is not { } needed || needed == Permission.Anyone || needed == Permission.Nobody)
                continue;
            foreach (var type in Types.Where(t => reference.Allows(t.Type)))
                type.Meaning.Add(needed.Name);
        }

        foreach (var type in Types)
            type.Here = [.. type.Meaning.Concat(Types.Where(t => t.MayBeUnder(type.Type)).Select(t => t.Type.Manage.Name)).Distinct().Order(StringComparer.Ordinal).Select(FindPermission).OfType<Permission>()];

        // a permission that does something on a node is also of use on every node that it may be under
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (type, above) in Types.SelectMany(t => t.Type.Under().Select(Find).OfType<Members>(), (t, above) => (t, above)))
            {
                var count = above.Meaning.Count;
                above.Meaning.UnionWith(type.Meaning);
                grew |= above.Meaning.Count > count;
            }
        }
    }
}

/// <summary>What entries of the audit log hold of a property's values: them, that one was set, or not even that.</summary>
internal enum LoggedAs { Value, WhetherSet, Nothing }
