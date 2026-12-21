using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using static Strom.Tests.Installation;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>H1 and H2: the files of a server, its first administrator, and recovering one.</summary>
[TestClass]
public sealed partial class SetUpTests
{
    [TestMethod]
    public async Task Setting_up_creates_the_files_and_an_administrator_who_can_sign_in_and_do_everything()
    {
        using var installation = new Installation();
        var administrator = await installation.SetUpAsync("Admin");
        Assert.AreEqual("admin", administrator.Login, "in lower case, as at sign-in");
        Assert.AreEqual(Passphrase, administrator.Password);
        Assert.IsFalse(administrator.ToString().Contains(Passphrase, StringComparison.Ordinal));

        var line = Assert.ContainsSingle(File.ReadAllLines(installation.KeyFile));
        Assert.HasCount(32, Convert.FromBase64String(line));
        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(installation.KeyFile).GetAccessControl();
            Assert.IsTrue(security.AreAccessRulesProtected, "nothing is inherited from the folder");
            List<string> allowed = [];
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                allowed.Add(rule.IdentityReference.Value);
            CollectionAssert.AreEquivalent(new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" }, allowed);
        }
        else
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(installation.KeyFile));
        }

        await using var app = await installation.StartAsync();
        await using var client = await ConnectAsync(app);
        Assert.AreEqual(administrator.Account, client.Account);
        await client.WriteAsync(w => w.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Site"), Uuid.NewRandom()));
        await client.WriteAsync(w => w.Set(administrator.Account, Core.Name, "Someone"));   // A3: only one who can do everything
        await app.StopAsync();
        Assert.AreEqual("true", installation.InDatabase("SELECT After FROM Changes WHERE Property = 'Strom.Password'"));
        Assert.IsNull(installation.InDatabase("SELECT Account FROM Commits WHERE Number = (SELECT Number FROM Changes WHERE Property = 'Strom.Password')") as byte[], "the server made the commit");
    }

    [TestMethod]
    public async Task A_password_that_is_left_out_is_generated_and_is_nowhere_but_in_the_answer()
    {
        using var installation = new Installation();
        installation.Settings = installation.Settings with { Backups = new(installation.Backups) };
        var (first, second) = (await installation.SetUpAsync(password: null), new Installation());
        using (second)
            Assert.AreNotEqual(first.Password, (await second.SetUpAsync(password: null)).Password);
        Assert.MatchesRegex(Generated(), first.Password);

        await using (var app = await installation.StartAsync())
        {
            await using (await ConnectAsync(app, password: first.Password))
            {
            }
            await UntilAsync(() => Directory.EnumerateFiles(installation.Backups, "*.db").Any(), "a backup");
            await app.StopAsync();
        }
        var passwords = new[] { first.Password, first.Password.Replace("-", "") };
        Assert.IsFalse(installation.Files().Values.Any(content => passwords.Any(p => content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(p)) >= 0)), "in no file");
        Assert.IsFalse(installation.Log.Any(l => passwords.Any(p => l.Text.Contains(p, StringComparison.Ordinal))), "and not in the log");
    }

    [GeneratedRegex("^[0-9a-hj-km-np-tv-z]{5}(-[0-9a-hj-km-np-tv-z]{5}){4}$")]
    private static partial Regex Generated();

    [TestMethod]
    public async Task A_server_that_has_been_set_up_is_not_set_up_again()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        var (commits, key) = (installation.InDatabase("SELECT max(Number) FROM Commits"), File.ReadAllText(installation.KeyFile));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => installation.SetUpAsync("other"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => installation.SetUpAsync());
        Assert.AreEqual(commits, installation.InDatabase("SELECT max(Number) FROM Commits"));
        Assert.AreEqual(key, File.ReadAllText(installation.KeyFile));
    }

    [TestMethod]
    [DataRow(false, DisplayName = "after the key file was created")]
    [DataRow(true, DisplayName = "after the database was created")]
    public async Task An_interrupted_setup_is_completed_by_the_next(bool withDatabase)
    {
        using var installation = new Installation();
        KeyFile.Create(installation.KeyFile);
        var key = File.ReadAllText(installation.KeyFile);
        if (withDatabase)
        {
            await using var store = await SqliteStore.OpenAsync(installation.Database, KeyFile.Read(installation.KeyFile));
            await new Server(store).StartAsync();
        }
        await installation.SetUpAsync();
        Assert.AreEqual(key, File.ReadAllText(installation.KeyFile));
        await using var app = await installation.StartAsync();
        await using var client = await ConnectAsync(app);
    }

    [TestMethod]
    public async Task A_setup_that_cannot_succeed_creates_nothing()
    {
        using var installation = new Installation();
        var settings = installation.Settings;
        await FailsAsync<ArgumentException>("a password that is too short", password: "14 characters.");
        await FailsAsync<ArgumentException>("no login", login: " ");
        foreach (var (where, keyFile) in new[] { ("beside the database", "data/test.key"), ("under it", "data/keys/test.key"), ("beside the backups", "backups/test.key"), ("under them", "backups/x/../y/test.key") })
        {
            installation.Settings = settings with { KeyFile = Path.Combine(installation.Root, keyFile), Backups = new(installation.Backups + Path.DirectorySeparatorChar) };
            await FailsAsync<ArgumentException>($"a key file {where}");
            await using var app = installation.Build();
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => app.ForgetLostKeysAsync(), $"which would create a key file {where}");
            Assert.IsEmpty(installation.Files(), where);
        }
        installation.Settings = settings with { Keys = [RandomNumberGenerator.GetBytes(32)] };
        await FailsAsync<ArgumentException>("a key file and keys");
        installation.Settings = settings with { KeyFile = null };
        await FailsAsync<ArgumentException>("neither");
        installation.Settings = settings with { Database = Path.Combine(installation.Root, "missing", "test.db") };
        await FailsAsync<DirectoryNotFoundException>("a folder that does not exist");
        foreach (var backups in new[] { new BackupSettings(installation.Backups) { Every = TimeSpan.Zero }, new BackupSettings(installation.Backups) { Retained = 0 } })
        {
            installation.Settings = settings with { Backups = backups };
            await FailsAsync<ArgumentOutOfRangeException>("backups never, or none retained");
        }

        foreach (var (setting, blank) in new[] { ("Database", settings with { Database = " " }), ("backups.Folder", settings with { Backups = new(" ") }) })
        {
            installation.Settings = blank with { KeyFile = null, Keys = [RandomNumberGenerator.GetBytes(32)] };
            var failure = await Assert.ThrowsExactlyAsync<ArgumentException>(() => installation.SetUpAsync(), setting);
            Assert.AreEqual(setting, failure.ParamName);
        }

        installation.Settings = settings with { KeyFile = Path.Combine(installation.Root, "database keys", "test.key") };   // beside a folder, and not under it
        Directory.CreateDirectory(Path.Combine(installation.Root, "database keys"));
        await installation.SetUpAsync();

        async Task FailsAsync<T>(string why, string login = "admin", string? password = Passphrase) where T : Exception
        {
            await Assert.ThrowsExactlyAsync<T>(() => installation.SetUpAsync(login, password), why);
            Assert.IsEmpty(installation.Files(), why);
        }
    }

    [TestMethod]
    public async Task A_program_can_store_its_keys_elsewhere_than_in_a_key_file()
    {
        using var installation = new Installation();
        installation.Settings = installation.Settings with { KeyFile = null, Keys = [RandomNumberGenerator.GetBytes(32)] };
        await installation.SetUpAsync();
        Assert.IsFalse(File.Exists(installation.KeyFile));
        await using (var app = await installation.StartAsync())
            await app.StopAsync();
        installation.Settings = installation.Settings with { Keys = [RandomNumberGenerator.GetBytes(32)] };
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => installation.StartAsync(), "another key");
    }

    [TestMethod]
    public async Task A_key_file_contains_one_key_on_each_line_newest_first()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        var old = File.ReadAllText(installation.KeyFile);
        File.WriteAllText(installation.KeyFile, $"{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}\r\n\r\n  {old}");
        await using (var app = await installation.StartAsync())   // which reseals everything with the new one
            await app.StopAsync();
        File.WriteAllLines(installation.KeyFile, File.ReadAllLines(installation.KeyFile).Take(1));
        await using (var app = await installation.StartAsync())
            await app.StopAsync();

        foreach (var wrong in new[] { "", "not base64", Convert.ToBase64String(new byte[31]), Convert.ToBase64String(new byte[33]) })
        {
            File.WriteAllText(installation.KeyFile, wrong);
            var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => installation.StartAsync());
            Assert.IsTrue(wrong.Length == 0 || !failure.Message.Contains(wrong, StringComparison.Ordinal), "the message does not show what the file contains");
        }
    }

    // ---- recovering (H2) ----

    [TestMethod]
    public async Task Recovering_gives_an_administrator_a_new_password_and_enables_them_and_changes_nothing_else()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        string token;
        await using (var app = await installation.StartAsync(s => s.AddWork().AddCctv()))
        {
            await EngineOf(app).DoAsync(Fill);   // boss is an administrator too
            token = (await StromClient.SignInAsync(ServerAt(app), "boss", Passphrase)).Token;
            await EngineOf(app).DoAsync(s => s.Set(Id("boss"), Core.Enabled, false));
            await app.StopAsync();
        }
        var before = await FactsAsync(installation);
        foreach (var (login, why) in new[] { ("ada", "the administrator of an ambit"), ("gus", "an account without the role"), ("nobody", "no account"), ("bos", "a mistyped login") })
        {
            var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => RecoverAsync(installation, login), why);
            Assert.Contains("admin, boss", string.Join(", ", failure.Message.Split("logins: ")[1].TrimEnd('.').Split(", ").Order()), "it names those who can be recovered");
        }
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => RecoverAsync(installation, "boss", "14 characters."));
        AssertAlike(before, await FactsAsync(installation));

        var recovered = await RecoverAsync(installation, "Boss");
        Assert.AreEqual((Id("boss"), "boss"), (recovered.Account, recovered.Login));
        Assert.MatchesRegex(Generated(), recovered.Password);
        var after = await FactsAsync(installation);
        AssertAlike(before.Where(f => !IsChanged(f)), after.Where(f => !IsChanged(f)));
        await using (var app = await installation.StartAsync())
        {
            await Assert.ThrowsAsync<Exception>(() => StromClient.ConnectAsync(ServerAt(app), token), "their old sessions have ended");
            await using var client = await ConnectAsync(app, "boss", recovered.Password);
        }

        static bool IsChanged(Fact fact) => fact.Node == Id("boss") && (fact.Property == Core.Password.Name || fact.Property == Core.Enabled.Name);
        static void AssertAlike(IEnumerable<Fact> one, IEnumerable<Fact> other) => CollectionAssert.AreEquivalent(one.ToList(), other.ToList());
    }

    [TestMethod]
    public async Task A_server_whose_key_is_lost_starts_again_once_the_key_is_forgotten_and_the_administrator_recovered()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        File.Delete(installation.KeyFile);
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => installation.StartAsync());
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => RecoverAsync(installation, "admin"));
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => installation.SetUpAsync());
        Assert.IsFalse(File.Exists(installation.KeyFile), "no key is generated for a database that exists");

        await using (var app = installation.Build())
        {
            var lost = await app.ForgetLostKeysAsync();
            Assert.AreEqual(Core.Password.Name, lost.Single().Property);
        }
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => installation.StartAsync(), "no administrator has a password");
        await RecoverAsync(installation, "admin", Passphrase);
        await using (var app = await installation.StartAsync())
            await using (await ConnectAsync(app))
                await app.StopAsync();
    }

    [TestMethod]
    public async Task Every_session_ends_only_when_the_program_ends_them()
    {
        using var installation = new Installation();
        await using (var app = await installation.StartAsync())
        {
            var token = (await StromClient.SignInAsync(ServerAt(app), "admin", Passphrase)).Token;
            await app.StopAsync();
            await using (var again = await installation.StartAsync())
            {
                Assert.IsNotNull(EngineOf(again).AccountOf(token), "a session survives a restart");
                await again.StopAsync();
            }
            await using (var program = installation.Build())
                await program.EndSessionsAsync();
            await using (var again = await installation.StartAsync())
                Assert.IsNull(EngineOf(again).AccountOf(token));
        }
    }

    [TestMethod]
    public async Task What_works_on_a_stopped_server_creates_no_database()
    {
        using var installation = new Installation();
        await using var app = installation.Build();
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => app.RecoverAdministratorAsync("admin"));
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => app.ForgetLostKeysAsync());
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => app.EndSessionsAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => app.BackupAsync(Path.Combine(installation.Backups, "x.db")));
        Assert.IsEmpty(installation.Files());
    }

    private static async Task<Administrator> RecoverAsync(Installation installation, string login, string? password = null)
    {
        await using var app = installation.Build();
        return await app.RecoverAdministratorAsync(login, password);
    }

    private static async Task<List<Fact>> FactsAsync(Installation installation)
    {
        await using var store = await SqliteStore.OpenAsync(installation.Database, KeyFile.Read(installation.KeyFile));
        List<Fact> facts = [];
        await store.LoadAsync(facts.Add, CancellationToken.None);
        return facts;
    }
}
