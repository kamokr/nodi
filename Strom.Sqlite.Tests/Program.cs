namespace Strom.Tests;

/// <summary>The tests run in the test host. Run on its own, the assembly is the server that the crash test kills.</summary>
internal static class Program
{
    public static Task<int> Main(string[] args) => args is ["commit", var path, var key] ? Committer.RunAsync(path, Convert.FromHexString(key)) : Task.FromResult(0);
}
