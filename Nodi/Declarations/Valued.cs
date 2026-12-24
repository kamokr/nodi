using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nodi;

/// <summary>A property whose cells hold values of a type: <see cref="Property{T}"/>, <see cref="Map{T}"/> or <see cref="Refs{T}"/>.</summary>
public abstract record Valued<T> : Property
{
    private bool _hasMin, _hasMax;

    private protected Valued(string name) : base(name) { }

    /// <summary>The least number, date, time or duration.</summary>
    public T? Min { get; init { field = value; _hasMin = true; } }

    /// <summary>The greatest number, date, time or duration.</summary>
    public T? Max { get; init { field = value; _hasMax = true; } }

    /// <summary>The length of a string, secret or array.</summary>
    public int? MaxLength { get; init; }

    /// <summary>A regular expression that fits the whole string. It has no lookarounds and no backreferences.</summary>
    public string? Pattern { get; init; }

    /// <summary>The only values.</summary>
    public IReadOnlyList<T>? Choices { get; init; }

    /// <summary>The largest size of a file, in bytes. By default 16 MiB.</summary>
    public long? MaxSize { get => field ?? (HoldsFiles ? Bounds.FileBytes : null); init; }

    /// <summary>The media types that a file can have: each is one, such as <c>image/png</c>, or stands for all that start alike, such as <c>image/*</c>. Null: any.</summary>
    public IReadOnlyList<string>? Accept { get; init; }

    /// <summary>Whether each download of a file from the property is recorded in the audit log (Files' B9).</summary>
    public bool AuditDownloads { get; init; }

    /// <summary>The values in what holds it.</summary>
    private protected abstract IEnumerable<T> ValuesOf(Holder holder);

    private protected override IEnumerable<Limit> DeclareLimits()
    {
        foreach (var limit in base.DeclareLimits())
            yield return limit;
        if (_hasMin)
            yield return Each("Nodi.Min", Min!, $"{Name} is at least {Json(Min!)}.", v => Comparer<T>.Default.Compare(v, Min!) >= 0);
        if (_hasMax)
            yield return Each("Nodi.Max", Max!, $"{Name} is at most {Json(Max!)}.", v => Comparer<T>.Default.Compare(v, Max!) <= 0);
        if (MaxLength is { } length)
            yield return Each("Nodi.MaxLength", length, $"{Name} is at most {length} long.", v => LengthOf(v) <= length);
        if (Pattern is { } pattern)
        {
            var regex = RegexOf(pattern);
            yield return Each("Nodi.Pattern", pattern, $"{Name} matches {pattern}.", v => v is string text && regex.IsMatch(text));
        }
        if (Choices is { } choices)
        {
            var all = choices.Select(Json).ToHashSet();
            yield return Each("Nodi.Choices", choices, $"{Name} is one of {string.Join(", ", choices.Select(Json))}.", v => all.Contains(Json(v)));
        }
        if (MaxSize is { } size)
            yield return Each("Nodi.MaxSize", size, $"{Name} has at most {size} bytes.", v => v is FileRef file && file.Size <= size);
        if (Accept is { } accepted)
            yield return Each("Nodi.Accept", accepted, $"{Name} is of the type {string.Join(" or ", accepted)}.", v => v is FileRef file && accepted.Any(file.IsOf));

        Limit Each(string name, object setting, string text, Func<T, bool> holds) => new(name, setting, text, h => ValuesOf(h).Count(v => !holds(v)));
    }

    internal override IEnumerable<string> Problems()
    {
        if (!ValueTypes.IsValue(typeof(T)))
            yield return $"{typeof(T).Name} is not a type of value";
        if ((_hasMin || _hasMax) && !ValueTypes.IsOrdered(typeof(T)))
            yield return $"Min and Max are for numbers, dates, times and durations, not for {typeof(T).Name}";
        if (MaxLength is not null && !ValueTypes.HasLength(typeof(T)))
            yield return $"MaxLength is for strings, secrets and arrays, not for {typeof(T).Name}";
        if (Pattern is not null && typeof(T) != typeof(string))
            yield return $"Pattern is for strings, not for {typeof(T).Name}";
        else if (Pattern is { } pattern && !IsRegex(pattern))
            yield return $"{pattern} is not a valid pattern";
        if (Choices is not null && typeof(T) == typeof(Secret))
            yield return "Choices are not for secrets, because clients receive them";
        if (!HoldsFiles && (MaxSize is not null || Accept is not null || AuditDownloads))
            yield return $"MaxSize, Accept and AuditDownloads are for files, not for {typeof(T).Name}";
        foreach (var types in (Accept ?? []).Where(t => !FileRef.IsAccepted(t)))
            yield return $"Accept lists {types}, which is neither a media type such as image/png nor of the form image/*";
        if (HoldsFiles && Memory)
            yield return "files are named by what is stored, and Memory is not";
        if (HoldsFiles && Choices is not null)
            yield return "Choices are not for files, whose ids the server generates";
        foreach (var (setting, values) in new (string, IEnumerable<T>)[] { ("Min", _hasMin ? [Min!] : []), ("Max", _hasMax ? [Max!] : []), ("Choices", Choices ?? []) })
        {
            if (!values.All(CanHold))
                yield return $"{setting} cannot be serialized as a value";
        }
    }

    private bool CanHold(T value)
    {
        try
        {
            return Hold(value) is not null;
        }
        catch (Refused)
        {
            return false;
        }
    }

    /// <summary>A value as a cell holds it, or <see cref="Why.Invalid"/> (W10).</summary>
    internal Held Hold(T value)
    {
        string json;
        try
        {
            json = value is null or Secret { IsWithheld: true } ? throw new JsonException() : Json(value);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            throw new Refused(Refusals.NoValue(this));
        }
        if (json.Length > Bounds.ValueBytes || Encoding.UTF8.GetByteCount(json) > Bounds.ValueBytes)
            throw new Refused(Refusals.TooLong(this));
        return ReadBack(json) ?? throw new Refused(Refusals.WouldChange(this));
    }

    /// <summary>W9: JSON from outside the server, deserialized strictly as the declared type and serialized again, or <see cref="Why.Invalid"/>.</summary>
    internal override Held ReadStrictly(string json) => NodiJson.TryRead<T>(json, NodiJson.Strict, out var value) ? Hold(value) : throw new Refused(Refusals.NoValue(this));

    internal override Held? SeenStrictly(string json) => NodiJson.TryRead<T>(json, NodiJson.Strict, out var value) ? Seen(value) : throw new Refused(Refusals.NoValue(this));

    /// <summary>What a person saw, to compare with what a cell holds: for a secret, only that there is one. Null: nothing.</summary>
    internal Held? Seen(T? seen) => seen switch { null => null, Secret { IsWithheld: true } => Held.Withheld, _ => Hold(seen) };

    /// <summary>W8: a stored value, as the JSON serialized from what it deserializes to now. JSON that the type cannot deserialize stays as it is.</summary>
    internal override Held AsWrittenNow(Held held)
    {
        if (held.Json is not { } json || !held.TryRead<T>(out var value))
            return held;
        try
        {
            var now = Json(value);
            return now == json ? held : ReadBack(now) ?? held;
        }
        catch (Exception)   // what was deserialized can be serialized, but the type's own code may throw anything
        {
            return held;
        }
    }

    /// <summary>W10: the value that JSON serialized by Nodi deserializes to, if it serializes to the same JSON again; otherwise null.
    /// For example, .NET serializes an unpaired surrogate as U+FFFD, so that the string reads back as a different one.</summary>
    private Held? ReadBack(string json)
    {
        if (!NodiJson.TryRead<T>(json, NodiJson.Options, out var value))
            return null;
        try
        {
            return Json(value) == json ? new Held(json, value!) { IsSecret = value is Secret, IsFile = value is FileRef } : null;
        }
        catch (Exception)   // the type's own code may throw anything
        {
            return null;
        }
    }

    internal override Type? ValueType => typeof(T);
    internal override bool CanHold(Held held) => held.TryRead<T>(out _);

    internal override Held HeldOf(string? json) => json is null ? Held.Nothing : new Held(json) { IsSecret = typeof(T) == typeof(Secret), IsFile = HoldsFiles };

    private protected static string Json(T value) => JsonSerializer.Serialize(value, NodiJson.Options);

    private static int LengthOf(T value) => value switch
    {
        string text => text.Length,
        Secret secret => secret.Value.Length,
        ICollection array => array.Count,
        _ => 0,
    };

    private static Regex RegexOf(string pattern) => new($@"\A(?:{pattern})\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static bool IsRegex(string pattern)
    {
        try
        {
            _ = RegexOf(pattern);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>One value.</summary>
public sealed record Property<T> : Valued<T>
{
    private Func<Node, T?>? _initial;

    /// <param name="name">It starts with the module's name and a dot.</param>
    public Property(string name) : base(name) { }

    /// <summary>What it holds if nothing was ever written. Of this and <see cref="InitialFrom"/>, the one set last applies.</summary>
    public T? Initial { get; init { field = value; _initial = _ => value; } }

    /// <summary>The same, computed from the node. If it throws, there is none.</summary>
    public Func<Node, T?>? InitialFrom { get; init { field = value; _initial = value; } }

    /// <summary>That a node holds one of these values, for <see cref="NodeAction.When"/>.</summary>
    public Condition Is(params T[] values) => new(this, [.. values.Select(Json)]);

    internal override IEnumerable<string> Problems()
        => HoldsFiles && Initial is not null ? base.Problems().Append("Initial is not for files, whose ids the server generates") : base.Problems();

    internal override bool HasElements => false;
    internal override bool HasInitial => _initial is not null;
    internal override bool IsLookedUpByValue => ValueTypes.IsSimple(typeof(T));
    internal override Held? InitialOf(Node node) => _initial is { } initial && initial(node) is { } value ? Hold(value) : null;
    internal override Key KeyOf(string? key) => default;
    private protected override IEnumerable<T> ValuesOf(Holder holder) => holder.TryGet(this, out var value) ? [value] : [];

    /// <summary>Also a string or secret without characters, or an array without elements: one JSON text each (W8). A withheld secret is not empty.</summary>
    private protected override bool IsEmptyIn(Holder holder)
        => holder.HeldIn(this) is not { } held || (ValueTypes.HasLength(typeof(T)) && held.Json is "\"\"" or "[]");
}

/// <summary>Values by key, a string of 1 to 255 characters. Each is a fact of its own.</summary>
public sealed record Map<T> : Valued<T>
{
    /// <param name="name">It starts with the module's name and a dot.</param>
    public Map(string name) : base(name) { }

    /// <summary>The largest number of elements that it holds.</summary>
    public int MaxCount { get; init; } = Bounds.Count;

    internal override bool HasElements => true;
    internal override Key KeyOf(string? key) => key ?? "";
    private protected override IEnumerable<T> ValuesOf(Holder holder) => holder.Get(this).Values;
    private protected override IEnumerable<Limit> DeclareLimits() => [.. base.DeclareLimits(), Limit.OfCount(this, MaxCount)];
}
