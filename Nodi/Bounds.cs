namespace Nodi;

/// <summary>The limits that keep every commit, every message and every walk up the tree bounded.</summary>
internal static class Bounds
{
    /// <summary>The greatest number of levels below the root.</summary>
    public const int Depth = 100;

    /// <summary>The greatest number of elements of a property, unless the property sets its own.</summary>
    public const int Count = 10_000;

    /// <summary>The greatest number of characters in a key of a map.</summary>
    public const int KeyLength = 255;

    /// <summary>The greatest size, in bytes, of a value's JSON text.</summary>
    public const int ValueBytes = 64 * 1024;

    /// <summary>The greatest size, in bytes, of a file, unless the property sets its own.</summary>
    public const long FileBytes = 16 * 1024 * 1024;
}
