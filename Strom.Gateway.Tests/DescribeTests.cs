using System.Collections.Concurrent;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>The operation <c>describe</c> (T1 and T5 of the document on type descriptions).</summary>
[TestClass]
public sealed class DescribeTests
{
    [TestMethod]
    public async Task Every_account_receives_the_same_description_whatever_it_may_do_and_whenever_it_asks()
    {
        var records = new ConcurrentQueue<RequestRecord>();
        var test = await TestServer.StartAsync();
        await test.Do(null, s => AddAccount(s, "root", "nobody", "nina", ["root"]));   // a role without permissions
        await using var host = await GatewayHost.StartAsync(test.Engine, new() { TrustedProxies = GatewayHost.Loopback, Recorded = records.Enqueue });
        var description = test.Engine.Schema.ToJson();
        foreach (var (name, role, permission) in new[] { ("nina", "nobody", "*"), ("olga", "operator", Cctv.Management.Name), ("boss", "super", "*") })
        {
            await using var client = await RawClient.HelloAsync(host, await test.Token(name));
            await Receives(1);
            await test.Do(null, s =>
            {
                if (name == "boss")
                    s.Put(Id(role), Core.Permissions, Cctv.LiveView.Name, true);
                else
                    s.Put(Id(role), Core.Permissions, permission, true);
            });
            await Receives(2);

            async Task Receives(long id)
            {
                var answer = await client.AskAsync($$$"""{"id": {{{id}}}, "op": "describe"}""");
                CollectionAssert.AreEqual(new[] { "id", "description" }, answer.EnumerateObject().Select(f => f.Name).ToList(), $"{name}: {answer}");
                Assert.AreEqual(description, answer.GetProperty("description").GetRawText(), name);
            }
        }
        Assert.IsEmpty(records, "describe is recorded");
    }

    [TestMethod]
    public async Task It_has_no_fields_and_comes_after_hello()
    {
        var test = await TestServer.StartAsync();
        await using var host = await GatewayHost.StartAsync(test.Engine);
        await using (var early = await RawClient.ConnectAsync(host))
            Assert.AreEqual("malformed Strom.Malformed", (await early.AskAsync("""{"id": 1, "op": "describe"}""")).Refusal());
        await using var client = await RawClient.HelloAsync(host, await test.Token("boss"));
        Assert.AreEqual("malformed Strom.Malformed", (await client.AskAsync("""{"id": 1, "op": "describe", "types": ["Cctv.Recorder"]}""")).Refusal());
    }
}
