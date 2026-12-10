using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using static Strom.Tests.Attempts;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Passwords (L1), signing in (L2), tokens (L3, and L4 as far as the kernel holds the key) and records (L7).</summary>
[TestClass]
public sealed class SignInTests
{
    private const string Another = "another horse battery staple";

    // ---- L1 ----

    [TestMethod]
    public async Task A_password_is_kept_as_a_hash_with_a_new_salt_each_time_and_never_as_it_is()
    {
        var t = await StartAsync(signIn: new());   // as many iterations as a real server
        List<StoredCommit> saved = [];
        t.Store.Saving = commit =>
        {
            saved.Add(commit);
            return Task.CompletedTask;
        };
        await t.SetPassword("ada", "olga", Another);
        var once = Hash(t, "olga");
        await t.SetPassword("ada", "olga", Another);
        await t.ChangePassword("max", "max", Passphrase, Another);
        await t.Do(null, s => s.Set(Id("gus"), Core.Password, Passwords.Hash(Another)));

        string[] hashes = [once, Hash(t, "olga"), Hash(t, "max"), Hash(t, "gus")];
        foreach (var hash in hashes)
            IsHashOf(Another, hash);
        Assert.HasCount(4, hashes.Select(h => h.Split('$')[2]).Distinct(), "a new salt each time, for the same password");
        Assert.IsFalse(t.Store.Facts.Concat(saved.SelectMany(c => c.Written)).Any(f => f.Json?.Contains(Another) == true), "the password is stored nowhere");
        Assert.IsTrue(saved.All(c => c.Secrets.SetEquals([Core.Password.Name]) && c.Before.Count == 0), "the store is told that it is a secret, and not given what was before");
    }

    [TestMethod]
    public async Task No_account_writes_a_password_and_whoever_sets_one_can_do_all_that_its_account_can_do()
    {
        var t = await StartAsync();
        foreach (var (account, of) in new[] { ("max", "olga"), ("olga", "olga"), ("boss", "olga") })
            Assert.AreEqual("Strom.Forbidden", (await t.Fails(Why.Forbidden, account, s => s.Set(Id(of), Core.Password, Passwords.Hash(Another, 1)))).Name);
        await t.Fails(Why.Forbidden, "boss", s => s.Clear(Id("olga"), Core.Password));
        await t.Fails(Why.Forbidden, "ada", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "new").Set(Core.Login, "new").Set(Core.Password, Passwords.Hash(Another, 1))));
        Assert.AreEqual("Strom.Forbidden", (await Fails(Why.Forbidden, () => t.SetPassword("olga", "olga"))).Name);   // it needs ManageAccounts
        Assert.AreEqual("Strom.DoesMore", (await Fails(Why.Forbidden, () => t.SetPassword("max", "ada"))).Name);
        Assert.AreEqual("Strom.WrongPassword", (await Fails(Why.Forbidden, () => t.ChangePassword("olga", "olga", Another, Another))).Name);
        Assert.IsTrue(t.HasPassword("olga", Passphrase));

        await t.SetPassword("max", "olga", Another);
        Assert.IsTrue(t.HasPassword("olga", Another));
        Assert.StartsWith("pbkdf2-sha256$1$", Hash(t, "olga"), "with the server's iterations");
    }

    [TestMethod]
    public async Task A_new_password_has_15_to_1024_characters_counted_as_code_points()
    {
        var t = await StartAsync();
        var current = Passphrase;
        foreach (var character in new[] { "a", "😀" })   // one UTF-16 code unit, and two
        {
            foreach (var (length, fits) in new[] { (14, false), (15, true), (1024, true), (1025, false) })
            {
                var password = string.Concat(Enumerable.Repeat(character, length));
                var because = $"{length} times {character}";
                Assert.AreEqual(fits, await Sets(() => t.SetPassword("ada", "olga", password)), because);
                current = fits ? password : current;
                Assert.AreEqual(fits, await Sets(() => t.ChangePassword("olga", "olga", current, password)), because);
                Assert.IsTrue(t.HasPassword("olga", current), because);
                Assert.AreEqual(fits, Fits(() => Passwords.Hash(password)), because);
            }
        }

        static async Task<bool> Sets(Func<Task> set)
        {
            try
            {
                await set();
                return true;
            }
            catch (Refused refused) when (refused.Problems is [{ Why: Why.Invalid, Name: "Strom.PasswordLength", Property: "Strom.NewPassword" }])
            {
                return false;
            }
        }

        static bool Fits(Action hash)
        {
            try
            {
                hash();
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    // ---- L2 ----

    [TestMethod]
    public async Task Only_the_right_password_of_the_one_enabled_account_with_the_login_signs_in_and_every_other_attempt_gets_the_same_refusal()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Set(Id("max"), Core.Enabled, false);
            s.Clear(Id("tom"), Core.Password);
            s.Set(Id("gus"), Core.Password, new Secret(Passphrase));   // no hash: only the server could have written it
        });
        var sequence = t.Engine.Sequence;
        foreach (var login in new[] { "olga", "OLGA", "Olga" })
            Assert.AreEqual(Id("olga"), t.Engine.AccountOf((await t.SignInAsync(login)).Token), login);

        List<Refused> refusals = [];
        foreach (var (login, password) in new[] { ("olga", Another), ("nobody", Passphrase), ("max", Passphrase), ("tom", Passphrase), ("gus", Passphrase), (" olga", Passphrase), ("olga ", Passphrase) })
        {
            var hashed = t.Engine.SignIns.Hashing.Done;
            refusals.Add(await Assert.ThrowsExactlyAsync<Refused>(() => t.SignInAsync(login, password)));
            Assert.AreEqual(hashed + 1, t.Engine.SignIns.Hashing.Done, $"{login}: a password was hashed, as for any attempt");
        }
        Assert.AreEqual((Why.Forbidden, "Strom.NotSignedIn"), (refusals[0].Why, refusals[0].Name));
        Assert.HasCount(1, refusals.Select(r => (r.Message, string.Join(" ", r.Problems), r.RetryAfter)).Distinct(), "the same refusal");
        Assert.AreEqual(sequence, t.Engine.Sequence, "a sign-in makes no commit");
    }

    [TestMethod]
    public async Task A_value_of_the_password_that_is_no_hash_counts_as_none()
    {
        var t = await StartAsync();
        foreach (var value in new[] { Passphrase, "pbkdf2-sha256$0$AAAA$AAAA", "pbkdf2-sha256$-1$AAAA$AAAA", "pbkdf2-sha256$1$!!$!!", "scrypt$1$AAAA$AAAA" })
        {
            await t.Do(null, s => s.Set(Id("gus"), Core.Password, new Secret(value)));   // only the server could write it
            var hashed = t.Engine.SignIns.Hashing.Done;
            await NotSignedIn(t.SignInAsync("gus", value));
            Assert.AreEqual((hashed + 1, SignInOutcome.NoPassword), (t.Engine.SignIns.Hashing.Done, t.Records.Last().Outcome), value);
        }
    }

    [TestMethod]
    public async Task A_node_that_is_no_account_does_not_sign_in_even_with_the_core_s_login_and_password()
    {
        var door = new NodeType("X.Door") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = [Core.Name, Core.Login, Core.Password, Core.Enabled] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [door] }));
        await t.Do(null, s => s.Create(door, Id("A"), v => v.Set(Core.Name, "door").Set(Core.Login, "door").Set(Core.Password, Hashed)));
        await NotSignedIn(t.SignInAsync("door"));
        Assert.AreEqual(SignInOutcome.NoSuchLogin, t.Records.Single().Outcome);
    }

    [TestMethod]
    public async Task A_login_that_two_accounts_have_signs_in_neither()
    {
        var t = await StartAsync();
        foreach (var fact in t.Store.Facts.Where(f => f.Node == Id("olga")).ToList())
            t.Store.Keep(fact with { Node = Id("olga2") });
        var broken = await t.RestartAsync();   // which accepts it (R2)
        Assert.HasCount(2, broken.Read().Where(Core.Login, "olga"));
        await NotSignedIn(broken.SignInAsync("olga"));
        Assert.AreEqual(SignInOutcome.NoSuchLogin, broken.Records.Single().Outcome);
    }

    // ---- L3 ----

    [TestMethod]
    public async Task A_token_holds_the_account_and_the_times_signed_with_the_key_together_with_the_accounts_hash()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var t = await StartAsync(signIn: Quick with { TokenKey = key });
        var signedIn = await t.SignInAsync("olga");
        Assert.AreEqual(t.Time.Now + TimeSpan.FromHours(8), signedIn.Expires);

        Assert.HasCount(87, signedIn.Token);
        var bytes = Base64Url.DecodeFromChars(signedIn.Token);
        Assert.HasCount(65, bytes);
        Assert.AreEqual((byte)1, bytes[0]);
        Assert.AreEqual(Id("olga"), new Uuid(bytes.AsSpan(1, 16)));
        Assert.AreEqual(t.Time.Now.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(17)));
        Assert.AreEqual(signedIn.Expires.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(25)));
        CollectionAssert.AreEqual(HMACSHA256.HashData(key, (byte[])[.. bytes[..33], .. Encoding.UTF8.GetBytes(Hash(t, "olga"))]), bytes[33..]);

        Assert.ThrowsExactly<ArgumentException>(() => Quick with { TokenKey = new byte[31] });
    }

    [TestMethod]
    public async Task A_token_is_valid_until_it_expires_while_its_account_exists_is_enabled_and_has_the_hash_it_was_signed_with()
    {
        var t = await StartAsync();
        var token = await TokenAsync();
        t.Time.Now += TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1);
        Assert.AreEqual(Id("olga"), t.Engine.AccountOf(token));
        t.Time.Now += TimeSpan.FromSeconds(1);
        Assert.IsNull(t.Engine.AccountOf(token));
        Assert.IsNull(t.Engine.Renew(token));

        token = await TokenAsync();
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, false));
        Assert.IsNull(t.Engine.AccountOf(token));
        await t.Do("ada", s => s.Set(Id("olga"), Core.Enabled, true));
        Assert.AreEqual(Id("olga"), t.Engine.AccountOf(token), "suspended, not ended");
        await t.Do("ada", s => s.Set(Id("olga"), Core.Login, "olga.new"));
        Assert.AreEqual(Id("olga"), t.Engine.AccountOf(token), "a new login ends no session");
        await t.Do("ada", s => s.Set(Id("olga"), Core.Login, "olga"));

        Func<Task>[] ending =
        [
            () => t.SetPassword("ada", "olga", Another),
            () => t.SetPassword("ada", "olga", Passphrase),   // the same one again
            () => t.ChangePassword("olga", "olga", Passphrase, Another),
            () => t.ChangePassword("olga", "olga", Passphrase, Passphrase),
            () => t.Do(null, s => s.Clear(Id("olga"), Core.Password)),
            () => t.Do("ada", s => s.Delete(Id("olga"))),
        ];
        foreach (var end in ending)
        {
            await t.Do(null, s => s.Set(Id("olga"), Core.Password, Hashed));
            token = await TokenAsync();
            await end();
            Assert.IsNull(t.Engine.AccountOf(token), $"after {Array.IndexOf(ending, end)}");
        }

        async Task<string> TokenAsync()
        {
            var signedIn = await t.SignInAsync("olga");
            Assert.AreEqual(Id("olga"), t.Engine.AccountOf(signedIn.Token));
            return signedIn.Token;
        }
    }

    [TestMethod]
    public async Task A_token_with_anything_changed_is_not_valid_and_neither_is_one_of_another_key()
    {
        var t = await StartAsync();
        var token = (await t.SignInAsync("olga")).Token;
        while (Base64Url.DecodeFromChars(token)[^1] != 0)   // a token ending in a zero byte, which, truncated by one character, would decode as all but that byte
        {
            t.Time.Now += TimeSpan.FromSeconds(1);
            token = t.Engine.Renew(token)!.Token;
        }
        var bytes = Base64Url.DecodeFromChars(token);
        for (var i = 0; i < bytes.Length; i++)
        {
            var changed = bytes.ToArray();
            changed[i] ^= 1;
            Assert.IsNull(t.Engine.AccountOf(Base64Url.EncodeToString(changed)), $"byte {i}");
        }
        foreach (var other in new[] { token[..^1], token + "A", token[..^1] + "!", "", "not a token" })
            Assert.IsNull(t.Engine.AccountOf(other), other);

        var restarted = await t.RestartAsync();   // which generates a key of its own
        Assert.IsNull(restarted.Engine.AccountOf(token));
        Assert.AreEqual(Id("olga"), t.Engine.AccountOf(token));
    }

    [TestMethod]
    public async Task A_server_given_the_same_key_takes_the_same_tokens()
    {
        var t = await StartAsync(signIn: Quick with { TokenKey = RandomNumberGenerator.GetBytes(32) });
        var token = (await t.SignInAsync("olga")).Token;
        var restarted = await t.RestartAsync();
        Assert.AreEqual(Id("olga"), restarted.Engine.AccountOf(token));
    }

    [TestMethod]
    public async Task Renewing_gives_a_token_of_the_same_session_which_ends_7_days_after_the_sign_in()
    {
        var t = await StartAsync();
        var start = t.Time.Now;
        var signedIn = await t.SignInAsync("olga");
        for (var i = 0; i < 21; i++)
        {
            t.Time.Now += TimeSpan.FromHours(8) - TimeSpan.FromMinutes(1);
            var renewed = t.Engine.Renew(signedIn.Token)!;
            Assert.AreEqual(Min(t.Time.Now + TimeSpan.FromHours(8), start + TimeSpan.FromDays(7)), renewed.Expires);
            Assert.AreEqual(start.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64BigEndian(Base64Url.DecodeFromChars(renewed.Token).AsSpan(17)), "signed in then");
            Assert.AreEqual(Id("olga"), t.Engine.AccountOf(signedIn.Token), "the token renewed is valid until it expires");
            signedIn = renewed;
        }
        Assert.AreEqual(start + TimeSpan.FromDays(7), signedIn.Expires);
        t.Time.Now = signedIn.Expires;
        Assert.IsNull(t.Engine.AccountOf(signedIn.Token));
        Assert.IsNull(t.Engine.Renew(signedIn.Token));
    }

    [TestMethod]
    public async Task Tokens_and_sessions_last_as_long_as_the_settings_say()
    {
        var t = await StartAsync(signIn: Quick with { TokenLifetime = TimeSpan.FromMinutes(30), SessionLifetime = null });
        var signedIn = await t.SignInAsync("olga");
        Assert.AreEqual(t.Time.Now + TimeSpan.FromMinutes(30), signedIn.Expires);
        for (var i = 0; i < 1000; i++)   // more than 20 days
        {
            t.Time.Now += TimeSpan.FromMinutes(29);
            signedIn = t.Engine.Renew(signedIn.Token)!;
            Assert.AreEqual(t.Time.Now + TimeSpan.FromMinutes(30), signedIn.Expires);
        }
    }

    // ---- L7 ----

    [TestMethod]
    public async Task Each_attempt_that_is_hashed_and_the_first_that_each_count_refuses_in_each_period_gets_a_record()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            s.Set(Id("max"), Core.Enabled, false);
            s.Clear(Id("tom"), Core.Password);
        });
        var (olga, address) = (Id("olga"), System.Net.IPAddress.Parse("192.0.2.1"));
        await t.SignInAsync("Olga");
        foreach (var (login, password) in new[] { ("olga", Another), ("Passphrase in the login field", Passphrase), ("max", Passphrase), ("tom", Passphrase), ("olga", Another), ("olga", Another), ("olga", Another), ("olga", Another) })
            await NotSignedIn(t.SignInAsync(login, password));
        for (var i = 0; i < 3; i++)
            await Throttled(t, () => t.SignInAsync("olga", Another));
        t.Time.Now += TimeSpan.FromSeconds(1);
        await NotSignedIn(t.SignInAsync("olga", Another));
        for (var i = 0; i < 3; i++)
            await Throttled(t, () => t.SignInAsync("olga", Another));

        var (start, later) = (t.Time.Now - TimeSpan.FromSeconds(1), t.Time.Now);
        CollectionAssert.AreEqual(new SignInRecord[]
        {
            new(start, address, olga, "olga", SignInOutcome.SignedIn),
            new(start, address, olga, "olga", SignInOutcome.WrongPassword),
            new(start, address, null, null, SignInOutcome.NoSuchLogin),
            new(start, address, Id("max"), "max", SignInOutcome.Disabled),
            new(start, address, Id("tom"), "tom", SignInOutcome.NoPassword),
            new(start, address, olga, "olga", SignInOutcome.WrongPassword),
            new(start, address, olga, "olga", SignInOutcome.WrongPassword),
            new(start, address, olga, "olga", SignInOutcome.WrongPassword),
            new(start, address, olga, "olga", SignInOutcome.WrongPassword),
            new(start, address, olga, "olga", SignInOutcome.Throttled, SignInCount.LoginAndAddress),
            new(later, address, olga, "olga", SignInOutcome.WrongPassword),
            new(later, address, olga, "olga", SignInOutcome.Throttled, SignInCount.LoginAndAddress),
        }, t.Records.ToList());
    }

    [TestMethod]
    public async Task Each_count_that_begins_to_refuse_gets_a_record_and_those_that_begin_together_one_each()
    {
        var t = await StartAsync();
        var at = System.Net.IPAddress.Parse("192.0.2.1");
        for (var i = 0; i < 4; i++)
            await NotSignedIn(t.SignInAsync("ada", Another));
        for (var i = 0; i < 15; i++)
            await NotSignedIn(t.SignInAsync($"nobody{i}", Another));
        t.Records.Clear();
        await NotSignedIn(t.SignInAsync("ada", Another));   // the 5th failure of ada at the address, and the 20th of the address
        await Throttled(t, () => t.SignInAsync("ada"));
        await Throttled(t, () => t.SignInAsync("ada"));
        await Throttled(t, () => t.SignInAsync("nobody", Another));
        CollectionAssert.AreEqual(new SignInRecord[]
        {
            new(t.Time.Now, at, Id("ada"), "ada", SignInOutcome.WrongPassword),
            new(t.Time.Now, at, Id("ada"), "ada", SignInOutcome.Throttled, SignInCount.LoginAndAddress),
            new(t.Time.Now, at, Id("ada"), "ada", SignInOutcome.Throttled, SignInCount.Address),
        }, t.Records.ToList());

        t.Records.Clear();
        for (var i = 0; i < 50; i++)
            await NotSignedIn(t.SignInAsync("max", Another, $"10.0.0.{i}"));
        await Throttled(t, () => t.SignInAsync("max", address: "10.0.1.0"));
        await Throttled(t, () => t.SignInAsync("max", address: "10.0.1.1"));
        Assert.HasCount(51, t.Records);
        Assert.AreEqual(new SignInRecord(t.Time.Now, System.Net.IPAddress.Parse("10.0.1.0"), Id("max"), "max", SignInOutcome.Throttled, SignInCount.Login), t.Records.Last());
    }

    // ----

    private static string Hash(TestServer t, string account) => t.Read().Get(Id(account)).Get(Core.Password)!.Value;

    private static DateTimeOffset Min(DateTimeOffset one, DateTimeOffset other) => one < other ? one : other;

    /// <summary>L1's form, with 600 000 iterations.</summary>
    private static void IsHashOf(string password, string hash)
    {
        var parts = hash.Split('$');
        Assert.HasCount(4, parts);
        Assert.AreEqual(("pbkdf2-sha256", "600000"), (parts[0], parts[1]));
        var salt = Convert.FromBase64String(parts[2]);
        Assert.HasCount(16, salt);
        CollectionAssert.AreEqual(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 600_000, HashAlgorithmName.SHA256, 32), Convert.FromBase64String(parts[3]));
    }
}
