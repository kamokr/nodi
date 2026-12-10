using System.Net;
using static Strom.Tests.Attempts;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>L5: the counts of failures, with a clock that the tests move.</summary>
[TestClass]
public sealed class ThrottlingTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    /// <summary>The first row of L5's table, and what a throttled attempt is.</summary>
    [TestMethod]
    public async Task A_login_and_an_address_are_refused_after_5_failures_in_a_row_for_a_second_that_doubles_up_to_15_minutes()
    {
        var t = await StartAsync();
        for (var i = 0; i < 5; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong));
        for (var further = 0; further < 12; further++)
        {
            var period = TimeSpan.FromSeconds(Math.Min(1 << further, 900));
            Assert.AreEqual(period, await Throttled(t, () => t.SignInAsync("olga")), "the right password too");
            t.Time.Now += period - Tick;
            Assert.AreEqual(Tick, await Throttled(t, () => t.SignInAsync("Olga")), "the login converted to lower case; and the throttled attempt before was not counted");
            if (further == 0)
            {
                await t.SignInAsync("olga", address: "192.0.2.2");   // the login from another address
                await t.SignInAsync("ada");                          // another login from the address
            }
            t.Time.Now += Tick;
            await NotSignedIn(t.SignInAsync("olga", Wrong));
        }

        t.Time.Now += TimeSpan.FromMinutes(15);
        await t.SignInAsync("olga");
        await FailsFiveTimesAndIsRefusedForASecond(t);
        t.Time.Now += TimeSpan.FromHours(24);
        await NotSignedIn(t.SignInAsync("olga", Wrong));
        await NotSignedIn(t.SignInAsync("olga", Wrong));   // not throttled: the count was reset
    }

    [TestMethod]
    public async Task An_address_is_refused_with_20_failures_within_15_minutes_over_the_logins_that_it_is_not_known_for()
    {
        var t = await StartAsync();
        const string at = "192.0.2.9";
        await t.SignInAsync("ada", address: at);
        var start = t.Time.Now;
        for (var i = 0; i < 20; i++)
            await NotSignedIn(t.SignInAsync($"nobody{i}", Wrong, at));
        for (var further = 0; further < 4; further++)
        {
            var period = TimeSpan.FromSeconds(1 << further);
            Assert.AreEqual(period, await Throttled(t, () => t.SignInAsync("olga", address: at)));
            await t.SignInAsync("ada", address: at);   // known: not throttled, and a success changes nothing
            Assert.AreEqual(period, await Throttled(t, () => t.SignInAsync("olga", address: at)));
            t.Time.Now += period;
            await NotSignedIn(t.SignInAsync($"other{further}", Wrong, at));
        }

        t.Time.Now = start + TimeSpan.FromMinutes(15);   // the first 20 are older than 15 minutes, and 4 are left
        for (var i = 0; i < 15; i++)
            await NotSignedIn(t.SignInAsync($"later{i}", Wrong, at));
        await NotSignedIn(t.SignInAsync("last", Wrong, at));
        Assert.AreEqual(TimeSpan.FromSeconds(1), await Throttled(t, () => t.SignInAsync("olga", address: at)));
    }

    [TestMethod]
    public async Task A_login_is_refused_with_50_failures_within_15_minutes_from_the_addresses_not_known_for_it()
    {
        var t = await StartAsync();
        await t.SignInAsync("olga", address: "192.0.2.1");
        await t.SignInAsync("olga", address: "192.0.2.2");
        t.Time.Now += TimeSpan.FromDays(30) - TimeSpan.FromSeconds(30);
        for (var i = 0; i < 45; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong, $"10.2.0.{i}"));
        for (var i = 0; i < 5; i++)   // the last of which makes the count of this address throttle for a second too
            await NotSignedIn(t.SignInAsync("olga", Wrong, "10.2.0.99"));

        Assert.AreEqual(TimeSpan.FromMinutes(1), await Throttled(t, () => t.SignInAsync("olga", address: "10.2.1.0")));
        Assert.AreEqual(TimeSpan.FromMinutes(1), await Throttled(t, () => t.SignInAsync("olga", address: "10.2.0.99")), "until both counts stop throttling");
        await t.SignInAsync("olga", address: "192.0.2.1");   // known within the last 30 days
        await t.SignInAsync("ada", address: "10.2.0.0");     // another login
        t.Time.Now += TimeSpan.FromSeconds(30);
        Assert.AreEqual(TimeSpan.FromSeconds(30), await Throttled(t, () => t.SignInAsync("olga", address: "192.0.2.2")), "30 days after it signed in from there");
        t.Time.Now += TimeSpan.FromSeconds(30);
        await NotSignedIn(t.SignInAsync("olga", Wrong, "10.2.1.0"));
        Assert.AreEqual(TimeSpan.FromMinutes(1), await Throttled(t, () => t.SignInAsync("olga", address: "10.2.1.1")));

        t.Time.Now += TimeSpan.FromMinutes(15);
        for (var i = 0; i < 49; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong, $"10.3.0.{i}"));
        await NotSignedIn(t.SignInAsync("olga", Wrong, "10.3.1.0"));
        Assert.AreEqual(TimeSpan.FromMinutes(1), await Throttled(t, () => t.SignInAsync("olga", address: "10.3.1.1")));
    }

    [TestMethod]
    public async Task An_IPv6_address_counts_by_its_first_64_bits_and_an_IPv4_address_mapped_to_IPv6_as_IPv4()
    {
        var t = await StartAsync();
        for (var i = 1; i <= 5; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong, $"2001:db8::{i}"));
        await Throttled(t, () => t.SignInAsync("olga", address: "2001:db8::ffff:1"));
        await t.SignInAsync("olga", address: "2001:db8:0:1::1");

        for (var i = 0; i < 5; i++)
            await NotSignedIn(t.SignInAsync("ada", Wrong, "192.0.2.7"));
        await Throttled(t, () => t.SignInAsync("ada", address: "::ffff:192.0.2.7"));
    }

    [TestMethod]
    public async Task Wrong_current_passwords_are_counted_for_the_account_and_sign_in_goes_on()
    {
        var t = await StartAsync();
        var current = Passphrase;
        for (var i = 0; i < 5; i++)
            Assert.AreEqual("Strom.WrongPassword", (await Fails(Why.Forbidden, () => Change(Wrong))).Name);
        Assert.AreEqual(TimeSpan.FromSeconds(1), await Throttled(t, () => Change(current)));
        await t.SignInAsync("olga");
        t.Time.Now += TimeSpan.FromSeconds(1);
        await Change(current);

        for (var i = 0; i < 5; i++)   // reset after a success
            await Fails(Why.Forbidden, () => Change(Wrong));
        Assert.AreEqual(TimeSpan.FromSeconds(1), await Throttled(t, () => Change(current)));

        async Task Change(string given)
        {
            var next = $"{current} again";
            await t.Invoke("olga", "olga", Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret(given)).Set(Core.NewPassword, new Secret(next)));
            current = next;
        }
    }

    [TestMethod]
    public void Of_each_kind_of_count_there_are_at_most_100_000_those_unused_for_longest_being_forgotten_first()
    {
        var (now, accounts) = (DateTimeOffset.UnixEpoch, new Dictionary<int, Uuid>());
        var (inARow, ofAddresses, ofLogins, ofAccounts) = (new Counts(), new Counts(), new Counts(), new Counts());   // each kind alone
        ForgetsTheLeastRecentlyUsed(5, (i, _) => inARow.Failed(new((UInt128)i, "a", Known: true), now), i => inARow.Refusing(new((UInt128)i, "a", Known: true), now).Count > 0);
        ForgetsTheLeastRecentlyUsed(20, (i, j) => ofAddresses.Failed(new((UInt128)j, $"a{i}", Known: false), now), i => ofAddresses.Refusing(new(UInt128.MaxValue, $"a{i}", Known: false), now).Count > 0);
        ForgetsTheLeastRecentlyUsed(50, (i, j) => ofLogins.Failed(new((UInt128)i, $"b{j}", Known: false), now), i => ofLogins.Refusing(new((UInt128)i, "never", Known: false), now).Count > 0);
        ForgetsTheLeastRecentlyUsed(5, (i, _) => ofAccounts.ChangeFailed(Account(i), now), i => ofAccounts.RefusingChange(Account(i), now) is not null);

        Uuid Account(int i) => accounts.TryGetValue(i, out var id) ? id : accounts[i] = Uuid.NewRandom();
    }

    [TestMethod]
    public void What_the_counts_keep_forgets_first_what_was_unused_for_longest_whether_it_was_set_got_or_removed()
    {
        var recent = new Recent<string, int>(2);
        recent.Set("a", 1);
        recent.Set("b", 2);
        recent.Set("a", 3);   // used again
        recent.Set("c", 4);
        Assert.IsFalse(recent.TryGet("b", out _));
        Assert.IsTrue(recent.TryGet("a", out var a) && a == 3);
        recent.Remove("a");
        recent.Set("d", 5);
        Assert.AreEqual(2, recent.Count);
        Assert.IsTrue(recent.TryGet("c", out _) && recent.TryGet("d", out _));
    }

    [TestMethod]
    public async Task A_login_has_at_most_20_known_addresses_those_unused_for_longest_being_forgotten_first()
    {
        var t = await StartAsync();
        for (var i = 1; i <= 20; i++)
            await t.SignInAsync("olga", address: $"192.0.2.{i}");
        await NotSignedIn(t.SignInAsync("olga", Wrong, "192.0.2.1"));   // used
        await t.SignInAsync("olga", address: "192.0.2.21");             // one more: 192.0.2.2 is forgotten
        for (var i = 0; i < 50; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong, $"10.2.0.{i}"));

        await t.SignInAsync("olga", address: "192.0.2.1");
        await t.SignInAsync("olga", address: "192.0.2.3");
        await Throttled(t, () => t.SignInAsync("olga", address: "192.0.2.2"));
    }

    private static async Task FailsFiveTimesAndIsRefusedForASecond(TestServer t)
    {
        for (var i = 0; i < 5; i++)
            await NotSignedIn(t.SignInAsync("olga", Wrong));
        Assert.AreEqual(TimeSpan.FromSeconds(1), await Throttled(t, () => t.SignInAsync("olga")));
    }

    /// <summary>One count is one failure short of throttling, and 99 999 others have one failure each. That one is used, and one more count makes the least recently used one forgotten.</summary>
    /// <param name="fail">The <c>j</c>th failure of the <c>i</c>th count.</param>
    private static void ForgetsTheLeastRecentlyUsed(int enough, Action<int, int> fail, Func<int, bool> refuses)
    {
        for (var j = 0; j < enough - 1; j++)
            fail(0, j);
        for (var i = 1; i < Counts.Most; i++)
            fail(i, 0);
        Assert.IsFalse(refuses(0));
        fail(Counts.Most, 0);
        fail(0, enough - 1);
        Assert.IsTrue(refuses(0), "not forgotten, because it was used");
        for (var j = 1; j < enough; j++)
            fail(1, j);
        Assert.IsFalse(refuses(1), "it was reset, because it was forgotten");
    }
}
