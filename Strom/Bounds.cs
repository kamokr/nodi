namespace Strom;

/// <summary>What keeps every commit, every message and every walk up the tree bounded.</summary>
internal static class Bounds
{
    /// <summary>Levels below the root.</summary>
    public const int Depth = 100;

    /// <summary>Elements of a property, unless it says something else.</summary>
    public const int Count = 10_000;

    /// <summary>Characters of a key in a map.</summary>
    public const int KeyLength = 255;

    /// <summary>Bytes of a value's JSON.</summary>
    public const int ValueBytes = 64 * 1024;
}
