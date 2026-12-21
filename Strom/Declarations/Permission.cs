namespace Strom;

/// <summary>What an account may do on a node and on everything under it, if one of its roles grants it there.</summary>
public sealed class Permission : Descriptor
{
    /// <summary>Whoever sees the node holds it.</summary>
    public static readonly Permission Anyone = new("Strom.Anyone");

    /// <summary>Only the server holds it.</summary>
    public static readonly Permission Nobody = new("Strom.Nobody");

    /// <summary>Every account holds it, on itself and on everything under it, and no one else.</summary>
    public static readonly Permission Self = new("Strom.Self");

    /// <summary>What a role lists to grant every permission except <see cref="Self"/>, including those of modules loaded later.</summary>
    public const string All = "*";

    /// <summary>Whether a name is one of the permissions that Strom gives by itself, and that no role grants (V4).</summary>
    internal static bool IsReserved(string name) => name == Self.Name || name == Anyone.Name || name == Nobody.Name;

    /// <param name="implies">Permissions of the same module, which are granted with it.</param>
    public Permission(string name, params Permission[] implies) : base(name)
    {
        Implies = [.. implies];
        Closure = implies.SelectMany(p => p.Closure).Append(name).ToHashSet();
    }

    /// <summary>The name that a client shows where it has no translation. By default, it is derived from the name.</summary>
    public string DisplayName { get => field ?? Names.Display(Name); init; }
    /// <summary>The permissions of the same module that are granted with it.</summary>
    public IReadOnlyList<Permission> Implies { get; }

    /// <summary>The names of every permission granted with it, including its own.</summary>
    internal IReadOnlySet<string> Closure { get; }
}
