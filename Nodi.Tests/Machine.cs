using System.Globalization;

namespace Nodi.Tests;

/// <summary>
/// How many times slower than the test machine the machine that runs the tests may be: the environment variable <c>NODI_TIME_FACTOR</c>,
/// such as 5 on CI, and 1 where it is not set. A test that depends on the machine's speed gives it that many times more time: it waits longer,
/// lets what must still be running run longer, takes more samples, and allows more on top of the times that the documents state. What it checks stays the same.
/// </summary>
internal static class Machine
{
    public static double TimeFactor { get; } = Read();

    public static TimeSpan More(TimeSpan time) => time * TimeFactor;

    public static int More(int amount) => (int)Math.Ceiling(amount * TimeFactor);

    public static double More(double amount) => amount * TimeFactor;

    private static double Read()
    {
        var text = Environment.GetEnvironmentVariable("NODI_TIME_FACTOR");
        if (text is null)
            return 1;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) || !(factor >= 1) || double.IsInfinity(factor))
            throw new InvalidOperationException($"NODI_TIME_FACTOR is \"{text}\": it must be a number of at least 1.");
        return factor;
    }
}
