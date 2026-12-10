using System.Collections.Immutable;
using System.Reflection;

namespace Strom;

/// <summary>
/// The types of values: strings, numbers, dates and the like, and records and immutable arrays made of these. Such a value
/// never changes, so a world can hold it.
/// </summary>
internal static class ValueTypes
{
    private static readonly HashSet<Type> Ordered =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal), typeof(DateOnly), typeof(TimeOnly), typeof(DateTimeOffset), typeof(TimeSpan),
    ];

    public static bool IsValue(Type type) => type == typeof(Secret) || IsPlain(type, []);

    public static bool IsOrdered(Type type) => Ordered.Contains(type);

    public static bool HasLength(Type type) => type == typeof(string) || type == typeof(Secret) || IsArray(type);

    /// <summary>Whether nodes can be looked up by it: it is a single value, and not a secret.</summary>
    public static bool IsSimple(Type type) => Ordered.Contains(type) || type.IsEnum || type == typeof(string) || type == typeof(bool) || type == typeof(Uuid);

    private static bool IsArray(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>);

    /// <param name="asked">Records that are being examined: one may hold others of its type.</param>
    private static bool IsPlain(Type type, HashSet<Type> asked)
        => IsSimple(type)
        || (IsArray(type) && IsPart(type.GetGenericArguments()[0], asked))
        || (IsRecord(type) && (!asked.Add(type) || type.GetProperties(BindingFlags.Public | BindingFlags.Instance).All(p => !IsSettable(p) && IsPart(p.PropertyType, asked))));

    private static bool IsPart(Type type, HashSet<Type> asked) => IsPlain(Nullable.GetUnderlyingType(type) ?? type, asked);

    // what the compiler generates for a record class, and for a record struct
    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$") is not null
        || (type.IsValueType && type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance) is not null);

    private static bool IsSettable(PropertyInfo property)
        => property.SetMethod is { } set && !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit));
}
