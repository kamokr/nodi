namespace Nodi.Tests;

/// <summary>The server that the crash test of files runs in another process, and kills at random moments. It uploads files, and commits what names, shares, replaces and removes them.</summary>
internal static class Filer
{
    /// <summary>Ambits hold the files, in the property and the map of <see cref="Papers"/>.</summary>
    public static readonly Uuid[] Sites = [.. Enumerable.Range(1, 4).Select(i => TestServer.Id($"site {i}"))];

    public static void LoadInto(Server server) => Cctv.LoadInto(server).Load(Papers.Module).Handle(Papers.Install, _ => Task.CompletedTask);

    /// <summary>What a file of this size consists of.</summary>
    public static byte[] Content(long size) => [.. Enumerable.Range(0, (int)size).Select(i => (byte)(size + 7 * i))];

    public static Task<FileRef> UploadAsync(Engine engine, Uuid site, Valued<FileRef> property, int size, string account = "boss")
        => engine.UploadAsync(TestServer.Id(account), FilePlace.Of(site, property), "a.png", "image/png", size, new MemoryStream(Content(size)));

    /// <summary>For the account that uploads, because an uploaded file is there only for it (B5).</summary>
    public static Task<long> CommitAsync(Engine engine, Action<Scope> work) => engine.DoAsync(work, TestServer.Id("boss"));

    public static void Fill(Scope s)
    {
        if (s.Find(TestServer.Id("boss")) is null)
            TestServer.AddAccount(s, "root", "admins", "boss", ["root"], "*");
        foreach (var site in Sites.Where(id => s.Find(id) is null))   // a kill can come between a delete and the next creation
            s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Site"), site);
    }

    public static async Task<int> RunAsync(string path, byte[] key)
    {
        await using var server = await FileServer.StartAsync(path, [key], setup: LoadInto);
        var engine = server.Engine;
        await engine.DoAsync(Fill);
        Console.WriteLine("started;");
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            for (var random = new Random(); ;)
            {
                try
                {
                    Console.WriteLine($"stored {await ChangeAsync(engine, random)};");
                }
                catch (Refused)   // what another one has changed at the same time
                {
                }
            }
        })));
        return 0;
    }

    /// <summary>One change of what names files, at random.</summary>
    /// <returns>The number of the commit.</returns>
    public static async Task<long> ChangeAsync(Engine engine, Random random)
    {
        var (site, other, key) = (Randomly.Pick(random, Sites), Randomly.Pick(random, Sites), $"{random.Next(4)}");
        switch (random.Next(10))
        {
            case < 4:
            {
                var picture = await UploadAsync(engine, site, Papers.Pictures, random.Next(1_000));
                return await CommitAsync(engine, s => s.Put(site, Papers.Pictures, key, picture));
            }
            case < 6:
            {
                var plan = await UploadAsync(engine, site, Papers.FloorPlan, random.Next(300_000));
                return await CommitAsync(engine, s => s.Set(site, Papers.FloorPlan, plan));
            }
            case 6:   // which no commit uses
                await UploadAsync(engine, site, Papers.FloorPlan, random.Next(100_000));
                return engine.Sequence;
            case 7:   // the file of one is in the other too
                return await CommitAsync(engine, s => s.Set(other, Papers.Private, s.Get(site).Get(Papers.FloorPlan)));
            case 8:
                return await CommitAsync(engine, s => { s.Remove(site, Papers.Pictures, key); s.Clear(other, Papers.Private); });
            default:
                await CommitAsync(engine, s => s.Delete(site));
                return await CommitAsync(engine, s => s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Site"), site));
        }
    }
}
