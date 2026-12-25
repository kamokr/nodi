using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nodi.GuiConsole;

/// <summary>An action that the console offers on a node.</summary>
/// <param name="May">Whether it is available. Null: the console cannot tell, because the account does not read what a condition depends on.</param>
/// <param name="Why">Why it is not available: the conditions that do not hold. Null: it is, or the console cannot tell.</param>
internal sealed record ActionOffer(ActionInfo Action, bool? May, string? Why);

/// <summary>The actions of a node, and the results of an invocation, as the console shows them.</summary>
internal static class Actions
{
    /// <summary>The actions of the node's type that the account holds the permission for, in the order of the description.</summary>
    public static IReadOnlyList<ActionOffer> OffersOf(Node node, TypeInfo type)
    {
        var offers = new List<ActionOffer>();
        foreach (var action in type.Actions.Where(a => Offers.Holds(node, a.Permission)))
        {
            var may = Offers.MayInvoke(node, type, action);
            offers.Add(new ActionOffer(action, may, may == false ? WhyNot(node, type, action) : null));
        }
        return offers;
    }

    /// <summary>The conditions of an action that do not hold, as a sentence for each.</summary>
    public static string WhyNot(Node node, TypeInfo type, ActionInfo action)
    {
        var facts = node.Facts().Where(f => f.Key is null).ToDictionary(f => f.Property, f => f.Json);
        return string.Join(" ", action.When
            .Where(c => type.FindProperty(c.Property) is { } property && Offers.Reads(node, property) && !c.Values.Contains(facts.GetValueOrDefault(c.Property) ?? "null"))
            .Select(c =>
            {
                var property = type.FindProperty(c.Property)!;
                var values = string.Join(Strings.Or, c.Values.Select(v => ValueText.Of(v, property.ValueType)));
                return string.Format(CultureInfo.CurrentCulture, Strings.ActionNeeds, property.DisplayName, values);
            }));
    }

    /// <summary>The results of an invocation as rows: the display name of each result, and its value as text.</summary>
    /// <param name="results">The results as a values object. A result that holds nothing is left out.</param>
    public static IReadOnlyList<(string Name, string Text)> RowsOf(Reader copy, ActionInfo action, string results)
    {
        var values = JsonNode.Parse(results) as JsonObject ?? [];
        return [.. action.Results.Select(r => (r.DisplayName, values[r.Name] is { } value ? TextOf(copy, r, value) : Strings.Nothing))];
    }

    private static string TextOf(Reader copy, PropertyInfo property, JsonNode value) => (property.Shape, value) switch
    {
        (Shape.Ref, JsonValue id) => LabelOf(copy, (string)id!),
        (Shape.Refs, JsonArray ids) => string.Join(", ", ids.Select(id => LabelOf(copy, (string)id!))),
        (Shape.Refs, JsonObject elements) => string.Join(", ", elements.Select(e => $"{LabelOf(copy, e.Key)}: {ValueText.Of(e.Value?.ToJsonString(Description.Json) ?? "null", property.ValueType)}")),
        (Shape.Map, JsonObject elements) => string.Join("\n", elements.Select(e => $"{e.Key}: {ValueText.Of(e.Value?.ToJsonString(Description.Json) ?? "null", property.ValueType)}")),
        _ => ValueText.Of(value.ToJsonString(Description.Json), property.ValueType),
    };

    private static string LabelOf(Reader copy, string id) => Uuid.TryParse(id, out var node) && copy.Find(node) is { } found ? NodeTree.LabelOf(found) : id;
}

/// <summary>The arguments of an action that the user fills in, starting from the initial values that <c>action_form</c> gives.</summary>
internal sealed class ArgumentForm : ValuesForm
{
    /// <param name="initial">The arguments as a values object, as <c>action_form</c> answers. Null: none.</param>
    public ArgumentForm(Reader copy, Uuid node, ActionInfo action, string? initial) : base(FieldsOf(copy, node, action, initial)) => (Node, Action) = (node, action);

    public Uuid Node { get; }

    public ActionInfo Action { get; }

    private static List<Field> FieldsOf(Reader copy, Uuid node, ActionInfo action, string? initial)
    {
        var values = initial is null ? null : JsonNode.Parse(initial) as JsonObject;
        return [.. action.Arguments.Select(a => Field.ForArgument(copy, FilePlace.Named(node, action.Name, a.Name), a, values?[a.Name]?.ToJsonString(Description.Json)))];
    }
}

/// <summary>The values of a node that the user is about to create, starting from the facts that <c>form</c> gives for the creation.</summary>
internal sealed class CreationForm : ValuesForm
{
    /// <param name="facts">The facts of the creation, as <c>form</c> answers: the new node's initial values, and what the account may do on it.</param>
    public CreationForm(Reader copy, Uuid parent, TypeInfo type, Uuid id, IReadOnlyList<Fact> facts) : base(FieldsOf(copy, parent, type, id, facts)) => (Parent, Type, Id) = (parent, type, id);

    public Uuid Parent { get; }

    public TypeInfo Type { get; }

    /// <summary>The id of the new node, which the client chooses, so that each <c>form</c> is about the same node.</summary>
    public Uuid Id { get; }

    /// <summary>The creation, with the values that the user has entered.</summary>
    public void WriteTo(Writes writes) => writes.Create(Type.Name, Parent, ToJson(), Id);

    /// <summary>A field for each property that the account may write on the new node: it holds the property's <c>write</c> there.</summary>
    private static List<Field> FieldsOf(Reader copy, Uuid parent, TypeInfo type, Uuid id, IReadOnlyList<Fact> facts)
    {
        var own = facts.Where(f => f.Node == id).ToList();
        var may = own.Where(f => f.Property == Offers.May && f.Key is not null).Select(f => f.Key!).ToHashSet();
        return [.. type.Properties
            .Where(p => p.Write is { } write && (write == Permission.Anyone.Name || may.Contains(write)))
            .Select(p => Field.ForFacts(copy, FilePlace.Named(parent, type.Name, p.Name), p, [.. own.Where(f => f.Property == p.Name)]))];
    }

    protected override bool IsAbout(Problem problem) => problem.Node is null || problem.Node == Id;

    /// <summary>The new node is not in the copy yet, so the texts take its type from the form.</summary>
    public override ProblemTexts TextsIn(Reader copy) => new(copy) { FieldOf = PropertyOfField, Created = (Id, Type) };
}

/// <summary>Values that the user fills in, each in a field, and that are sent as a values object: the arguments of an action, or the values of a new node.</summary>
internal abstract class ValuesForm : ObservableObject
{
    private IReadOnlyList<Problem> _problems = [];

    protected ValuesForm(IReadOnlyList<Field> fields)
    {
        Fields = fields;
        foreach (var field in Fields)
            field.Edited += (_, _) => OnEdited();
    }

    public IReadOnlyList<Field> Fields { get; }

    public Field? FieldOf(string property) => Fields.FirstOrDefault(f => f.Property.Name == property);

    /// <summary>When the user changes anything.</summary>
    public event EventHandler? Edited;

    /// <summary>Why what the user entered cannot be sent. Null: it can.</summary>
    public string? Error => Fields.Select(f => f.Error is { } error ? $"{f.Property.DisplayName}: {error}" : null).FirstOrDefault(e => e is not null);

    /// <summary>What the server found that is not about one of the fields.</summary>
    public IReadOnlyList<Problem> Problems
    {
        get => _problems;
        private set => SetProperty(ref _problems, value);
    }

    /// <summary>What the user changed, as a values object. A property that it leaves out gets its initial value (F3), so a secret is sent only if the user enters one; one that the user cleared is <c>null</c>, so that it holds nothing.</summary>
    public string ToJson()
    {
        var values = new JsonObject();
        foreach (var field in Fields.Where(f => f.IsDirty))
            values[field.Property.Name] = field.ValueJson();
        return values.ToJsonString(Description.Json);
    }

    /// <summary>Shows each problem at the field that it is about, and the others for the whole form.</summary>
    public void Show(IReadOnlyList<Problem> problems)
    {
        var byField = problems.Where(p => p.Property is not null && IsAbout(p) && FieldOf(p.Property) is not null).ToLookup(p => p.Property!);
        foreach (var field in Fields)
            field.Problems = [.. byField[field.Property.Name]];
        Problems = [.. problems.Where(p => !(p.Property is not null && IsAbout(p) && byField.Contains(p.Property)))];
    }

    /// <summary>Whether a problem about a property is about these values, rather than about another node.</summary>
    protected virtual bool IsAbout(Problem problem) => true;

    /// <summary>How the console says what the server found about these values.</summary>
    public virtual ProblemTexts TextsIn(Reader copy) => new(copy) { FieldOf = PropertyOfField };

    /// <summary>The property of the field that a problem is about. Null: it is about none of them.</summary>
    protected PropertyInfo? PropertyOfField(Problem problem) => problem.Property is { } name && IsAbout(problem) ? FieldOf(name)?.Property : null;

    private void OnEdited()
    {
        OnPropertyChanged(nameof(Error));
        Edited?.Invoke(this, EventArgs.Empty);
    }
}
