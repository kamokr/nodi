using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nodi.GuiConsole;

/// <summary>
/// A property of a node that the user edits. It remembers what the user saw, and writes what the user changed, each write after
/// an expectation of what the user saw, so that the commit is refused if someone else has changed it meanwhile (<c>Expect</c>).
/// </summary>
internal abstract class Field : ObservableObject
{
    private IReadOnlyList<Problem> _problems = [];
    private string? _meanwhile;

    protected Field(PropertyInfo property, bool readable) => (Property, Readable) = (property, readable);

    public PropertyInfo Property { get; }

    /// <summary>Whether the account reads the property (V3). If not, the user sets it without seeing it, and nothing is expected.</summary>
    public bool Readable { get; }

    /// <summary>Where a file that the user chooses for it will be used (Files' B3).</summary>
    public FilePlace Place { get; private set; } = null!;

    /// <summary>When the user changes anything, or the field starts again from what the node holds.</summary>
    public event EventHandler? Edited;

    /// <summary>When the field starts again from what the node holds, so that its editors are new.</summary>
    public event EventHandler? Reset;

    /// <summary>Whether the user has changed it.</summary>
    public abstract bool IsDirty { get; }

    /// <summary>Why what the user entered cannot be sent. Null: it can.</summary>
    public abstract string? Error { get; }

    /// <summary>What the server found about the property, in its last answer.</summary>
    public IReadOnlyList<Problem> Problems
    {
        get => _problems;
        set => SetProperty(ref _problems, value);
    }

    /// <summary>What the node holds now, as text, if someone else has changed it since the user saw it and the user has changed it too. Null: no one has.</summary>
    public string? Meanwhile
    {
        get => _meanwhile;
        private set => SetProperty(ref _meanwhile, value);
    }

    /// <summary>The writes of what the user has changed, each after an expectation of what the user saw.</summary>
    public abstract void WriteTo(Writes writes, Uuid node);

    /// <summary>What is entered, as the member of a values object (the core's Names and JSON): a list as an array of ids, and a map or a list with values as an object.</summary>
    public abstract JsonNode? ValueJson();

    /// <summary>The copy has changed. If the user has not changed the field, it starts again from what the node holds; otherwise it keeps what the user entered.</summary>
    public void Refresh(Reader copy, Node node)
    {
        var facts = FactsOf(node, Property.Name);
        if (IsDirty)
        {
            Meanwhile = SameAsSeen(facts) ? null : NodeDetails.RowOf(copy, node, Property, facts).Text is { Length: > 0 } text ? text : Strings.Nothing;
            return;
        }
        Meanwhile = null;
        Relabel(copy);
        if (SameAsSeen(facts))
            return;
        StartFrom(copy, facts);
        Reset?.Invoke(this, EventArgs.Empty);
        OnEdited();
    }

    /// <summary>Whether the facts are those that the user saw.</summary>
    protected abstract bool SameAsSeen(IReadOnlyList<Fact> facts);

    /// <summary>Takes what the node holds as what the user saw, and as what is entered.</summary>
    protected abstract void StartFrom(Reader copy, IReadOnlyList<Fact> facts);

    /// <summary>Takes the labels of the nodes that it refers to from the copy.</summary>
    protected virtual void Relabel(Reader copy) { }

    protected void OnEdited()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Error));
        Edited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The field for a property of a node, with what the copy holds.</summary>
    public static Field For(Reader copy, Node node, PropertyInfo property)
    {
        return Of(copy, FilePlace.Named(node.Id, null, property.Name), property, Offers.Reads(node, property), FactsOf(node, property.Name));
    }

    /// <summary>The field for an argument of an action, which starts from its value in a values object.</summary>
    /// <param name="json">The member of the values object that <c>action_form</c> answers. Null: nothing.</param>
    public static Field ForArgument(Reader copy, FilePlace place, PropertyInfo argument, string? json)
    {
        var value = json is null ? null : JsonNode.Parse(json);
        List<Fact> facts = (argument.Shape, value) switch
        {
            (_, null) => [],
            (Shape.Refs, JsonArray ids) when argument.ValueType is null   // ranks in the order of the array
                => [.. ids.Select((id, rank) => new Fact(Uuid.Empty, argument.Name, (string)id!, JsonSerializer.Serialize(rank.ToString("D6", CultureInfo.InvariantCulture))))],
            (Shape.Map or Shape.Refs, JsonObject elements) => [.. elements.Select(e => new Fact(Uuid.Empty, argument.Name, e.Key, e.Value?.ToJsonString(Description.Json)))],
            (Shape.Property or Shape.Ref, _) => [new Fact(Uuid.Empty, argument.Name, null, value.ToJsonString(Description.Json))],
            _ => [],
        };
        return ForFacts(copy, place, argument, facts);
    }

    /// <summary>The field for a property that is not yet a node's, such as an argument or a property of a new node, which starts from the facts that it would hold.</summary>
    public static Field ForFacts(Reader copy, FilePlace place, PropertyInfo property, IReadOnlyList<Fact> facts) => Of(copy, place, property, readable: true, facts);

    private static Field Of(Reader copy, FilePlace place, PropertyInfo property, bool readable, IReadOnlyList<Fact> facts)
    {
        Field field = property.Shape switch
        {
            Shape.Ref => new RefField(property, readable),
            Shape.Refs when property.ValueType is null => new RefsField(property, readable),
            Shape.Refs => new ValuedRefsField(property, readable),
            Shape.Map => new MapField(property, readable),
            _ => new ValueField(property, readable),
        };
        field.Place = place;
        field.StartFrom(copy, facts);
        return field;
    }

    protected static List<Fact> FactsOf(Node node, string property) => [.. node.Facts().Where(f => f.Property == property)];

    protected static string IdJson(Uuid id) => JsonSerializer.Serialize(id.ToString());

    protected static NodeLink LinkOf(Reader copy, Uuid id) => new(id, copy.Find(id) is { } node ? NodeTree.LabelOf(node) : id.ToString());

    /// <summary>An editor for a value of the property.</summary>
    protected Editor EditorOf(string? json, bool nullable, bool @long = false)
        => Property.HoldsFiles ? new FileEditor(Place, Property, json, nullable) : Editor.For(Property.ValueType, json, nullable, choices: Property.Choices, @long: @long);

    /// <summary>An editor for one value of the property: of a map or a list with values, where an element always holds one.</summary>
    protected Editor ElementEditor(string? json) => EditorOf(json, nullable: false);

    /// <summary>The user has removed an element, so a file that is being uploaded for it is not needed.</summary>
    protected static void Abandon(Editor removed) => (removed as FileEditor)?.Dismiss();
}

/// <summary>A property that holds one value.</summary>
internal sealed class ValueField(PropertyInfo property, bool readable) : Field(property, readable)
{
    private string? _seen;
    private Editor _editor = null!;

    public Editor Editor => _editor;

    public override bool IsDirty => _editor.Error is not null || _editor.Json != _seen;

    public override string? Error => _editor.Error;

    public override void WriteTo(Writes writes, Uuid node)
    {
        if (!IsDirty)
            return;
        if (Readable)
            writes.Expect(node, Property.Name, null, _seen);
        writes.Set(node, Property.Name, _editor.Json);
    }

    public override JsonNode? ValueJson() => _editor.Json is { } json ? JsonNode.Parse(json) : null;

    protected override bool SameAsSeen(IReadOnlyList<Fact> facts) => SeenOf(facts) == _seen;

    protected override void StartFrom(Reader copy, IReadOnlyList<Fact> facts)
    {
        _seen = SeenOf(facts);
        // A required property that holds a value is not offered as empty; one that holds nothing starts so.
        _editor = EditorOf(_seen, nullable: !Property.Required || _seen is null, @long: Property.MaxLength is not <= Editor.LongLength);
        _editor.Edited += (_, _) => OnEdited();
        OnPropertyChanged(nameof(Editor));
    }

    private static string? SeenOf(IReadOnlyList<Fact> facts) => facts.FirstOrDefault(f => f.Key is null)?.Json;
}

/// <summary>A reference: the node that it refers to, or none. An essential reference can be changed but not cleared (N4).</summary>
internal sealed class RefField(PropertyInfo property, bool readable) : Field(property, readable)
{
    private Uuid? _seen;
    private NodeLink? _target;

    /// <summary>The node that it refers to. Null: none.</summary>
    public NodeLink? Target
    {
        get => _target;
        set
        {
            if (value is null && Property.Essential && _target is not null)
                return;
            if (SetProperty(ref _target, value))
                OnEdited();
        }
    }

    public override bool IsDirty => _target?.Id != _seen;

    public override string? Error => null;

    public override void WriteTo(Writes writes, Uuid node)
    {
        if (!IsDirty)
            return;
        if (Readable)
            writes.Expect(node, Property.Name, null, _seen is { } seen ? IdJson(seen) : null);
        writes.Set(node, Property.Name, _target is { } target ? IdJson(target.Id) : null);
    }

    public override JsonNode? ValueJson() => _target is { } target ? JsonValue.Create(target.Id.ToString()) : null;

    protected override bool SameAsSeen(IReadOnlyList<Fact> facts) => SeenOf(facts) == _seen;

    protected override void StartFrom(Reader copy, IReadOnlyList<Fact> facts)
    {
        _seen = SeenOf(facts);
        _target = _seen is { } id ? LinkOf(copy, id) : null;
        OnPropertyChanged(nameof(Target));
    }

    protected override void Relabel(Reader copy)
    {
        if (_target is { } target && LinkOf(copy, target.Id) != target)
        {
            _target = LinkOf(copy, target.Id);
            OnPropertyChanged(nameof(Target));
        }
    }

    private static Uuid? SeenOf(IReadOnlyList<Fact> facts)
        => facts.FirstOrDefault(f => f.Key is null)?.Json is { } json ? Uuid.Parse(JsonSerializer.Deserialize<string>(json)!) : null;
}

/// <summary>A list of nodes, in its order (W13).</summary>
internal sealed class RefsField : Field
{
    private List<Uuid> _seen = [];

    public RefsField(PropertyInfo property, bool readable) : base(property, readable) => Items.CollectionChanged += (_, _) => OnEdited();

    /// <summary>The nodes that it is to contain, in their order.</summary>
    public ObservableCollection<NodeLink> Items { get; } = [];

    /// <summary>Adds a node at the end, unless the list contains it.</summary>
    public void Add(NodeLink link)
    {
        if (Items.All(i => i.Id != link.Id))
            Items.Add(link);
    }

    /// <summary>Adds a node, or removes it. One that the user saw in the list returns to its place there, and another one is added at the end.</summary>
    public void Hold(NodeLink link, bool held)
    {
        var at = Items.TakeWhile(i => i.Id != link.Id).Count();
        if (!held && at < Items.Count)
            Items.RemoveAt(at);
        if (!held || at < Items.Count)
            return;
        var before = _seen.TakeWhile(id => id != link.Id).ToHashSet();
        if (before.Count == _seen.Count)
            Items.Add(link);
        else
            Items.Insert(Items.Select((item, i) => before.Contains(item.Id) ? i + 1 : 0).DefaultIfEmpty().Max(), link);
    }

    public override bool IsDirty => !Items.Select(i => i.Id).SequenceEqual(_seen);

    public override string? Error => null;

    /// <summary>
    /// Removes what the user removed, and then puts each node that is not where the user wants it after the one that comes before
    /// it, or before the first. A node that the list contains is moved by putting it again.
    /// </summary>
    public override void WriteTo(Writes writes, Uuid node)
    {
        var desired = Items.Select(i => i.Id).ToList();
        var (keep, seen) = (desired.ToHashSet(), _seen.ToHashSet());
        foreach (var gone in _seen.Where(id => !keep.Contains(id)))
        {
            Expect(gone, true);
            writes.Remove(node, Property.Name, gone.ToString());
        }
        var current = _seen.Where(keep.Contains).ToList();
        for (var i = 0; i < desired.Count; i++)
        {
            var id = desired[i];
            if (i < current.Count && current[i] == id)
                continue;
            Expect(id, seen.Contains(id));
            if (i > 0)
                writes.Put(node, Property.Name, id.ToString(), null, after: desired[i - 1]);
            else
                writes.Put(node, Property.Name, id.ToString(), null, before: current.Count > 0 ? current[0] : null);
            current.Remove(id);
            current.Insert(i, id);
        }

        void Expect(Uuid id, bool contained)
        {
            if (Readable)
                writes.Expect(node, Property.Name, id.ToString(), contained ? "true" : "false");
        }
    }

    public override JsonNode? ValueJson() => new JsonArray([.. Items.Select(i => JsonValue.Create(i.Id.ToString()))]);

    protected override bool SameAsSeen(IReadOnlyList<Fact> facts) => SeenOf(facts).SequenceEqual(_seen);

    protected override void StartFrom(Reader copy, IReadOnlyList<Fact> facts)
    {
        _seen = SeenOf(facts);
        Items.Clear();
        foreach (var id in _seen)
            Items.Add(LinkOf(copy, id));
    }

    protected override void Relabel(Reader copy)
    {
        for (var i = 0; i < Items.Count; i++)
            if (LinkOf(copy, Items[i].Id) is var link && link != Items[i])
                Items[i] = link;
    }

    /// <summary>By rank, then by id (W13).</summary>
    private static List<Uuid> SeenOf(IReadOnlyList<Fact> facts) => [.. facts.Where(f => f.Key is not null && f.Json is not null)
        .OrderBy(f => JsonSerializer.Deserialize<string>(f.Json!), StringComparer.Ordinal).ThenBy(f => f.Key, StringComparer.Ordinal)
        .Select(f => Uuid.Parse(f.Key!))];
}

/// <summary>An element of a list with values: a node, and its value.</summary>
internal sealed record ValuedLink(NodeLink Link, Editor Value);

/// <summary>A list of nodes, each with a value of its own (<c>Refs&lt;T&gt;</c>). It has no order of its own.</summary>
internal sealed class ValuedRefsField : Field
{
    private Dictionary<Uuid, string> _seen = [];

    public ValuedRefsField(PropertyInfo property, bool readable) : base(property, readable) => Items.CollectionChanged += (_, e) =>
    {
        if (e.Action == NotifyCollectionChangedAction.Remove)
            Abandon(((ValuedLink)e.OldItems![0]!).Value);
        OnEdited();
    };

    public ObservableCollection<ValuedLink> Items { get; } = [];

    /// <summary>Adds a node with a value to start from, unless the list contains it.</summary>
    public void Add(NodeLink link)
    {
        if (Items.Any(i => i.Link.Id == link.Id))
            return;
        Items.Add(Watched(new ValuedLink(link, ElementEditor(null))));
    }

    public override bool IsDirty => Items.Count != _seen.Count || Items.Any(i => i.Value.Error is not null || _seen.GetValueOrDefault(i.Link.Id) != i.Value.Json);

    public override string? Error => Items.Select(i => i.Value.Error is { } error ? $"{i.Link.Label}: {error}" : null).FirstOrDefault(e => e is not null);

    public override void WriteTo(Writes writes, Uuid node)
    {
        var desired = Items.ToDictionary(i => i.Link.Id, i => i.Value.Json!);
        foreach (var (id, seen) in _seen.Where(s => !desired.ContainsKey(s.Key)))
        {
            Expect(id, seen);
            writes.Remove(node, Property.Name, id.ToString());
        }
        foreach (var (id, json) in desired.Where(d => _seen.GetValueOrDefault(d.Key) != d.Value))
        {
            Expect(id, _seen.GetValueOrDefault(id));
            writes.Put(node, Property.Name, id.ToString(), json);
        }

        void Expect(Uuid id, string? seen)
        {
            if (Readable)
                writes.Expect(node, Property.Name, id.ToString(), seen);
        }
    }

    public override JsonNode? ValueJson() => new JsonObject(Items.Select(i => KeyValuePair.Create(i.Link.Id.ToString(), i.Value.Json is { } json ? JsonNode.Parse(json) : null)));

    protected override bool SameAsSeen(IReadOnlyList<Fact> facts)
    {
        var seen = SeenOf(facts);
        return seen.Count == _seen.Count && seen.All(s => _seen.GetValueOrDefault(s.Key) == s.Value);
    }

    protected override void StartFrom(Reader copy, IReadOnlyList<Fact> facts)
    {
        _seen = SeenOf(facts);
        Items.Clear();
        foreach (var (id, json) in _seen.Select(s => (s.Key, s.Value)).OrderBy(s => LinkOf(copy, s.Key).Label, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(Watched(new ValuedLink(LinkOf(copy, id), ElementEditor(json))));
    }

    protected override void Relabel(Reader copy)
    {
        for (var i = 0; i < Items.Count; i++)
            if (LinkOf(copy, Items[i].Link.Id) is var link && link != Items[i].Link)
                Items[i] = Items[i] with { Link = link };
    }

    private ValuedLink Watched(ValuedLink item)
    {
        item.Value.Edited += (_, _) => OnEdited();
        return item;
    }

    private static Dictionary<Uuid, string> SeenOf(IReadOnlyList<Fact> facts)
        => facts.Where(f => f.Key is not null && f.Json is not null).ToDictionary(f => Uuid.Parse(f.Key!), f => f.Json!);
}

/// <summary>An element of a map: its key, and its value.</summary>
internal sealed class MapEntry(string key, Editor value) : ObservableObject
{
    private string _key = key;

    public string Key
    {
        get => _key;
        set => SetProperty(ref _key, value);
    }

    public Editor Value { get; } = value;
}

/// <summary>A map: elements by key, in the order of their keys.</summary>
internal sealed class MapField : Field
{
    private Dictionary<string, string> _seen = [];

    public MapField(PropertyInfo property, bool readable) : base(property, readable) => Items.CollectionChanged += (_, e) =>
    {
        if (e.Action == NotifyCollectionChangedAction.Remove)
            Abandon(((MapEntry)e.OldItems![0]!).Value);
        OnEdited();
    };

    public ObservableCollection<MapEntry> Items { get; } = [];

    /// <summary>Adds an element, with an empty key and a value to start from.</summary>
    public MapEntry Add(string key = "")
    {
        var entry = Watched(new MapEntry(key, ElementEditor(null)));
        Items.Add(entry);
        return entry;
    }

    /// <summary>Adds an element with the key and a value to start from, or removes the one that has the key.</summary>
    public void Hold(string key, bool held)
    {
        var entry = Items.FirstOrDefault(i => i.Key == key);
        if (held && entry is null)
            Add(key);
        else if (!held && entry is not null)
            Items.Remove(entry);
    }

    public override bool IsDirty => Error is not null || !Desired().OrderBy(d => d.Key, StringComparer.Ordinal).SequenceEqual(_seen.OrderBy(s => s.Key, StringComparer.Ordinal));

    public override string? Error => KeyError ?? Items.Select(i => i.Value.Error is { } error ? $"{i.Key}: {error}" : null).FirstOrDefault(e => e is not null);

    /// <summary>Why the keys cannot be sent: one is empty, or two are the same. Null: they can.</summary>
    public string? KeyError
    {
        get
        {
            if (Items.FirstOrDefault(i => i.Key.Length == 0) is not null)
                return Strings.EnterAKey;
            if (Items.GroupBy(i => i.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
                return string.Format(CultureInfo.CurrentCulture, Strings.KeyTwice, twice.Key);
            return null;
        }
    }

    public override void WriteTo(Writes writes, Uuid node)
    {
        var desired = Desired();
        foreach (var (key, seen) in _seen.Where(s => !desired.ContainsKey(s.Key)))
        {
            Expect(key, seen);
            writes.Remove(node, Property.Name, key);
        }
        foreach (var (key, json) in desired.Where(d => _seen.GetValueOrDefault(d.Key) != d.Value))
        {
            Expect(key, _seen.GetValueOrDefault(key));
            writes.Put(node, Property.Name, key, json);
        }

        void Expect(string key, string? seen)
        {
            if (Readable)
                writes.Expect(node, Property.Name, key, seen);
        }
    }

    public override JsonNode? ValueJson() => new JsonObject(Desired().Select(d => KeyValuePair.Create(d.Key, JsonNode.Parse(d.Value))));

    protected override bool SameAsSeen(IReadOnlyList<Fact> facts)
    {
        var seen = SeenOf(facts);
        return seen.Count == _seen.Count && seen.All(s => _seen.GetValueOrDefault(s.Key) == s.Value);
    }

    protected override void StartFrom(Reader copy, IReadOnlyList<Fact> facts)
    {
        _seen = SeenOf(facts);
        Items.Clear();
        foreach (var (key, json) in _seen.OrderBy(s => s.Key, StringComparer.Ordinal))
            Items.Add(Watched(new MapEntry(key, ElementEditor(json))));
    }

    private Dictionary<string, string> Desired() => Items.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Value.Json!, StringComparer.Ordinal);

    private MapEntry Watched(MapEntry entry)
    {
        entry.Value.Edited += (_, _) => OnEdited();
        entry.PropertyChanged += (_, _) => OnEdited();
        return entry;
    }

    private static Dictionary<string, string> SeenOf(IReadOnlyList<Fact> facts)
        => facts.Where(f => f.Key is not null && f.Json is not null).ToDictionary(f => f.Key!, f => f.Json!, StringComparer.Ordinal);
}

/// <summary>The properties of a node that the user edits, and what the server found about them.</summary>
internal sealed class EditSession : ObservableObject
{
    private IReadOnlyList<Problem> _problems = [];
    private bool _isGone;

    /// <summary>Every property of the node that the account may edit, in the order of the description.</summary>
    /// <exception cref="ArgumentException">The copy does not have the node.</exception>
    public EditSession(Reader copy, Uuid id)
    {
        var node = copy.Find(id) ?? throw new ArgumentException($"The copy does not have {id}.", nameof(id));
        Id = id;
        Fields = [.. (Description.Of(copy.Schema).FindType(node.Type.Name)?.Properties ?? [])
            .Where(p => Offers.MayEdit(node, p))
            .Select(p => Field.For(copy, node, p))];
        foreach (var field in Fields)
            field.Edited += (_, _) => OnEdited();
    }

    public Uuid Id { get; }

    public IReadOnlyList<Field> Fields { get; }

    public Field? FieldOf(string property) => Fields.FirstOrDefault(f => f.Property.Name == property);

    /// <summary>When the user changes anything, or a field starts again from what the node holds.</summary>
    public event EventHandler? Edited;

    public bool IsDirty => Fields.Any(f => f.IsDirty);

    /// <summary>Why what the user entered cannot be sent. Null: it can.</summary>
    public string? Error => Fields.Select(f => f.Error is { } error ? $"{f.Property.DisplayName}: {error}" : null).FirstOrDefault(e => e is not null);

    /// <summary>How the console says what the server found about the node.</summary>
    public ProblemTexts TextsIn(Reader copy) => new(copy) { FieldOf = p => p.Node == Id && p.Property is { } name ? FieldOf(name)?.Property : null };

    /// <summary>What the server found that is not about one of the fields.</summary>
    public IReadOnlyList<Problem> Problems
    {
        get => _problems;
        private set => SetProperty(ref _problems, value);
    }

    /// <summary>Whether the copy no longer has the node.</summary>
    public bool IsGone
    {
        get => _isGone;
        private set => SetProperty(ref _isGone, value);
    }

    /// <summary>The writes of everything that the user changed, in the order of the fields.</summary>
    public void WriteTo(Writes writes)
    {
        foreach (var field in Fields)
            field.WriteTo(writes, Id);
    }

    /// <summary>Shows each problem at the field that it is about, and the others for the whole node.</summary>
    public void Show(IReadOnlyList<Problem> problems)
    {
        var byField = problems.Where(p => p.Property is not null && (p.Node is null || p.Node == Id) && FieldOf(p.Property) is not null).ToLookup(p => p.Property!);
        foreach (var field in Fields)
            field.Problems = [.. byField[field.Property.Name]];
        Problems = [.. problems.Where(p => !byField.Contains(p.Property ?? ""))];
    }

    /// <summary>The copy has changed: each field follows it, unless the user has changed it.</summary>
    public void Refresh(Reader copy)
    {
        if (copy.Find(Id) is not { } node)
        {
            IsGone = true;
            return;
        }
        foreach (var field in Fields)
            field.Refresh(copy, node);
    }

    private void OnEdited()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Error));
        Edited?.Invoke(this, EventArgs.Empty);
    }
}
