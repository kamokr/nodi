using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using static Strom.Tests.FileServer;
using static Strom.Tests.Folder;
using static Strom.Tests.SecretTests;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>Sign-in's L4 with the store: the token key is stored in the file, sealed like a secret, and in no backup. And L1 on disk: a password is there only as a sealed hash.</summary>
[TestClass]
public sealed class TokenKeyTests
{
    [TestMethod]
    public async Task Sessions_outlive_restarts_and_new_keys_as_the_token_key_is_kept_in_the_file_sealed_with_the_newest_key()
    {
        using var folder = new Folder();
        var (path, old, @new) = (folder.File("strom.db"), NewKey(), NewKey());
        string token;
        byte[] key;
        await using (var server = await StartAsync(path, [old], fill: true))
            (token, key) = (await TokenAsync(server), server.Store.TokenKey);
        Assert.HasCount(32, key);
        Assert.IsFalse(Read(path).AsSpan().IndexOf(key) >= 0 || Contains(Read(path), Convert.ToBase64String(key)), "sealed");

        await using (var server = await StartAsync(path, [@new, old]))
            Assert.AreEqual(Id("olga"), server.Engine.AccountOf(token));
        CollectionAssert.AreEqual(SHA256.HashData(@new)[..4], SealedTokenKey(path)[..4], "sealed again with the new key");
        await using (var server = await StartAsync(path, [@new]))
        {
            Assert.AreEqual(Id("olga"), server.Engine.AccountOf(token));
            CollectionAssert.AreEqual(key, server.Store.TokenKey);
        }
    }

    [TestMethod]
    public async Task A_backup_holds_no_token_key_so_that_a_server_restored_from_it_ends_every_session()
    {
        using var folder = new Folder();
        var (path, keys, backup) = (folder.File("strom.db"), new[] { NewKey() }, folder.File("backup.db"));
        string token;
        await using (var server = await StartAsync(path, keys, fill: true))
        {
            token = await TokenAsync(server);
            await server.Store.BackupAsync(backup);
        }
        using (var db = Open(backup))
            Assert.AreEqual(0L, Scalar(db, "SELECT count(*) FROM Store WHERE Name = 'Tokens'"));
        Assert.IsFalse(Read(backup).AsSpan().IndexOf(SealedTokenKey(path)) >= 0, "not even where it was deleted");

        File.Copy(backup, path, overwrite: true);   // restored, as P8 says
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
        await using (var server = await StartAsync(path, keys))
        {
            Assert.IsNull(server.Engine.AccountOf(token));
            await TokenAsync(server);   // everyone signs in again
        }
    }

    [TestMethod]
    public async Task A_store_opened_to_end_every_session_keeps_a_new_token_key()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        string before, after;
        await using (var server = await StartAsync(path, keys, fill: true))
            before = await TokenAsync(server);
        await using (var server = await StartAsync(path, keys, endSessions: true))
        {
            Assert.IsNull(server.Engine.AccountOf(before));
            after = await TokenAsync(server);
        }
        await using (var server = await StartAsync(path, keys))
            Assert.AreEqual(Id("olga"), server.Engine.AccountOf(after));
    }

    [TestMethod]
    public async Task Without_the_key_that_sealed_the_token_key_the_store_does_not_open_and_forgetting_that_key_makes_a_new_one()
    {
        using var folder = new Folder();
        var (path, lost, other) = (folder.File("strom.db"), NewKey(), NewKey());
        Action<Server> noSecrets = s => s.Load(Committer.Module);   // so that the token key is all that is sealed
        byte[] key;
        await using (var server = await StartAsync(path, [lost], setup: noSecrets))
            key = server.Store.TokenKey;
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [other]));

        await using (var server = await StartAsync(path, [other], setup: noSecrets, forgetLost: true))
        {
            Assert.IsEmpty(server.Store.Lost, "which is not a fact");
            CollectionAssert.AreNotEqual(key, server.Store.TokenKey);
            key = server.Store.TokenKey;
        }
        await using (var server = await StartAsync(path, [other], setup: noSecrets))
            CollectionAssert.AreEqual(key, server.Store.TokenKey);
    }

    [TestMethod]
    public async Task A_token_key_that_does_not_open_is_replaced()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        byte[] key;
        await using (var server = await StartAsync(path, keys, setup: s => s.Load(Committer.Module)))
            key = server.Store.TokenKey;
        var changed = SealedTokenKey(path);
        changed[^1] ^= 1;
        using (var db = Open(path))
        using (var update = db.CreateCommand())
        {
            update.CommandText = "UPDATE Store SET Value = $value WHERE Name = 'Tokens'";
            update.Parameters.Add(new SqliteParameter("$value", changed));
            update.ExecuteNonQuery();
        }
        await using (var server = await StartAsync(path, keys, setup: s => s.Load(Committer.Module)))
            CollectionAssert.AreNotEqual(key, server.Store.TokenKey);
    }

    [TestMethod]
    public async Task A_password_is_on_the_disk_only_as_a_sealed_hash_and_the_log_says_true_where_it_changed()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        const string set = "a password that ada set", chosen = "a password that olga chose";
        long[] numbers;
        string hash;
        await using (var server = await StartAsync(path, keys, fill: true))
        {
            numbers =
            [
                (await server.Engine.InvokeAsync(Id("ada"), Id("olga"), Core.SetPassword, v => v.Set(Core.NewPassword, new Secret(set)))).Sequence,
                (await server.Engine.InvokeAsync(Id("olga"), Id("olga"), Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret(set)).Set(Core.NewPassword, new Secret(chosen)))).Sequence,
            ];
            hash = server.Engine.Read().Get(Id("olga")).Get(Core.Password)!.Value;
            Assert.IsFalse(new[] { set, chosen, hash }.Any(text => Contains(Read(path + "-wal"), text)), "the write-ahead log");
        }
        Assert.IsFalse(new[] { set, chosen, hash }.Any(text => Contains(Read(path), text)), "the file");
        using var db = Open(path);
        foreach (var number in numbers)
            Assert.AreEqual("true true", Scalar(db, $"SELECT Before || ' ' || After FROM Changes WHERE Number = {number} AND Property = 'Strom.Password'"), "the log");
    }

    private static async Task<string> TokenAsync(FileServer server)
    {
        var token = (await server.Engine.SignInAsync("olga", Passphrase, System.Net.IPAddress.Loopback)).Token;
        Assert.AreEqual(Id("olga"), server.Engine.AccountOf(token));
        return token;
    }

    private static byte[] SealedTokenKey(string path)
    {
        using var db = Open(path);
        return (byte[])Scalar(db, "SELECT Value FROM Store WHERE Name = 'Tokens'")!;
    }
}
