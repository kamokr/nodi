using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Strom.GuiConsole;

/// <summary>
/// What the user enters for one value of a value type (T4), as the JSON of the value (W7). An editor that the user has not
/// changed gives back the JSON that it was made with.
/// </summary>
internal abstract class Editor : ObservableObject
{
    /// <summary>How deep in records and arrays an editor makes a value to start from.</summary>
    private const int MostDepth = 64;

    /// <summary>The most characters that a string can have and still be entered on one line.</summary>
    public const int LongLength = 255;

    /// <summary>When anything that it holds changes, also in an editor inside it.</summary>
    public event EventHandler? Edited;

    /// <summary>The JSON of what is entered. Null: nothing. Meaningless while <see cref="Error"/> is set.</summary>
    public abstract string? Json { get; }

    /// <summary>Why what is entered is not a value of the type. Null: it is one.</summary>
    public abstract string? Error { get; }

    protected void OnEdited()
    {
        OnPropertyChanged(nameof(Json));
        OnPropertyChanged(nameof(Error));
        Edited?.Invoke(this, EventArgs.Empty);
    }

    protected T Inside<T>(T editor) where T : Editor
    {
        editor.Edited += (_, _) => OnEdited();
        return editor;
    }

    /// <summary>An editor for a value of the type.</summary>
    /// <param name="json">The value. Null: nothing, which an editor that does not allow nothing replaces with a value of the type.</param>
    /// <param name="nullable">Whether it can hold nothing.</param>
    /// <param name="records">The members of the records around the value, innermost first, for the form <c>enclosing</c>.</param>
    /// <param name="choices">The values that the property allows, as JSON texts. Null: any.</param>
    /// <param name="depth">In how many records and arrays the value is.</param>
    /// <param name="long">Whether a string can be long, so that it is entered on several lines: its property allows more than <see cref="LongLength"/> characters.</param>
    public static Editor For(JsonNode? valueType, string? json, bool nullable, IReadOnlyList<JsonArray>? records = null, IReadOnlyList<string>? choices = null, int depth = 0, bool @long = false)
    {
        records ??= [];
        if (depth > MostDepth && json is null && !nullable)
            return new TextEditor("json", null, nullable: false);   // a value type whose values never end: the user enters JSON
        if (choices is not null)
            return new ChoiceEditor(valueType, choices, json, nullable);
        switch (valueType)
        {
            case JsonValue single when single.TryGetValue(out string? name):
                return name switch
                {
                    "bool" => new BoolEditor(json, nullable),
                    "secret" => new SecretEditor(json, nullable),
                    _ => new TextEditor(name, json, nullable, @long),
                };
            case JsonObject form when form["enum"] is JsonArray members:
                return new EnumEditor(members, json, nullable);
            case JsonObject form when form["record"] is JsonArray members:
                return Maybe(() => new RecordEditor(members, records, json is null || json == "null" ? null : json, depth));
            case JsonObject form when form["array"] is { } elements:
                return Maybe(() => new ArrayEditor(elements, records, json is null || json == "null" ? null : json, depth));
            case JsonObject form when form["enclosing"] is JsonValue up && up.TryGetValue(out int levels) && levels >= 1 && levels <= records.Count:
                return Maybe(() => new RecordEditor(records[levels - 1], [.. records.Skip(levels)], json is null || json == "null" ? null : json, depth));
            default:   // a value type that this console does not know: its JSON
                return new TextEditor("json", json, nullable);
        }

        Editor Maybe(Func<Editor> make) => nullable ? new NullableEditor(make, json is null || json == "null") : make();
    }
}

/// <summary>A value that is entered as text: a string, a number, a date or time, or an id. Empty text is nothing, where nothing is allowed.</summary>
internal sealed class TextEditor : Editor
{
    private readonly string? _json;
    private readonly string _original;
    private string _text;

    /// <param name="type">A single type of T4, or <c>json</c> for JSON that this console cannot read.</param>
    /// <param name="long">Whether a string can be long, so that it is entered on several lines.</param>
    public TextEditor(string type, string? json, bool nullable, bool @long = false)
    {
        (Type, Nullable, _json) = (type, nullable, json);
        if (json is null && !nullable)
            _json = DefaultOf(type);
        _text = _original = TextOf(_json);
        IsLong = type == "json" || (type == "string" && (@long || _original.Contains('\n') || _original.Contains('\r')));
    }

    /// <summary>What was entered when the editor was made.</summary>
    public string Original => _original;

    /// <summary>The single type of T4.</summary>
    public string Type { get; }

    public bool Nullable { get; }

    /// <summary>What is entered.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
                OnEdited();
        }
    }

    /// <summary>The form of the text, for the placeholder of an empty field.</summary>
    public string? Format => Type switch
    {
        "date_only" => "yyyy-MM-dd",
        "time_only" => "hh:mm:ss",
        "date_time_offset" => "yyyy-MM-ddThh:mm:ss+hh:mm",
        "time_span" => "[d.]hh:mm:ss",
        "uuid" => Strings.FormatUuid,
        "json" => "JSON",
        _ => null,
    };

    /// <summary>Whether the text can have lines.</summary>
    /// <summary>Whether it is entered on several lines: JSON, a string whose property allows long ones, or one that holds a line break.</summary>
    public bool IsLong { get; }

    public override string? Json => Convert().Json;

    public override string? Error => Convert().Error;

    private (string? Json, string? Error) Convert()
    {
        if (_text == _original && (_json is not null || Nullable))
            return (_json, null);
        if (_text.Length == 0 && (Nullable || Type != "string"))
            return Nullable ? (null, null) : (null, Strings.EnterAValue);
        var text = _text.Trim();
        var invariant = CultureInfo.InvariantCulture;
        return Type switch
        {
            "string" => (JsonValue.Create(_text).ToJsonString(Description.Json), null),
            "byte" => Integer(byte.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, byte.MinValue, byte.MaxValue),
            "sbyte" => Integer(sbyte.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, sbyte.MinValue, sbyte.MaxValue),
            "short" => Integer(short.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, short.MinValue, short.MaxValue),
            "ushort" => Integer(ushort.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, ushort.MinValue, ushort.MaxValue),
            "int" => Integer(int.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, int.MinValue, int.MaxValue),
            "uint" => Integer(uint.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, uint.MinValue, uint.MaxValue),
            "long" => Integer(long.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, long.MinValue, long.MaxValue),
            "ulong" => Integer(ulong.TryParse(text, NumberStyles.Integer, invariant, out var v) ? v.ToString(invariant) : null, ulong.MinValue, ulong.MaxValue),
            "float" => float.TryParse(text, NumberStyles.Float, invariant, out var v) && float.IsFinite(v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotANumber),
            "double" => double.TryParse(text, NumberStyles.Float, invariant, out var v) && double.IsFinite(v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotANumber),
            "decimal" => decimal.TryParse(text, NumberStyles.Float, invariant, out var v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotANumber),
            "date_only" => DateOnly.TryParseExact(text, "yyyy-MM-dd", invariant, DateTimeStyles.None, out var v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotADate),
            "time_only" => TimeOnly.TryParse(text, invariant, DateTimeStyles.None, out var v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotATime),
            "date_time_offset" => DateTimeOffset.TryParse(text, invariant, DateTimeStyles.AllowWhiteSpaces, out var v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotATimeWithOffset),
            "time_span" => TimeSpan.TryParse(text, invariant, out var v) ? (JsonSerializer.Serialize(v, StromJson.Options), null) : (null, Strings.NotADuration),
            "uuid" => Uuid.TryParse(text, out var v) ? (JsonValue.Create(v.ToString()).ToJsonString(), null) : (null, Strings.NotAnId),
            _ => JsonOf(text),
        };

        static (string?, string?) Integer(string? json, object min, object max) => json is null ? (null, string.Format(CultureInfo.CurrentCulture, Strings.NotAWholeNumber, min, max)) : (json, null);
    }

    private static (string?, string?) JsonOf(string text)
    {
        try
        {
            return (JsonNode.Parse(text)?.ToJsonString(Description.Json) ?? "null", null);
        }
        catch (JsonException)
        {
            return (null, Strings.NotJson);
        }
    }

    /// <summary>The text with which the JSON is entered: a string without its quotes, and anything else as it is.</summary>
    private string TextOf(string? json)
    {
        if (json is null)
            return "";
        if (Type is "json")
            return json;
        try
        {
            return JsonNode.Parse(json) is JsonValue value && value.TryGetValue(out string? text) ? text : json;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    /// <summary>A value to start from, where nothing is not allowed. Null: there is none, and the user has to enter one.</summary>
    public static string? DefaultOf(string type) => type switch
    {
        "string" => "\"\"",
        "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double" or "decimal" => "0",
        "date_only" => JsonSerializer.Serialize(DateOnly.FromDateTime(DateTime.Today), StromJson.Options),
        "time_only" => "\"00:00:00\"",
        "date_time_offset" => JsonSerializer.Serialize(new DateTimeOffset(DateTime.Today, TimeZoneInfo.Local.GetUtcOffset(DateTime.Today)), StromJson.Options),
        "time_span" => "\"00:00:00\"",
        _ => null,
    };
}

/// <summary>A <c>bool</c>.</summary>
internal sealed class BoolEditor : Editor
{
    private readonly string? _json;
    private readonly bool? _original;
    private bool? _value;

    public BoolEditor(string? json, bool nullable)
    {
        Nullable = nullable;
        _json = json ?? (nullable ? null : "false");
        _value = _original = _json switch { "true" => true, "false" => false, _ => null };
    }

    public bool Nullable { get; }

    /// <summary>Null: nothing.</summary>
    public bool? Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, Nullable ? value : value ?? false))
                OnEdited();
        }
    }

    public override string? Json => _value == _original ? _json : _value switch { true => "true", false => "false", null => null };

    public override string? Error => null;
}

/// <summary>One of the members of an enum, by its name.</summary>
internal sealed class EnumEditor : Editor
{
    private readonly string? _json, _original;
    private string? _selected;

    public EnumEditor(JsonArray members, string? json, bool nullable)
    {
        Members = [.. members.Select(m => new Choice(JsonValue.Create((string)m!["name"]!).ToJsonString(Description.Json), (string)m["display_name"]!))];
        Nullable = nullable;
        _json = json ?? (nullable ? null : Members.FirstOrDefault()?.Json);
        _selected = _original = _json;
        if (_json is not null && Members.All(m => m.Json != _json))   // a member that the description does not list
            Members = [.. Members, new Choice(_json, ValueText.Of(_json, null))];
    }

    /// <summary>Each member, with the JSON of its name and its display name.</summary>
    public IReadOnlyList<Choice> Members { get; }

    public bool Nullable { get; }

    /// <summary>The JSON of the selected member. Null: nothing.</summary>
    public string? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value is null && !Nullable ? _selected : value))
                OnEdited();
        }
    }

    public override string? Json => _selected == _original ? _json : _selected;

    public override string? Error => null;
}

/// <summary>A value that is shown in a list, with the JSON that it stands for.</summary>
internal sealed record Choice(string Json, string Text)
{
    public override string ToString() => Text;
}

/// <summary>One of the values in a property's <c>choices</c>.</summary>
internal sealed class ChoiceEditor : Editor
{
    private string? _selected;

    public ChoiceEditor(JsonNode? valueType, IReadOnlyList<string> choices, string? json, bool nullable)
    {
        Nullable = nullable;
        List<Choice> listed = [.. choices.Select(c => new Choice(c, ValueText.Of(c, valueType)))];
        _selected = json ?? (nullable ? null : listed.FirstOrDefault()?.Json);
        if (_selected is not null && listed.All(c => c.Json != _selected))   // a value that the choices no longer allow may stay (R2)
            listed.Add(new Choice(_selected, ValueText.Of(_selected, valueType)));
        Choices = listed;
    }

    public IReadOnlyList<Choice> Choices { get; }

    public bool Nullable { get; }

    /// <summary>The JSON of the selected value. Null: nothing.</summary>
    public string? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value is null && !Nullable ? _selected : value))
                OnEdited();
        }
    }

    public override string? Json => _selected;

    public override string? Error => null;
}

/// <summary>A secret, of which an account reads only whether it is set (V3). It is left as it is, replaced, or cleared.</summary>
internal sealed class SecretEditor : Editor
{
    private readonly string? _json;
    private string _text = "";
    private bool _cleared;

    /// <param name="json">What the copy holds: <c>true</c> if the secret is set.</param>
    public SecretEditor(string? json, bool nullable) => (_json, Nullable) = (json, nullable);

    public bool Nullable { get; }

    /// <summary>Whether it was set when the editor was made.</summary>
    public bool IsSet => _json is not null;

    /// <summary>A new secret. Empty: it stays as it is.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
                OnEdited();
        }
    }

    /// <summary>Whether it is to hold nothing.</summary>
    public bool Cleared
    {
        get => _cleared;
        set
        {
            if (SetProperty(ref _cleared, value && Nullable))
                OnEdited();
        }
    }

    public override string? Json => _text.Length > 0 ? JsonValue.Create(_text).ToJsonString(Description.Json) : _cleared ? null : _json;

    public override string? Error => null;
}

/// <summary>A record, member by member.</summary>
internal sealed class RecordEditor : Editor
{
    /// <param name="members">The members of the record (T4).</param>
    /// <param name="outside">The members of the records around this one, innermost first.</param>
    /// <param name="json">Null: a record to start from.</param>
    /// <param name="depth">In how many records and arrays the record is.</param>
    public RecordEditor(JsonArray members, IReadOnlyList<JsonArray> outside, string? json, int depth)
    {
        var value = json is null ? null : JsonNode.Parse(json) as JsonObject;
        IReadOnlyList<JsonArray> inner = [members, .. outside];
        Members = [.. members.Select(m =>
        {
            var (name, nullable) = ((string)m!["name"]!, (bool?)m["nullable"] ?? false);
            var held = value?[name]?.ToJsonString(Description.Json);
            return new Member(name, (string)m["display_name"]!, nullable, Inside(For(m["value_type"], held, nullable, inner, depth: depth + 1)));
        })];
    }

    /// <summary>A member of a record and its editor.</summary>
    public sealed record Member(string Name, string DisplayName, bool Nullable, Editor Editor);

    public IReadOnlyList<Member> Members { get; }

    public override string? Json
    {
        get
        {
            var record = new JsonObject();
            foreach (var member in Members)
                record[member.Name] = member.Editor.Json is { } json ? JsonNode.Parse(json) : null;
            return record.ToJsonString(Description.Json);
        }
    }

    public override string? Error => Members.Select(m => m.Editor.Error is { } error ? $"{m.DisplayName}: {error}" : null).FirstOrDefault(e => e is not null);
}

/// <summary>An array, element by element. An array contains no <c>null</c> (W7).</summary>
internal sealed class ArrayEditor : Editor
{
    private readonly JsonNode _elementType;
    private readonly IReadOnlyList<JsonArray> _records;
    private readonly int _depth;

    /// <param name="json">Null: an empty array.</param>
    /// <param name="depth">In how many records and arrays the array is.</param>
    public ArrayEditor(JsonNode elementType, IReadOnlyList<JsonArray> records, string? json, int depth)
    {
        (_elementType, _records, _depth) = (elementType, records, depth);
        var value = json is null ? null : JsonNode.Parse(json) as JsonArray;
        foreach (var element in value ?? [])
            Elements.Add(Inside(For(elementType, element?.ToJsonString(Description.Json), nullable: false, records, depth: depth + 1)));
        Elements.CollectionChanged += (_, _) => OnEdited();
    }

    public ObservableCollection<Editor> Elements { get; } = [];

    /// <summary>Adds an element at the end, with a value to start from.</summary>
    public Editor Add()
    {
        var element = Inside(For(_elementType, null, nullable: false, _records, depth: _depth + 1));
        Elements.Add(element);
        return element;
    }

    public override string? Json => $"[{string.Join(",", Elements.Select(e => e.Json))}]";

    public override string? Error => Elements.Select((e, i) => e.Error is { } error ? string.Format(CultureInfo.CurrentCulture, Strings.ElementError, i + 1, error) : null).FirstOrDefault(e => e is not null);
}

/// <summary>A record or an array that can be nothing.</summary>
internal sealed class NullableEditor : Editor
{
    private readonly Func<Editor> _make;
    private Editor? _inner;
    private bool _isNothing;

    public NullableEditor(Func<Editor> make, bool isNothing)
    {
        (_make, _isNothing) = (make, isNothing);
        if (!isNothing)
            _inner = Inside(make());
    }

    /// <summary>Whether it holds nothing.</summary>
    public bool IsNothing
    {
        get => _isNothing;
        set
        {
            if (!SetProperty(ref _isNothing, value))
                return;
            if (!value)
                _inner ??= Inside(_make());
            OnPropertyChanged(nameof(Inner));
            OnEdited();
        }
    }

    /// <summary>The value, while it holds one.</summary>
    public Editor? Inner => _isNothing ? null : _inner;

    public override string? Json => _isNothing ? null : _inner!.Json;

    public override string? Error => _isNothing ? null : _inner!.Error;
}
