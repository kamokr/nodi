using System.Diagnostics;
using System.Net;
using static Nodi.Tests.Attempts;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What sign-in states about time, with hashes of 600 000 iterations as servers generate them. Each runs alone, because other tests would slow it down.</summary>
[TestClass]
public sealed class SignInTimingTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>L2: neither the answer nor its timing reveals why an attempt failed.</summary>
    [TestMethod, DoNotParallelize]
    public async Task Every_kind_of_attempt_takes_as_long_as_the_others()
    {
        var t = await RealAsync();
        await t.Do(null, s => { s.Set(Id("max"), Core.Enabled, false); s.Clear(Id("tom"), Core.Password); });
        (string Kind, string Login, string Password, bool SignsIn)[] kinds =
        [
            ("the right password", "olga", Passphrase, true),
            ("upper case in the login", "Olga", Passphrase, true),
            ("a wrong password", "olga", Wrong, false),
            ("a login that no account has", "nobody", Passphrase, false),
            ("a disabled account", "max", Passphrase, false),
            ("an account without a password", "tom", Passphrase, false),
        ];
        var times = kinds.Select(_ => new List<double>()).ToArray();
        var rounds = Machine.More(20);   // more on a slower machine, whose medians are less steady
        for (var round = 0; round <= rounds; round++)   // the first warms up
        {
            t.Time.Now += TimeSpan.FromMinutes(16);   // so that the failures of the last round no longer count for their logins (L5)
            for (var k = 0; k < kinds.Length; k++)   // interleaved, so that what slows the machine slows each kind equally
            {
                var address = IPAddress.Parse($"10.{round / 256}.{round % 256}.{k}");   // a new one each time, so that no count of an address throttles
                var watch = Stopwatch.StartNew();
                var signsIn = await SignsIn(t.Engine.SignInAsync(kinds[k].Login, kinds[k].Password, address));
                var elapsed = watch.Elapsed.TotalMilliseconds;
                Assert.AreEqual(kinds[k].SignsIn, signsIn, kinds[k].Kind);
                if (round > 0)
                    times[k].Add(elapsed);
            }
        }
        var medians = times.Select(Median).ToArray();
        TestContext.WriteLine(string.Join("\n", kinds.Select((k, i) => $"{k.Kind}: {medians[i]:F1} ms")));
        Assert.IsLessThanOrEqualTo(1.10, medians.Max() / medians.Min());
    }

    /// <summary>L6.</summary>
    [TestMethod, DoNotParallelize]
    public async Task At_most_two_passwords_are_hashed_at_a_time_those_from_known_addresses_first_and_while_100_wait_a_sign_in_is_refused_at_once()
    {
        var t = await RealAsync();
        var known = IPAddress.Parse("192.0.2.1");
        await t.Engine.SignInAsync("olga", Passphrase, known);
        t.Records.Clear();
        var hashing = t.Engine.SignIns.Hashing;
        var (done, watch) = (hashing.Done, Stopwatch.StartNew());
        var signIns = Enumerable.Range(0, 300).Select(i => i % 3 == 0 ? known : IPAddress.Parse($"10.1.{i / 256}.{i % 256}"))
            .Select(address => t.Engine.SignInAsync("olga", Passphrase, address)).ToList();
        if (hashing.Done != done)
            Assert.Inconclusive("A hash finished before the last sign-in was requested.");
        var atOnce = signIns.Select(s => s.IsCompleted).ToList();
        await Task.WhenAll(signIns.Select(async s => await SignsIn(s, "Nodi.Busy")));
        var waited = watch.Elapsed;

        Assert.AreEqual(2, hashing.MostAtOnce);
        for (var i = 0; i < 300; i++)
        {
            Assert.AreEqual(i >= 102, atOnce[i], $"sign-in {i}: 2 are hashed and 100 wait, and the others are refused at once");
            Assert.AreEqual(i < 102, signIns[i].IsCompletedSuccessfully, $"sign-in {i}");
        }
        var retryAfter = ((Refused)signIns[^1].Exception!.InnerException!).RetryAfter!.Value;
        TestContext.WriteLine($"The last of those that waited finished after {waited.TotalSeconds:F1} s; those refused were told to try again after {retryAfter.TotalSeconds:F1} s");
        Assert.IsInRange(waited / Machine.More(2.0), waited * Machine.More(2.0), retryAfter, "about when the waiting ones finish");

        var fromKnown = t.Records.Select(r => r.Address.Equals(known)).ToList();
        Assert.HasCount(102, fromKnown);
        Assert.IsLessThanOrEqualTo(2, fromKnown.Take(fromKnown.LastIndexOf(true)).Count(k => !k),
            "those from a known address were hashed before the others that waited, except for one of the first two and one at the turn");
    }

    /// <summary>L1 and L3: a hash takes 68 ms, a sign-in costs a hash, and a token is verified in 2 µs.</summary>
    [TestMethod, DoNotParallelize]
    public async Task A_hash_a_sign_in_and_a_check_of_a_token_take_the_time_that_the_document_states()
    {
        var t = await RealAsync();
        var address = IPAddress.Parse("192.0.2.1");
        var token = (await t.Engine.SignInAsync("olga", Passphrase, address)).Token;   // warms up

        var hash = Median(Enumerable.Range(0, 5).Select(_ => Time(() => Passwords.Hash(Passphrase))));
        List<double> signIns = [];
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            await t.Engine.SignInAsync("olga", Passphrase, address);
            signIns.Add(watch.Elapsed.TotalMilliseconds);
        }
        var (olga, checks) = (Id("olga"), 100_000);
        var check = Enumerable.Range(0, 2).Select(_ => Time(() =>   // the first warms up
        {
            for (var i = 0; i < checks; i++)
            {
                if (t.Engine.AccountOf(token) != olga)
                    Assert.Fail("The token is not valid.");
            }
        }) * 1000 / checks).Last();

        TestContext.WriteLine($"A hash {hash:F1} ms, a sign-in {Median(signIns):F1} ms (the document: 68 ms); a check of a token {check:F2} µs (the document: 2 µs)");
        Assert.IsLessThan(Machine.More(68.0 * 3), hash);
        Assert.IsLessThan(Machine.More(68.0 * 3), Median(signIns));
        Assert.IsLessThan(Machine.More(2.0 * 3), check);
    }

    /// <summary>A test server whose hashes, including olga's and max's, have as many iterations as a real server's.</summary>
    private static async Task<TestServer> RealAsync()
    {
        var t = await StartAsync(signIn: new());
        await t.Do(null, s =>
        {
            foreach (var account in new[] { "olga", "max" })
                s.Set(Id(account), Core.Password, Passwords.Hash(Passphrase));
        });
        return t;
    }

    /// <returns>In milliseconds.</returns>
    private static double Time(Action work)
    {
        var watch = Stopwatch.StartNew();
        work();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }
}

/// <summary>What the tests of sign-in share.</summary>
internal static class Attempts
{
    public const string Wrong = "wrong horse battery staple";

    /// <returns>Whether it signed in; false: it was refused with <paramref name="refusal"/>.</returns>
    public static async Task<bool> SignsIn(Task<SignedIn> attempt, string refusal = "Nodi.NotSignedIn")
    {
        try
        {
            await attempt;
            return true;
        }
        catch (Refused refused) when (refused.Name == refusal)
        {
            return false;
        }
    }

    public static async Task NotSignedIn(Task<SignedIn> attempt) => Assert.IsFalse(await SignsIn(attempt));

    /// <summary>Throttled by a count: at once, without a hash.</summary>
    /// <returns>When to try again.</returns>
    public static async Task<TimeSpan> Throttled(TestServer t, Func<Task> attempt)
    {
        var hashed = t.Engine.SignIns.Hashing.Done;
        var task = attempt();
        Assert.IsTrue(task.IsCompleted, "answered at once");
        var refused = await Assert.ThrowsExactlyAsync<Refused>(() => task);
        Assert.AreEqual(("Nodi.Throttled", Why.NotNow), (refused.Name, refused.Why));
        Assert.AreEqual(hashed, t.Engine.SignIns.Hashing.Done, "no password was hashed");
        return refused.RetryAfter!.Value;
    }
}
