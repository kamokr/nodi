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

    /// <summary>A server that makes the records of requests and sign-ins continuously, between commits, and writes a line for each request.</summary>
    /// <param name="first">The number of the first one.</param>
    public static async Task<int> RecordAsync(string path, byte[] key, int first)
    {
        await using var store = await SqliteStore.OpenAsync(path, [key]);
        var engine = await new Server(store) { SignIn = TestServer.Quick }.Load(Module).StartAsync();
        if (engine.Read().Find(Counters[0]) is null)
            await engine.DoAsync(Create);
        Console.WriteLine("started;");
        var random = new Random();
        for (var number = first; ; number++)
        {
            store.Add(LogWritingTests.Request(number, DateTimeOffset.UtcNow));
            Console.WriteLine($"made {number} {DateTimeOffset.UtcNow.Ticks};");
            store.Add(new SignInRecord(DateTimeOffset.UtcNow, System.Net.IPAddress.Loopback, null, null, SignInOutcome.NoSuchLogin));
            if (random.Next(20) == 0)
                await engine.DoAsync(s => s.Set(Counters[0], Count, number % 1000));
            if (random.Next(4) == 0)
                await Task.Delay(random.Next(1, 20));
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
