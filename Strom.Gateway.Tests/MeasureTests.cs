using System.Diagnostics;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The module of the core's example world, in which a site has 1 000 recorders of 20 channels each.</summary>
internal static class W
{
    public static readonly Permission LiveView = new("W.LiveView"), DeviceInfo = new("W.DeviceInfo");
    public static readonly Permission Management = new("W.Management", LiveView, DeviceInfo);
    public static readonly Property<string> State = new("W.State") { Read = Permission.Anyone, Write = Permission.Nobody, Memory = true, Initial = "Unknown" };
    public static readonly Property<string> Host = new("W.Host") { Required = true, MaxLength = 255 };
    public static readonly Property<int> Port = new("W.Port") { Initial = 8000, Min = 1, Max = 65535 };
    public static readonly Property<string> Username = new("W.Username") { Read = Management };
    public static readonly Property<Secret> Password = new("W.Password") { Read = Management };
    public static readonly Property<string> Firmware = new("W.Firmware") { Write = Permission.Nobody };

    public static readonly NodeType Recorder = new("W.Recorder")
    {
        Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Management,
        Properties = [Core.Name, Core.Tags, State, Host, Port, Username, Password, Firmware],
    };

    public static readonly NodeType Channel = new("W.Channel") { Under = () => [Recorder], Read = LiveView, Manage = Management, Properties = [Core.Name, Core.Tags, State] };
    public static readonly Module Module = new("W") { Permissions = [LiveView, DeviceInfo, Management], Types = [Recorder, Channel] };

    /// <summary>The site, its 1 000 recorders and their 20 000 channels, and an account that may do everything.</summary>
    public static async Task<TestServer> StartAsync()
    {
        var test = await StartEmptyAsync(s => s.Load(Module));
        await test.Do(null, s =>
        {
            s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Site"), Id("site"));
            AddAccount(s, "root", "admins", "boss", ["root"], "*");
        });
        for (var r = 0; r < 1000; r += 50)
        {
            var from = r;
            await test.Do(null, s =>
            {
                for (var i = from; i < from + 50; i++)
                {
                    var host = $"10.0.{i / 256}.{i % 256}";
                    var recorder = s.Create(Recorder, Id("site"), v => v.Set(Core.Name, $"Recorder {host}").Set(Host, host).Set(Username, "admin").Set(Password, new Secret("device")));
                    for (var c = 0; c < 20; c++)
                        s.Create(Channel, recorder, v => v.Set(Core.Name, $"Channel {c + 1}"));
                }
            });
        }
        return test;
    }
}

/// <summary>G6 and G11: what a first message costs, as the document states it.</summary>
[TestClass]
public sealed class MeasureTests
{
    /// <summary>How long the follower takes to compute the first message, at best of three, after one to warm up.</summary>
    private static double Computing(Engine engine, Part part)
    {
        var best = double.MaxValue;
        for (var round = 0; round < 4; round++)
        {
            var follower = engine.Follow(Id("boss"), part);
            var watch = Stopwatch.StartNew();
            Assert.IsNotNull(follower.Next());
            if (round > 0)
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return best;
    }

    /// <summary>The first message through the Gateway: its facts, and its size as JSON and on the connection, compressed, with the answer that follows it.</summary>
    private static async Task<(int Facts, int Json, long Wire)> FirstMessageAsync(GatewayHost host, TestServer test, string part)
    {
        await using var proxy = new Proxy(host.Port);
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"), proxy.Port, compression: true);
        var before = proxy.FromServer;
        await boss.SendAsync($$$"""{"id": 1, "op": "follow", "parts": [{{{part}}}]}""");
        var change = (await boss.ReceiveAsync())!.Value;
        Assert.AreEqual("change", change.GetProperty("op").GetString(), "the change message comes before the answer (G8)");
        var json = boss.LastSize;
        Assert.IsTrue((await boss.ReceiveAsync())!.Value.TryGetProperty("sequence", out _));
        return (change.GetProperty("facts").GetArrayLength(), json, proxy.FromServer - before);
    }

    private static void Near(double stated, double measured, string what)
    {
        Console.WriteLine($"{what}: {measured:N0}, stated {stated:N0}");
        Assert.IsLessThanOrEqualTo(0.15 * stated, Math.Abs(measured - stated), $"{what}: {measured:N0} is not within 15 % of {stated:N0}");
    }

    [TestMethod]
    public async Task First_messages_in_the_example_world_are_as_large_and_take_as_long_as_the_document_states()
    {
        var test = await W.StartAsync();
        var everything = new Part(Core.RootId);
        var recorders = new Part(Id("site")) { Depth = 1, Properties = [Core.Name, W.State] };
        var (allTime, siteTime) = (Computing(test.Engine, everything), Computing(test.Engine, recorders));
        Console.WriteLine($"computed in {allTime:F0} ms and {siteTime:F0} ms");

        await using var host = await GatewayHost.StartAsync(test.Engine);
        var all = await FirstMessageAsync(host, test, $$$"""{"node": "{{{Core.RootId}}}"}""");
        Near(110_000, all.Facts, "facts of everything");
        Near(6.5e6, all.Json, "bytes of everything");
        Near(0.76e6, all.Wire, "bytes of everything on the connection");
        var site = await FirstMessageAsync(host, test, $$$"""{"node": "{{{Id("site")}}}", "depth": 1, "properties": ["Strom.Name", "W.State"]}""");
        Near(6_000, site.Facts, "facts of the recorders");
        Near(0.37e6, site.Json, "bytes of the recorders");
        Near(40e3, site.Wire, "bytes of the recorders on the connection");

        Assert.IsLessThanOrEqualTo(3 * 330, allTime, "the first message of everything");
        Assert.IsLessThanOrEqualTo(3 * 30, siteTime, "the first message of the recorders");

        // searches in it: of the 20 000 channels, the first 10 000 come, with more
        await using var boss = await RawClient.HelloAsync(host, await test.Token("boss"));
        var channels = await boss.AskAsync("""{"id": 1, "op": "search", "type": "W.Channel"}""");
        var found = channels.GetProperty("nodes").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.AreEqual((10_000, 10_000, true), (found.Count, found.Distinct().Count(), channels.GetProperty("more").GetBoolean()));
        CollectionAssert.AreEqual(found.Order(StringComparer.Ordinal).ToList(), found, "in the order of their ids");
        var everyRecorder = await boss.AskAsync("""{"id": 2, "op": "search", "type": "W.Recorder"}""");
        Assert.AreEqual((1000, false), (everyRecorder.GetProperty("nodes").GetArrayLength(), everyRecorder.GetProperty("more").GetBoolean()));
        var named = await boss.AskAsync("""{"id": 3, "op": "search", "property": "Strom.Name", "value": "Channel 1", "type": "W.Channel"}""");
        Assert.AreEqual(1000, named.GetProperty("nodes").GetArrayLength(), "the channels of that name");
        named = await boss.AskAsync("""{"id": 4, "op": "search", "property": "Strom.Name", "value": "Channel 1", "type": "W.Recorder"}""");
        Assert.AreEqual(0, named.GetProperty("nodes").GetArrayLength(), "no recorder has that name");
    }
}
