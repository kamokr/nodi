using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Nodi;

/// <summary>What a cell holds.</summary>
internal sealed class Held
{
    /// <summary>A write of nothing, which is not the same as never written (F3).</summary>
    public static readonly Held Nothing = new((string?)null);

    public static readonly Held True = new("true");

    /// <summary>What an account is shown of a secret.</summary>
    public static readonly Held Withheld = new("true") { IsSecret = true };

    private object? _read;   // the value as the type last asked for, or a marker that this type cannot hold it

    public Held(string? json) => Json = json;
    public Held(Uuid target) => Target = target;

    /// <summary>A value that has been read already.</summary>
    public Held(string json, object read) : this(json) => _read = read;

    /// <summary>The value. Null for a reference, and for nothing.</summary>
    public string? Json { get; }

    /// <summary>The node that a <see cref="Ref"/> refers to.</summary>
    public Uuid Target { get; }

    public bool IsSecret { get; init; }

    /// <summary>Whether it is what a property that holds files holds.</summary>
    public bool IsFile { get; init; }

    /// <summary>The file that it names. Null: none.</summary>
    public FileRef? File => IsFile && TryRead<FileRef>(out var file) ? file : null;

    public bool IsNothing => Json is null && Target.IsEmpty;

    /// <summary>Whether they give a reader the same answer: nothing and never written do.</summary>
    public static bool AreSame(Held? one, Held? other)
        => ReferenceEquals(one, other) || (one?.Json == other?.Json && (one?.Target ?? default) == (other?.Target ?? default));

    /// <summary>The value. If the type cannot hold it, there is none.</summary>
    public bool TryRead<T>([MaybeNullWhen(false)] out T value)
    {
        var read = _read;
        if (read is not T && (read as Unreadable)?.As != typeof(T))
            _read = read = Parse(typeof(T)) ?? new Unreadable(typeof(T));
        value = read is T known ? known : default;
        return read is T;
    }

    /// <summary>The value as it is stored and sent.</summary>
    public string? ToJson() => Json ?? (Target.IsEmpty ? null : $"\"{Target}\"");

    private object? Parse(Type type)
    {
        try
        {
            return Json is null ? null : JsonSerializer.Deserialize(Json, type, NodiJson.Options);
        }
        catch (Exception)   // the constructor of a record may throw anything
        {
            return null;
        }
    }

    private sealed record Unreadable(Type As);
}
