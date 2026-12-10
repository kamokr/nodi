using System.Text.RegularExpressions;

namespace Strom;

/// <summary>The names of declarations: parts of letters and digits, each starting with a capital letter, separated by dots. The first part is the module's name.</summary>
internal static partial class Names
{
    public static bool IsValid(string name) => Name.IsMatch(name);

    /// <summary>Whether it is the module's name, or starts with it and a dot.</summary>
    public static bool IsOf(string name, string module)
        => name.StartsWith(module, StringComparison.Ordinal) && (name.Length == module.Length || name[module.Length] == '.');

    /// <summary>Whether it is formed like a name and starts with the name of one of the modules and a dot: the name of a refusal (W3).</summary>
    public static bool IsOfOneOf(string name, IEnumerable<Module> modules)
        => IsValid(name) && modules.Any(m => name.StartsWith(m.Name + ".", StringComparison.Ordinal));

    /// <summary>English text derived from the last part: <c>Cctv.LiveView</c> is "Live view", <c>Cctv.IPAddress</c> is "IP address".</summary>
    public static string Display(string name)
    {
        var words = Word.Matches(name[(name.LastIndexOf('.') + 1)..]).Select((w, i) => i == 0 || IsAcronym(w.Value) ? w.Value : w.Value.ToLowerInvariant());
        return string.Join(' ', words);

        static bool IsAcronym(string word) => word.Length > 1 && word.All(char.IsAsciiLetterUpper);
    }

    [GeneratedRegex(@"\A[A-Z][A-Za-z0-9]*(\.[A-Z][A-Za-z0-9]*)*\z")]
    private static partial Regex Name { get; }

    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex Word { get; }
}
