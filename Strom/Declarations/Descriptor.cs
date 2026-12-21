namespace Strom;

/// <summary>What a module declares under a name: a permission, a type, a rule, an action or a signal. The name identifies it, so two with the same name are equal, whether they come from a module or from a description.</summary>
public abstract class Descriptor
{
    private protected Descriptor(string name) => Name = name;

    /// <summary>The name that identifies it. It starts with the module's name and a dot.</summary>
    public string Name { get; }

    /// <summary>Whether the other is of the same kind and has the same name.</summary>
    public sealed override bool Equals(object? other) => other is Descriptor that && that.GetType() == GetType() && that.Name == Name;
    /// <inheritdoc/>
    public sealed override int GetHashCode() => Name.GetHashCode();
    /// <summary>Whether the two are of the same kind and have the same name.</summary>
    public static bool operator ==(Descriptor? one, Descriptor? other) => one?.Equals(other) ?? other is null;
    /// <summary>Whether the two differ in kind or in name.</summary>
    public static bool operator !=(Descriptor? one, Descriptor? other) => !(one == other);
    /// <summary>Its name.</summary>
    public sealed override string ToString() => Name;
}
