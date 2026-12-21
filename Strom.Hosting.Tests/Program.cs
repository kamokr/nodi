using Strom.Tests;

[assembly: DoNotParallelize]

/// <summary>Run on its own, the assembly is a server: in a folder that has been set up, or as the Windows service that Check-WindowsService.ps1 installs.</summary>
internal static class Program
{
    public static Task Main(string[] args) => args switch
    {
        ["run", var folder] => StopTests.RunAsync(folder),
        ["service", var folder] => StopTests.RunAsServiceAsync(folder),
        _ => Task.CompletedTask,
    };
}
