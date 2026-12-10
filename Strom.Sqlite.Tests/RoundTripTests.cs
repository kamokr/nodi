using static Strom.Tests.FileServer;
using static Strom.Tests.Randomly;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>P3 and P5: what is stored is what the server starts with again.</summary>
[TestClass]
public sealed class RoundTripTests
{
    [TestMethod]
    public async Task After_random_commits_of_every_shape_the_world_that_a_server_starts_with_is_the_one_before_but_for_Memory()
    {
        using var folder = new Folder();
        var (path, keys, random) = (folder.File("strom.db"), new[] { NewKey() }, new Random(11));
        HashSet<string> before;
        await using (var server = await StartAsync(path, keys, fill: true))
        {
            var kept = 0;
            for (var i = 0; i < 400; i++)
            {
                var reader = server.Engine.Read();
                var account = random.Next(4) == 0 ? Pick(random, Accounts(reader).Order()) : (Uuid?)null;
                kept += await Try(server.Engine, account, s =>
                {
                    Writes(random, reader, s);   // values, nothing, deletes, elements put and removed
                    if (random.Next(3) == 0)
                        Secret(random, reader, s);
                }) ? 1 : 0;
            }
            Assert.IsGreaterThan(150, kept);
            before = World(server.Engine);
        }

        await using (var server = await StartAsync(path, keys))
        {
            var after = World(server.Engine);
            Assert.IsTrue(before.SetEquals(after), Difference(before, after));
        }
    }

    private static void Secret(Random random, Reader reader, Scope s)
    {
        var (recorder, account) = (Pick(random, reader.OfType(Cctv.Recorder).Select(n => n.Id).Order()), Pick(random, Accounts(reader).Order()));
        switch (random.Next(4))
        {
            case 0: s.Set(recorder, Cctv.Password, new Secret($"secret {random.Next()}")); break;
            case 1: s.Clear(recorder, Cctv.Password); break;
            case 2: s.Set(account, Core.Password, new Secret($"secret {random.Next()}")); break;
            default: s.Clear(account, Core.Password); break;
        }
    }

    /// <summary>Every fact, including those of what is not there and those that hold nothing, except what is <c>Memory</c>.</summary>
    private static HashSet<string> World(Engine engine)
    {
        var memory = engine.Read().OfType(Cctv.Session).Select(n => n.Id).ToHashSet();
        return [.. engine.Read().World.Nodes.Where(n => !memory.Contains(n.Key)).SelectMany(n => n.Value.All
            .Where(f => f.Property != Cctv.State.Name && f.Property != Cctv.Recording.Name)
            .Select(f => $"{NameOf(n.Key)} {f.Property} {(f.Key.IsNone ? "" : f.Key.ToString())} {f.Held.ToJson()}"))];
    }
}
