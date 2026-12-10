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
    private static double Computing(Engine engine)
    {
        var best = double.MaxValue;
        for (var round = 0; round < 4; round++)
        {
            var follower = engine.Follow(Id("boss"));
            var watch = Stopwatch.StartNew();
            Assert.IsNotNull(follower.Next());
            if (round > 0)
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return best;
    }

    /// <summary>The first message through the Gateway: its facts, and its size as JSON and on the connection, compressed, with the answer to <c>hello</c> before it.</summary>
    private static async Task<(int Facts, int Json, long Wire)> FirstMessageAsync(GatewayHost host, TestServer test)
    {
        await using var proxy = new Proxy(host.Port);
        await using var boss = await RawClient.ConnectAsync(host, proxy.Port, compression: true);
        var before = proxy.FromServer;
        await boss.SendAsync($$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{await test.Token("boss")}}"}""");
        Assert.IsTrue((await boss.ReceiveAsync())!.Value.TryGetProperty("account", out _));
        var change = (await boss.ReceiveAsync())!.Value;
        Assert.AreEqual("change", change.GetProperty("op").GetString(), "the first change message comes after the answer to hello (G5)");
        return (change.GetProperty("facts").GetArrayLength(), boss.LastSize, proxy.FromServer - before);
    }

    private static void Near(double stated, double measured, string what)
    {
        Console.WriteLine($"{what}: {measured:N0}, stated {stated:N0}");
        Assert.IsLessThanOrEqualTo(0.15 * stated, Math.Abs(measured - stated), $"{what}: {measured:N0} is not within 15 % of {stated:N0}");
    }

    [TestMethod]
    public async Task The_first_message_in_the_example_world_is_as_large_and_takes_as_long_as_the_document_states()
    {
        var test = await W.StartAsync();
        var time = Computing(test.Engine);
        Console.WriteLine($"computed in {time:F0} ms");

        await using var host = await GatewayHost.StartAsync(test.Engine);
        var all = await FirstMessageAsync(host, test);
        Near(110_000, all.Facts, "facts of everything");
        Near(6.5e6, all.Json, "bytes of everything");
        Near(0.76e6, all.Wire, "bytes of everything on the connection");
        Assert.IsLessThanOrEqualTo(3 * 330, time, "the first message of everything");

        // a client searches its copy, which finds what the kernel finds in the view
        await using var boss = await StromClient.ConnectAsync(host.Server(test.Engine), await test.Token("boss"));
        var view = test.Engine.Read(Id("boss"));
        Assert.AreEqual((20_000, 1_000), (boss.Copy.OfType(W.Channel).Count(), boss.Copy.OfType(W.Recorder).Count()));
        CollectionAssert.AreEquivalent(view.Where(Core.Name, "Channel 1").Select(n => n.Id).ToList(), boss.Copy.Where(Core.Name, "Channel 1").Select(n => n.Id).ToList());
        Assert.AreEqual(1_000, boss.Copy.Where(Core.Name, "Channel 1").Count(), "the channels of that name");
    }
}
