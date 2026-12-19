namespace Strom;

/// <summary>What a module declares under a name: a permission, a type, a rule, an action or a signal. The name identifies it, so two with the same name are equal, whether they come from a module or from a description.</summary>
public abstract class Descriptor
{
    private protected Descriptor(string name) => Name = name;

    public string Name { get; }

    public sealed override bool Equals(object? other) => other is Descriptor that && that.GetType() == GetType() && that.Name == Name;
    public sealed override int GetHashCode() => Name.GetHashCode();
    public static bool operator ==(Descriptor? one, Descriptor? other) => one?.Equals(other) ?? other is null;
    public static bool operator !=(Descriptor? one, Descriptor? other) => !(one == other);
    public sealed override string ToString() => Name;
}
