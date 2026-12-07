using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using static Strom.Tests.FileServer;
using static Strom.Tests.Folder;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>P5 and P6: a secret is in clear only in memory; on disk it is sealed in its cell, under the newest of the server's keys.</summary>
[TestClass]
public sealed class SecretTests
{
    /// <summary>The sample tree's: the passwords of its recorders and accounts.</summary>
    private static readonly (string Node, string Property)[] Passwords =
        [("ra", Cctv.Password.Name), ("rb", Cctv.Password.Name), .. new[] { "boss", "olga", "max", "ada", "gus", "tom" }.Select(a => (a, Core.Password.Name))];

    [TestMethod]
    public async Task No_secret_is_in_clear_in_the_file_its_write_ahead_log_or_a_backup_nor_in_the_records()
    {
        using var folder = new Folder();
        var (path, keys, random) = (folder.File("strom.db"), new[] { NewKey() }, new Random(3));
        List<string> secrets = [];
        await using var server = await StartAsync(path, keys, fill: true);
        for (var i = 0; i < 300; i++)
        {
            var (secret, (node, _)) = ($"secret-{random.Next():x8}-{i}", Passwords[random.Next(Passwords.Length)]);
            secrets.Add(secret);
            await Randomly.Try(server.Engine, null, s =>   // refused where it would leave an ambit without an administrator who can sign in
            {
                var property = node.StartsWith('r') ? Cctv.Password : Core.Password;
                if (random.Next(5) == 0)
                    s.Clear(Id(node), property);
                else
                    s.Set(Id(node), property, new Secret(secret));
                s.Set(Id("rb"), Cctv.Host, $"host-{i}");   // which is no secret, to show that what is searched for would be found
            });
        }
        await server.Store.BackupAsync(folder.File("backup.db"));

        foreach (var file in new[] { path, path + "-wal", folder.File("backup.db") })
            Assert.IsFalse(secrets.Any(s => Contains(Read(file), s)), file);
        Assert.IsTrue(Contains(Read(path + "-wal"), "host-299") && Contains(Read(folder.File("backup.db")), "host-299"));
    }

    [TestMethod]
    public async Task A_sealed_value_that_was_changed_or_copied_to_another_cell_is_given_as_nothing_and_its_cell_is_reported()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        using (var db = Open(path))
        {
            var changed = SealedValue(db, "ra", Cctv.Password.Name);
            changed[^20] ^= 1;
            SetSealedValue(db, "ra", Cctv.Password.Name, changed);
            SetSealedValue(db, "max", Core.Password.Name, SealedValue(db, "olga", Core.Password.Name));   // copied to another cell
            SetSealedValue(db, "ada", Core.Password.Name, SealedValue(db, "ada", Core.Password.Name)[..20]);   // cut short
        }

        await using var server = await StartAsync(path, [NewKey(), keys[0]]);   // at a start that seals everything again with a new key, as at any other
        Assert.AreEqual("ada Strom.Password, max Strom.Password, ra Cctv.Password", string.Join(", ", server.Store.Lost.Select(f => $"{NameOf(f.Node)} {f.Property}").Order()));
        Assert.IsTrue(server.Store.Lost.All(f => f.Json is null));
        Assert.IsNull(server.Engine.Read().Get(Id("ra")).Get(Cctv.Password));
        Assert.IsNull(server.Engine.Read().Get(Id("max")).Get(Core.Password));
        Assert.AreEqual("device", server.Engine.Read().Get(Id("rb")).Get(Cctv.Password)!.Value);   // the others open
        Assert.AreEqual("x", server.Engine.Read().Get(Id("olga")).Get(Core.Password)!.Value);
    }

    [TestMethod]
    public void A_sealed_value_opens_in_its_cell_and_in_no_other_not_even_one_whose_property_and_key_spell_the_same()
    {
        using var sealing = new Sealing([NewKey()]);
        var (node, other) = (Uuid.NewRandom(), Uuid.NewRandom());
        var sealedValue = sealing.Seal("\"x\"", Sealing.Cell(node, "X.Code", "s"));
        Assert.AreEqual("\"x\"", sealing.Open(sealedValue, Sealing.Cell(node, "X.Code", "s")));
        foreach (var (n, property, key) in new[] { (other, "X.Code", "s"), (node, "X.Name", "s"), (node, "X.Code", "t"), (node, "X.Codes", ""), (node, "X.Cod", "es") })
            Assert.IsNull(sealing.Open(sealedValue, Sealing.Cell(n, property, key)), $"{property} {key}");
    }

    [TestMethod]
    public async Task A_new_key_seals_everything_again_at_the_start_after_which_the_old_one_can_go_and_without_the_new_one_the_server_does_not_start()
    {
        using var folder = new Folder();
        var (path, old, @new, other) = (folder.File("strom.db"), NewKey(), NewKey(), NewKey());
        await using (await StartAsync(path, [old], fill: true))
        {
        }
        var before = SealedValues(path);
        Assert.HasCount(Passwords.Length, before);

        await using (var server = await StartAsync(path, [@new, old]))
            Assert.AreEqual("device", server.Engine.Read().Get(Id("ra")).Get(Cctv.Password)!.Value);
        var after = SealedValues(path);
        Assert.IsTrue(after.Keys.Order().SequenceEqual(before.Keys.Order()));
        Assert.IsTrue(after.Values.All(v => v.AsSpan(0, 4).SequenceEqual(SHA256.HashData(@new).AsSpan(0, 4))), "sealed again with the new key");
        using (var db = Open(path))
            Assert.AreEqual($"Key.{Convert.ToHexStringLower(SHA256.HashData(@new)[..4])}", Scalar(db, "SELECT group_concat(Name) FROM Store WHERE Name LIKE 'Key.%'"), "and the old one's check value is dropped");

        await using (var server = await StartAsync(path, [@new]))
            Assert.AreEqual("x", server.Engine.Read().Get(Id("ada")).Get(Core.Password)!.Value);
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [other]));   // before any fact is given
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [old]));
    }

    [TestMethod]
    public async Task A_server_has_one_or_more_keys_of_256_bits()
    {
        using var folder = new Folder();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => SqliteStore.OpenAsync(folder.File("strom.db"), []));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => SqliteStore.OpenAsync(folder.File("strom.db"), [NewKey(), new byte[16]]));   // which AES-GCM would take, as AES-128
        await using (await StartAsync(folder.File("strom.db"), [NewKey()]))   // and nothing stays taken
        {
        }
    }

    [TestMethod]
    public async Task A_file_in_which_nothing_was_sealed_holds_no_check_value_and_starts_with_any_key()
    {
        using var folder = new Folder();
        var path = folder.File("strom.db");
        await using (var server = await StartAsync(path, [NewKey()], setup: s => s.Load(Committer.Module)))
        {
            await server.Engine.DoAsync(Committer.Create);
            await server.Engine.DoAsync(s => s.Set(Committer.Counters[0], Committer.Count, 1));
        }
        using (var db = Open(path))
            Assert.AreEqual(0L, Scalar(db, "SELECT count(*) FROM Store WHERE Name LIKE 'Key.%'"));
        await using (var server = await StartAsync(path, [NewKey()], setup: s => s.Load(Committer.Module)))
            Assert.AreEqual(1, server.Engine.Read().Get(Committer.Counters[0]).Get(Committer.Count));
    }

    [TestMethod]
    public async Task A_store_opened_to_forget_a_lost_key_turns_what_it_sealed_into_nothing_with_no_commit()
    {
        using var folder = new Folder();
        var (path, lost, other) = (folder.File("strom.db"), NewKey(), NewKey());
        long last;
        await using (var server = await StartAsync(path, [lost], fill: true))
            last = server.Engine.Sequence;

        await using (var server = await StartAsync(path, [other], forgetLost: true))
        {
            Assert.AreEqual(string.Join(", ", Passwords.Select(p => $"{p.Node} {p.Property}").Order()), string.Join(", ", server.Store.Lost.Select(f => $"{NameOf(f.Node)} {f.Property}").Order()));
            Assert.IsNull(server.Engine.Read().Get(Id("ada")).Get(Core.Password));
        }
        using (var db = Open(path))
        {
            Assert.AreEqual(last, Scalar(db, "SELECT Value FROM Store WHERE Name = 'Last'"), "forgetting is no commit");
            Assert.AreEqual(last, Scalar(db, "SELECT max(Number) FROM Commits"), "and has no record");
            Assert.AreEqual(0L, Scalar(db, "SELECT count(*) FROM Facts WHERE Sealed IS NOT NULL"));
            Assert.AreEqual(0L, Scalar(db, "SELECT count(*) FROM Store WHERE Name LIKE 'Key.%'"), "the lost key's check value is dropped");
        }

        await using (var server = await StartAsync(path, [other]))   // then the secrets are entered again
            await server.Engine.DoAsync(s => s.Set(Id("ada"), Core.Password, new Secret("y")));
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [lost]));
        await using (var server = await StartAsync(path, [other]))
            Assert.AreEqual("y", server.Engine.Read().Get(Id("ada")).Get(Core.Password)!.Value);
    }

    [TestMethod]
    public async Task A_check_value_that_does_not_open_is_as_a_key_that_is_missing_and_the_key_gets_one_again()
    {
        using var folder = new Folder();
        var (path, key, other) = (folder.File("strom.db"), NewKey(), NewKey());
        await using (await StartAsync(path, [key], fill: true))
        {
        }
        using (var db = Open(path))
            Scalar(db, "UPDATE Store SET Value = zeroblob(length(Value)) WHERE Name LIKE 'Key.%'");
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [key]));

        await using (var server = await StartAsync(path, [key], forgetLost: true))
        {
            Assert.HasCount(Passwords.Length, server.Store.Lost);
            await server.Engine.DoAsync(s => s.Set(Id("ada"), Core.Password, new Secret("y")));
        }
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => SqliteStore.OpenAsync(path, [other]));   // as the key has a check value again
        await using (var server = await StartAsync(path, [key]))
            Assert.AreEqual("y", server.Engine.Read().Get(Id("ada")).Get(Core.Password)!.Value);
    }

    [TestMethod]
    public async Task A_secret_of_a_module_that_is_not_loaded_is_given_open_and_stays_sealed_on_disk_until_its_cell_is_written_again()
    {
        using var folder = new Folder();
        var (path, keys) = (folder.File("strom.db"), new[] { NewKey() });
        await using (await StartAsync(path, keys, fill: true))
        {
        }
        var before = SealedValues(path);

        await using (var store = await SqliteStore.OpenAsync(path, keys))
        {
            var engine = await new Server(store).StartAsync();
            Assert.AreEqual("\"device\"", engine.Read().World[Cell.Fact(Id("ra"), Cctv.Password.Name)]?.ToJson(), "given open, as a fact that no declaration speaks of (W12)");
            await engine.DoAsync(s => s.Set(Id("ada"), Core.Password, new Secret("y")));
        }
        var after = SealedValues(path);
        Assert.IsTrue(after[(Id("ra"), Cctv.Password.Name)].SequenceEqual(before[(Id("ra"), Cctv.Password.Name)]), "as it was");
        Assert.IsFalse(after[(Id("ada"), Core.Password.Name)].SequenceEqual(before[(Id("ada"), Core.Password.Name)]));

        await using var server = await StartAsync(path, keys);
        Assert.AreEqual("device", server.Engine.Read().Get(Id("ra")).Get(Cctv.Password)!.Value);
    }

    // ---- the file as it is on disk ----

    public static byte[] Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static bool Contains(byte[] bytes, string text) => bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;

    public static Dictionary<(Uuid Node, string Property), byte[]> SealedValues(string path)
    {
        using var db = Open(path);
        using var read = db.CreateCommand();
        read.CommandText = "SELECT Node, Property, Sealed FROM Facts WHERE Sealed IS NOT NULL";
        using var row = read.ExecuteReader();
        Dictionary<(Uuid, string), byte[]> found = [];
        while (row.Read())
            found.Add((new Uuid(row.GetFieldValue<byte[]>(0)), row.GetString(1)), row.GetFieldValue<byte[]>(2));
        return found;
    }

    private static byte[] SealedValue(SqliteConnection db, string node, string property)
    {
        using var read = db.CreateCommand();
        read.CommandText = "SELECT Sealed FROM Facts WHERE Node = $node AND Property = $property AND Key = ''";
        read.Parameters.AddWithValue("$node", Id(node).ToByteArray());
        read.Parameters.AddWithValue("$property", property);
        return (byte[])read.ExecuteScalar()!;
    }

    private static void SetSealedValue(SqliteConnection db, string node, string property, byte[] value)
    {
        using var write = db.CreateCommand();
        write.CommandText = "UPDATE Facts SET Sealed = $sealed WHERE Node = $node AND Property = $property AND Key = ''";
        write.Parameters.AddWithValue("$sealed", value);
        write.Parameters.AddWithValue("$node", Id(node).ToByteArray());
        write.Parameters.AddWithValue("$property", property);
        Assert.AreEqual(1, write.ExecuteNonQuery());
    }
}
