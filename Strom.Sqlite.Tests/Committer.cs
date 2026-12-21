namespace Strom.Tests;

/// <summary>The server that the crash test runs in another process, and kills at random moments. It commits continuously, and writes a line for each commit whose answer arrived.</summary>
internal static class Committer
{
    public static readonly Property<int> Count = new("K.Count") { Min = 0 };
    public static readonly Property<Secret> Hidden = new("K.Hidden");
    public static readonly Signal Ticked = new("K.Ticked", Permission.Anyone);
    public static readonly NodeType Counter = new("K.Counter") { Under = () => [Core.Root], Manage = Permission.Nobody, Properties = [Count, Hidden], Signals = [Ticked] };
    public static readonly Module Module = new("K") { Types = [Counter] };

    /// <summary>Each commit writes the same count to all of them, and a secret to the first one as well.</summary>
    public static readonly Uuid[] Counters = [.. Enumerable.Range(1, 5).Select(i => TestServer.Id($"counter {i}"))];

    public static async Task<int> RunAsync(string path, byte[] key)
    {
        await using var store = await SqliteStore.OpenAsync(path, [key]);
        var engine = await new Server(store) { SignIn = TestServer.Quick }.Load(Module).StartAsync();
        if (engine.Read().Find(Counters[0]) is null)
            await engine.DoAsync(Create);
        var count = engine.Read().Get(Counters[0]).Get(Count);
        Console.WriteLine($"started {engine.Sequence} {count};");
        for (var random = new Random(); ;)
        {
            var next = count + 1;
            if (random.Next(10) == 0)
            {
                try
                {
                    await engine.DoAsync(s => Set(s, next, -1));
                }
                catch (Refused)
                {
                    Console.WriteLine($"refused {next};");
                }
                continue;
            }
            var number = await engine.DoAsync(s => Set(s, next, next));
            count = next;
            Console.WriteLine($"kept {number} {count};");
        }
    }

    public static void Create(Scope s)
    {
        foreach (var id in Counters)
            s.Create(Counter, Core.RootId, v => v.Set(Count, 0), id);
    }

    /// <param name="last">What the last counter gets.</param>
    public static void Set(Scope s, int count, int last, string secret = "secret")
    {
        foreach (var id in Counters)
            s.Set(id, Count, id == Counters[^1] ? last : count);
        s.Set(Counters[0], Hidden, new Secret($"{secret} {count}"));
    }
}
