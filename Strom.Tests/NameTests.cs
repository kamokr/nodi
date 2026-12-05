using System.Text.RegularExpressions;

namespace Strom.Tests;

/// <summary>How names are made (W1 and W3 of the document on values and names).</summary>
[TestClass]
public sealed class NameTests
{
    /// <summary>The expression under W3, as the document has it.</summary>
    private static readonly Regex Written = new(@"\A[A-Z][A-Za-z0-9]*(\.[A-Z][A-Za-z0-9]*)*\z");

    [TestMethod]
    public void The_kernel_takes_exactly_the_names_made_as_W1_says_which_the_expression_under_W3_accepts()
    {
        foreach (var name in new[] { "Cctv", "Cctv.Host", "Cctv.IPAddress", "Cctv.Port2", "Strom.May", "A.B.C" })
            Assert.IsTrue(Names.IsValid(name), name);
        foreach (var name in new[] { "", "cctv", "Cctv.host", "Cctv.2Way", "Cctv..Host", "Cctv.", ".Cctv", "Cctv.Höst", "Cctv.Host\n", "Cctv Host", "Cctv.Host_Name", "Cctv-Host" })
            Assert.IsFalse(Names.IsValid(name), name);

        var random = new Random(1);
        const string characters = "ABCZABCZabcz019...._ -é";
        for (var i = 0; i < 100_000; i++)
        {
            var name = new string([.. Enumerable.Range(0, random.Next(10)).Select(_ => characters[random.Next(characters.Length)])]);
            Assert.AreEqual(IsMadeAsW1Says(name), Names.IsValid(name), name);
            Assert.AreEqual(Written.IsMatch(name), Names.IsValid(name), name);
        }
    }

    /// <summary>W1 in words: parts with dots between them, each of ASCII letters and digits, starting with a capital.</summary>
    private static bool IsMadeAsW1Says(string name)
        => name.Split('.').All(part => part.Length > 0 && char.IsAsciiLetterUpper(part[0]) && part.All(char.IsAsciiLetterOrDigit));
}
