namespace Strom;

/// <summary>What an account may do on a node and on everything under it, if one of its roles grants it there.</summary>
public sealed class Permission
{
    /// <summary>Whoever sees the node holds it.</summary>
    public static readonly Permission Anyone = new("Strom.Anyone");

    /// <summary>Only the server holds it.</summary>
    public static readonly Permission Nobody = new("Strom.Nobody");

    /// <summary>Every account holds it, on itself and on everything under it.</summary>
    public static readonly Permission Self = new("Strom.Self");

    /// <summary>What a role lists to grant every permission, including those of modules loaded later.</summary>
    public const string All = "*";

    /// <param name="implies">Permissions of the same module, which are granted with it.</param>
    public Permission(string name, params Permission[] implies)
    {
        Name = name;
        Implies = [.. implies];
        Closure = implies.SelectMany(p => p.Closure).Append(name).ToHashSet();
    }

    public string Name { get; }
    public string DisplayName { get => field ?? Names.Display(Name); init; }
    public IReadOnlyList<Permission> Implies { get; }

    /// <summary>The names of every permission granted with it, including its own.</summary>
    internal IReadOnlySet<string> Closure { get; }

    public override string ToString() => Name;
}
