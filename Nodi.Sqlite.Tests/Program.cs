namespace Nodi.Tests;

/// <summary>The tests run in the test host. Run on its own, the assembly is a server that the crash tests kill.</summary>
internal static class Program
{
    public static Task<int> Main(string[] args) => args switch
    {
        ["commit", var path, var key] => Committer.RunAsync(path, Convert.FromHexString(key)),
        ["record", var path, var key, var first] => Committer.RecordAsync(path, Convert.FromHexString(key), int.Parse(first)),
        ["file", var path, var key] => Filer.RunAsync(path, Convert.FromHexString(key)),
        _ => Task.FromResult(0),
    };
}
