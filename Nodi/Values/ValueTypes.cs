using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;

namespace Nodi;

/// <summary>
/// The types of values (W7): strings, numbers, dates and the like, and records and immutable arrays made of these. Such a value
/// never changes, so a world can hold it.
/// </summary>
internal static class ValueTypes
{
    /// <summary>The types that are not composed of others, except for enums, and the names that a description gives them (T4).</summary>
    private static readonly Dictionary<Type, string> Single = new()
    {
        [typeof(string)] = "string", [typeof(bool)] = "bool", [typeof(Uuid)] = "uuid", [typeof(Secret)] = "secret", [typeof(FileRef)] = "file",
        [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte", [typeof(short)] = "short", [typeof(ushort)] = "ushort",
        [typeof(int)] = "int", [typeof(uint)] = "uint", [typeof(long)] = "long", [typeof(ulong)] = "ulong",
        [typeof(float)] = "float", [typeof(double)] = "double", [typeof(decimal)] = "decimal",
        [typeof(DateOnly)] = "date_only", [typeof(TimeOnly)] = "time_only", [typeof(DateTimeOffset)] = "date_time_offset", [typeof(TimeSpan)] = "time_span",
    };

    public static bool IsValue(Type type) => IsNeverInside(type) || IsPlain(type, []);

    /// <summary>Numbers, dates, times and durations.</summary>
    public static bool IsOrdered(Type type) => Single.ContainsKey(type) && type != typeof(string) && type != typeof(bool) && type != typeof(Uuid) && !IsNeverInside(type);

    public static bool HasLength(Type type) => type == typeof(string) || type == typeof(Secret) || IsArray(type);

    /// <summary>Whether nodes can be looked up by it: it is a single value, and neither a secret nor the name of a file.</summary>
    public static bool IsSimple(Type type) => (Single.ContainsKey(type) && !IsNeverInside(type)) || IsEnum(type);

    public static bool IsArray(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>);

    /// <summary>The name that a description gives a type that is not composed of others. Null: it is an enum, an array or a record.</summary>
    public static string? NameOf(Type type) => Single.GetValueOrDefault(type);

    /// <summary>The type that has this name in descriptions. Null: none.</summary>
    public static Type? Named(string name) => Single.FirstOrDefault(t => t.Value == name).Key;

    /// <summary>The members that a record has in JSON, in their order: all but those that <c>[JsonIgnore]</c> leaves out.</summary>
    public static IEnumerable<JsonPropertyInfo> MembersOf(JsonTypeInfo record) => record.Properties.Where(p => p.Get is not null);

    /// <summary>A secret or a file, which a cell holds by itself: never inside a record or an array.</summary>
    private static bool IsNeverInside(Type type) => type == typeof(Secret) || type == typeof(FileRef);

    /// <param name="asked">Records that are being examined: one may hold others of its type.</param>
    private static bool IsPlain(Type type, HashSet<Type> asked)
        => IsSimple(type)
        || (IsArray(type) && IsPlain(type.GetGenericArguments()[0], asked))   // not of Nullable<T>: an array contains no null
        || (IsRecord(type) && !IsNeverInside(type) && (!asked.Add(type) || IsPlainRecord(type, asked)));

    /// <summary>An enum whose values are serialized as one name each. With <c>[Flags]</c>, .NET serializes combined values as several names in one string.</summary>
    private static bool IsEnum(Type type) => type.IsEnum && !type.IsDefined(typeof(FlagsAttribute));

    // what the compiler generates for a record class, and for a record struct
    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$") is not null
        || (type.IsValueType && type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance) is not null);

    /// <summary>Whether .NET serializes the record as W7 specifies, with members that are values, and nothing in it can be set after construction.</summary>
    private static bool IsPlainRecord(Type type, HashSet<Type> asked)
    {
        if (InfoOf(type) is not { Kind: JsonTypeInfoKind.Object, PolymorphismOptions: null, NumberHandling: null } info)
            return false;
        var members = MembersOf(info).ToList();
        return members.All(m => m is { CustomConverter: null, ShouldSerialize: null, NumberHandling: null, Order: 0 } && IsPlain(Nullable.GetUnderlyingType(m.PropertyType) ?? m.PropertyType, asked))
            && !type.GetMembers(BindingFlags.Public | BindingFlags.Instance).Concat(members.Select(m => m.AttributeProvider).OfType<MemberInfo>()).Any(IsSettable);
    }

    /// <summary>How .NET serializes a record. Null: it cannot, for example because two members have the same JSON name.</summary>
    private static JsonTypeInfo? InfoOf(Type type)
    {
        try
        {
            return NodiJson.Options.GetTypeInfo(type);
        }
        catch (Exception)   // the attributes of a module's type may run its own code, which may throw anything
        {
            return null;
        }
    }

    private static bool IsSettable(MemberInfo member) => member switch
    {
        PropertyInfo { SetMethod: { } set } => !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)),
        FieldInfo field => !field.IsInitOnly,
        _ => false,
    };
}
