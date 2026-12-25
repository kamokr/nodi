using System.Globalization;
using System.Text.Json.Nodes;

namespace Nodi.GuiConsole;

/// <summary>
/// What the console says about a problem. For each problem with what a request writes or sends (the table under Errors in the
/// core), it writes a text of its own, with display names, settings and rules from the description and the labels of nodes.
/// For any other problem, and for one whose property it cannot find, it shows the server's English text.
/// </summary>
internal sealed class ProblemTexts(Reader copy)
{
    /// <summary>The property of a form's field that a problem is about. Null: the problem is not about one of its fields.</summary>
    public Func<Problem, PropertyInfo?>? FieldOf { get; init; }

    /// <summary>The node that the user is creating, which the copy does not hold yet, and its type.</summary>
    public (Uuid Id, TypeInfo Type)? Created { get; init; }

    public string TextOf(Problem problem)
    {
        var culture = CultureInfo.CurrentCulture;
        var type = TypeOf(problem.Node);
        if (problem.Property is not { } name)
        {
            return problem.Name switch
            {
                "Nodi.WouldNotExist" when problem.Node is { } node => string.Format(culture, Strings.ProblemWouldNotExist, LabelOf(node)),
                _ when problem.Node is { } node && type?.Rules.FirstOrDefault(r => r.Name == problem.Name) is { } rule => string.Format(culture, Strings.ProblemRule, LabelOf(node), rule.Text),
                _ => problem.Text,
            };
        }
        if ((FieldOf?.Invoke(problem) ?? type?.FindProperty(name) ?? AnyProperty(name)) is not { } property)
            return problem.Text;
        var shown = property.DisplayName;
        return problem.Name switch
        {
            "Nodi.Required" => string.Format(culture, Strings.ProblemRequired, shown),
            "Nodi.Min" when property.Min is { } min => string.Format(culture, Strings.ProblemMin, shown, ValueOf(min, property)),
            "Nodi.Max" when property.Max is { } max => string.Format(culture, Strings.ProblemMax, shown, ValueOf(max, property)),
            "Nodi.MaxLength" when property.MaxLength is { } length
                => string.Format(culture, property.ValueType is JsonObject { } form && form["array"] is not null ? Strings.ProblemMaxElements : Strings.ProblemMaxLength, shown, length),
            "Nodi.Pattern" when property.Pattern is { } pattern => string.Format(culture, Strings.ProblemPattern, shown, pattern),
            "Nodi.Choices" when property.Choices is { } choices
                => string.Format(culture, Strings.ProblemChoices, shown, string.Join(", ", choices.Select(c => ValueText.Of(c, property.ValueType)))),
            "Nodi.MaxCount" when property.MaxCount is { } count => string.Format(culture, Strings.ProblemMaxElements, shown, count),
            "Nodi.MaxSize" when property.MaxSize is { } size => string.Format(culture, Strings.ProblemMaxSize, shown, Files.SizeOf(size)),
            "Nodi.Accept" when property.Accept is { } accept => string.Format(culture, Strings.ProblemAccept, shown, string.Join(Strings.Or, accept)),
            "Nodi.NoFile" => string.Format(culture, Strings.ProblemNoFile, shown),
            "Nodi.NoValue" => string.Format(culture, Strings.ProblemNoValue, shown),
            "Nodi.TooLong" => string.Format(culture, Strings.ProblemTooLong, shown),
            "Nodi.NoKey" => string.Format(culture, Strings.ProblemNoKey, shown),
            "Nodi.WrongTarget" => string.Format(culture, Strings.ProblemWrongTarget, shown),
            "Nodi.Essential" when problem.Node is { } node => string.Format(culture, Strings.ProblemEssential, LabelOf(node), shown),
            "Nodi.NotAsSeen" or "Nodi.NotInList" when problem.Node is { } node => string.Format(culture, Strings.ProblemNotAsSeen, shown, LabelOf(node)),
            _ => problem.Text,
        };
    }

    /// <summary>The texts of several problems, one after another.</summary>
    public string TextOf(IEnumerable<Problem> problems) => string.Join(" ", problems.Select(TextOf));

    /// <summary>The texts of a refusal's problems, or its message if it has none.</summary>
    public string TextOf(Refused refused) => refused.Problems.Count > 0 ? TextOf(refused.Problems) : refused.Message;

    private Description Described => Description.Of(copy.Schema);

    private TypeInfo? TypeOf(Uuid? node) => node switch
    {
        null => null,
        { } id when Created is { } created && created.Id == id => created.Type,
        { } id => copy.Find(id) is { } found ? Described.FindType(found.Type.Name) : null,
    };

    private string LabelOf(Uuid node) => Created is { } created && created.Id == node ? created.Type.DisplayName
        : copy.Find(node) is { } found ? NodeTree.LabelOf(found) : node.ToString();

    /// <summary>A property of that name anywhere in the description, for its display name.</summary>
    private PropertyInfo? AnyProperty(string name)
        => Described.Types.SelectMany(t => t.Properties.Concat(t.Actions.SelectMany(a => a.Arguments.Concat(a.Results)))).FirstOrDefault(p => p.Name == name);

    private static string ValueOf(JsonNode value, PropertyInfo property) => ValueText.Of(value.ToJsonString(Description.Json), property.ValueType);
}
