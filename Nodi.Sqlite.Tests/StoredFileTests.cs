using System.Security.Cryptography;
using System.Text.Json;
using static Nodi.Tests.FileServer;
using static Nodi.Tests.Filer;
using static Nodi.Tests.Folder;
using static Nodi.Tests.Papers;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>P9, and P8 for files: the bytes are in a folder next to the database, in which there is every file that a fact names, and after a start no other (Files' B7 and B8).</summary>
[TestClass]
public sealed class StoredFileTests
{
    /// <summary>A server with <see cref="Papers"/>, and the sites of <see cref="Filer"/> in a new file.</summary>
    private static async Task<FileServer> StartAsync(string path, byte[] key, TimeProvider? time = null)
    {
        var server = await FileServer.StartAsync(path, [key], setup: LoadInto, time: time);
        server.Store.FileNotDeleted = (file, e) => Console.WriteLine($"{file} is not deleted: {e.Message}");   // so that a test that fails says so
        if (server.Engine.Read().Find(Sites[0]) is null)
            await server.Engine.DoAsync(Filer.Fill);
        return server;
    }

    /// <summary>The files that the facts in a database name, read without the store.</summary>
    private static Dictionary<Uuid, FileRef> Named(string path)
    {
        Dictionary<Uuid, FileRef> named = [];
        using var db = Folder.Open(path);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT Json, File FROM Facts WHERE Property IN ('Paper.FloorPlan', 'Paper.Pictures', 'Paper.Private') AND Json IS NOT NULL";
        using var row = command.ExecuteReader();
        while (row.Read())
        {
            var file = JsonSerializer.Deserialize<FileRef>(row.GetString(0), NodiJson.Options)!;
            Assert.AreEqual(file.Id, new Uuid(row.GetFieldValue<byte[]>(1)));
            named[file.Id] = file;
        }
        return named;
    }

    /// <summary>Everything in the folder of the files, by its path in it.</summary>
    private static List<string> InFolder(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private static string NameOf(Uuid file)
    {
        var digits = Convert.ToHexString(file.ToByteArray()).ToLowerInvariant();
        return $"{digits[..2]}/{digits}";
    }

    private static List<string> NamesOf(IEnumerable<Uuid> files) => [.. files.Select(NameOf).Order(StringComparer.Ordinal)];

    /// <summary>The folder holds exactly these files, each complete.</summary>
    private static void HoldsExactly(string folder, IReadOnlyCollection<FileRef> files)
    {
        CollectionAssert.AreEqual(NamesOf(files.Select(f => f.Id)), InFolder(folder));
        foreach (var file in files)
            Assert.IsTrue(File.ReadAllBytes(Path.Combine(folder, NameOf(file.Id))).AsSpan().SequenceEqual(Content(file.Size)), "each is complete");
    }

    private static async Task EventuallyAsync(Func<bool> condition, string what)
    {
        for (var end = DateTime.UtcNow + Machine.More(TimeSpan.FromSeconds(10)); !condition(); await Task.Delay(5))
            Assert.IsLessThan(end, DateTime.UtcNow, what);
    }

    private static Task EventuallyHoldsAsync(string folder, IReadOnlyCollection<Uuid> files, string what = "the folder holds exactly these files")
        => EventuallyAsync(() => InFolder(folder).SequenceEqual(NamesOf(files)), what);

    // ---- crashes and failures ----

    [TestMethod]
    public async Task A_server_killed_at_random_moments_has_every_file_that_a_fact_names_and_after_the_start_no_other()
    {
        var found = await Task.WhenAll(Enumerable.Range(1, 4).Select(seed => KillAgainAndAgainAsync(seed, runs: 50)));
        Assert.IsGreaterThan(60, found.Sum(f => f.Left), "many kills leave files that no fact names");
        Assert.IsGreaterThan(5, found.Sum(f => f.Partial), "and some leave files that are not complete");
        Assert.IsGreaterThan(300, found.Sum(f => f.Named));
    }

    /// <returns>How many runs left files that no fact names, and files that were not complete; and how many files facts named, over all runs.</returns>
    private static async Task<(int Left, int Partial, int Named)> KillAgainAndAgainAsync(int seed, int runs)
    {
        using var folder = new Folder();
        var (path, key, random) = (folder.File("nodi.db"), RandomNumberGenerator.GetBytes(32), new Random(seed));
        var (stored, left, partial, all) = (0L, 0, 0, 0);
        for (var run = 0; run < runs; run++)
        {
            var (lines, _) = await CrashTests.RunAndKillAsync(["file", path, Convert.ToHexString(key)], onceStarted: random.Next(4) > 0, TimeSpan.FromMilliseconds(random.Next(400)));
            stored = lines.Where(l => l.StartsWith("stored ", StringComparison.Ordinal)).Select(l => long.Parse(l[7..^1])).Append(stored).Max();
            if (!File.Exists(path) || !Directory.Exists(path + "-files"))
                continue;   // it was killed before it had created them
            var before = InFolder(path + "-files");

            await using (var store = await SqliteStore.OpenAsync(path, [key]))
            {
                Assert.IsEmpty(store.MissingFiles);
                Assert.IsGreaterThanOrEqualTo(stored, await store.LoadAsync(_ => { }, CancellationToken.None));
            }
            var named = Named(path);
            HoldsExactly(path + "-files", named.Values);
            left += before.Count > named.Count ? 1 : 0;
            partial += before.Any(f => f.EndsWith(".partial", StringComparison.Ordinal)) ? 1 : 0;
            all += named.Count;
        }
        return (left, partial, all);
    }

    [TestMethod]
    public async Task Whatever_step_of_an_upload_or_a_commit_the_disk_fails_no_fact_names_a_file_that_is_not_there()
    {
        using var folder = new Folder();
        var (path, key, random) = (folder.File("nodi.db"), NewKey(), new Random(3));
        int[] outcomes = [0, 0, 0, 0];   // nothing failed, the upload failed, the disk did not have the commit, the disk had it
        for (var round = 0; round < 200; round++)
        {
            var (time, site, steps, outcome) = (new TestTime(), Randomly.Pick(random, Sites), 0, 0);
            FileRef? file = null;
            await using (var server = await StartAsync(path, key, time))
            {
                var (engine, store, was) = (server.Engine, server.Store, server.Engine.Read().Get(site).Get(FloorPlan));
                var before = InFolder(path + "-files");
                var (ofUpload, afterTheEnd, failAt) = (random.Next(3) == 0, random.Next(2) == 0, random.Next(1, 10));
                if (ofUpload)
                {
                    store.FileDisk = () => { if (++steps == failAt) throw new IOException("The disk failed."); };
                    try
                    {
                        file = await UploadAsync(engine, site, FloorPlan, random.Next(300_000));
                    }
                    catch (IOException)
                    {
                        CollectionAssert.AreEqual(before, InFolder(path + "-files"), "nothing remains of it");
                        outcome = 1;
                    }
                    store.FileDisk = null;
                }
                file ??= await UploadAsync(engine, site, FloorPlan, random.Next(100_000));

                if (!ofUpload)
                {
                    steps = 0;
                    store.Disk = ended =>
                    {
                        if (ended ? afterTheEnd : !afterTheEnd && ++steps == failAt)
                        {
                            outcome = ended ? 3 : 2;
                            throw new IOException("The disk failed.");
                        }
                    };
                }
                try
                {
                    await CommitAsync(engine, s => s.Set(site, FloorPlan, file));
                }
                catch (IOException)
                {
                    store.Disk = null;
                    Assert.AreEqual(was, engine.Read().Get(site).Get(FloorPlan), "for everyone, the commit has not happened");
                    time.Now += TimeSpan.FromHours(1);   // no one has used the file, as far as the engine knows
                    await Task.Delay(20);
                    Assert.IsTrue(store.Files.Holds(file.Id), "but the disk may have the commit that names it");
                    if (outcome == 3)
                        await Assert.ThrowsExactlyAsync<RestartNeededException>(() => CommitAsync(engine, s => s.Set(site, Core.Name, "x")));
                    else
                    {
                        await CommitAsync(engine, s => s.Set(site, Core.Name, $"{round}"));
                        await EventuallyAsync(() => !store.Files.Holds(file.Id), "after a commit that is stored, it is known that the disk did not have the one that failed");
                    }
                }
                store.Disk = null;
            }
            outcomes[outcome]++;

            await using (var store = await SqliteStore.OpenAsync(path, [key]))
                Assert.IsEmpty(store.MissingFiles);
            HoldsExactly(path + "-files", Named(path).Values);
            Assert.AreEqual(outcome != 2, Named(path).ContainsKey(file.Id));
        }
        Assert.IsTrue(outcomes.All(n => n > 15), string.Join(", ", outcomes));
    }

    [TestMethod]
    public async Task A_file_whose_new_name_was_lost_when_the_power_failed_gets_it_at_the_start()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        FileRef plan, picture;
        string at;
        await using (var server = await StartAsync(path, key))
        {
            (plan, picture) = (await UploadAsync(server.Engine, Sites[0], FloorPlan, 1_000), await UploadAsync(server.Engine, Sites[0], Pictures, 10));
            await CommitAsync(server.Engine, s => { s.Set(Sites[0], FloorPlan, plan); s.Put(Sites[0], Pictures, "k", picture); });
            at = server.Store.Files.PathOf(plan.Id);
        }
        File.Move(at, at + ".partial");
        File.WriteAllBytes(Path.Combine(path + "-files", NameOf(picture.Id) + ".partial"), [1, 2, 3]);   // this one is there, so what else there is of it is nothing
        await using (var server = await StartAsync(path, key))
        {
            Assert.IsEmpty(server.Store.MissingFiles);
            await using var bytes = server.Engine.OpenFile(Id("boss"), Sites[0], FloorPlan, plan.Id);
            Assert.AreEqual(1_000, bytes.Length);
        }
        HoldsExactly(path + "-files", [plan, picture]);
    }

    // ---- deleting ----

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task After_each_commit_the_folder_holds_the_files_that_facts_name_and_those_that_are_unused(int seed)
    {
        using var folder = new Folder();
        var (path, key, time, random) = (folder.File("nodi.db"), NewKey(), new TestTime(), new Random(seed));
        var (server, ever, replaced, unused) = (await StartAsync(path, key, time), new HashSet<Uuid>(), 0, 0);
        for (var i = 0; i < 150; i++)
        {
            await ChangeAsync(server.Engine, random);
            var named = Named(path).Keys.ToHashSet();
            ever.UnionWith(named);
            Assert.IsTrue(named.All(server.Store.Files.Holds));
            await EventuallyAsync(() => server.Store.Files.Files().All(f => named.Contains(f.File) || !ever.Contains(f.File)), "a file that no fact names any more is deleted");
            replaced = ever.Count - named.Count;
            unused += server.Store.Files.Files().Count() > named.Count ? 1 : 0;
            if (random.Next(10) == 0)
            {
                time.Now += TimeSpan.FromHours(1);
                await EventuallyHoldsAsync(path + "-files", named, "one that is still unused after an hour is deleted too");
            }
            else if (random.Next(10) == 0)
            {
                await server.DisposeAsync();
                server = await StartAsync(path, key, time);
                CollectionAssert.AreEqual(NamesOf(named), InFolder(path + "-files"), "an unused file does not survive a restart");
            }
        }
        await server.DisposeAsync();
        Assert.IsTrue(replaced > 40 && unused > 10, $"{replaced}, {unused}");
    }

    [TestMethod]
    public async Task A_file_in_several_cells_is_deleted_with_the_last_of_them_whether_or_not_its_module_is_loaded()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        FileRef shared, alone, kept;
        await using (var server = await StartAsync(path, key))
        {
            var engine = server.Engine;
            (shared, alone, kept) = (await UploadAsync(engine, Sites[0], FloorPlan, 10), await UploadAsync(engine, Sites[1], Pictures, 20), await UploadAsync(engine, Sites[2], FloorPlan, 30));
            await CommitAsync(engine, s => { s.Set(Sites[0], FloorPlan, shared); s.Put(Sites[1], Pictures, "k", alone); s.Set(Sites[2], FloorPlan, kept); });
            await CommitAsync(engine, s => s.Set(Sites[2], Private, shared));
            await CommitAsync(engine, s => s.Clear(Sites[0], FloorPlan));
            await Task.Delay(50);
            HoldsExactly(path + "-files", [shared, alone, kept]);
        }
        await using (var without = await FileServer.StartAsync(path, [key]))   // without the module, whose facts still name them
        {
            HoldsExactly(path + "-files", [shared, alone, kept]);
            await without.Engine.DoAsync(s => s.Delete(Sites[1]));
            await EventuallyHoldsAsync(path + "-files", [shared.Id, kept.Id]);
        }
        await using (var server = await StartAsync(path, key))
        {
            Assert.AreEqual((shared, kept), (server.Engine.Read().Get(Sites[2]).Get(Private), server.Engine.Read().Get(Sites[2]).Get(FloorPlan)));
            await CommitAsync(server.Engine, s => s.Clear(Sites[2], Private));
            await EventuallyHoldsAsync(path + "-files", [kept.Id]);
        }
        await using (var without = await FileServer.StartAsync(path, [key]))
        {
            await without.Engine.ForgetAsync("Paper");
            await EventuallyHoldsAsync(path + "-files", []);
        }
    }

    [TestMethod]
    public async Task A_file_that_is_deleted_while_someone_reads_it_is_read_to_its_end()
    {
        using var folder = new Folder();
        await using var server = await StartAsync(folder.File("nodi.db"), NewKey());
        var plan = await UploadAsync(server.Engine, Sites[0], FloorPlan, 200_000);
        await CommitAsync(server.Engine, s => s.Set(Sites[0], FloorPlan, plan));
        await using var bytes = server.Engine.OpenFile(Id("boss"), Sites[0], FloorPlan, plan.Id);
        var read = new byte[200_000];
        await bytes.ReadExactlyAsync(read.AsMemory(0, 1_000));
        await CommitAsync(server.Engine, s => s.Clear(Sites[0], FloorPlan));
        await EventuallyAsync(() => server.Store.Open(plan.Id) is null, "it is deleted");
        await bytes.ReadExactlyAsync(read.AsMemory(1_000));
        Assert.IsTrue(read.AsSpan().SequenceEqual(Content(200_000)));
        bytes.Position = 100;
        Assert.AreEqual(Content(200_000)[100], bytes.ReadByte(), "it can seek");
    }

    [TestMethod]
    public async Task A_file_that_cannot_be_deleted_is_reported_and_deleted_later()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        System.Collections.Concurrent.ConcurrentQueue<Uuid> reported = [];
        FileRef[] files;
        string inTheWay;
        await using (var server = await StartAsync(path, key))
        {
            server.Store.FileNotDeleted = (file, e) => { Assert.IsNotNull(e); reported.Enqueue(file); };
            files = [.. await Task.WhenAll(Enumerable.Range(1, 3).Select(size => UploadAsync(server.Engine, Sites[0], Pictures, size)))];
            await CommitAsync(server.Engine, s => { for (var i = 0; i < files.Length; i++) s.Put(Sites[0], Pictures, $"{i}", files[i]); });
            inTheWay = server.Store.Files.PathOf(files[0].Id) + ".partial";
            Directory.CreateDirectory(inTheWay);   // a folder, which File.Delete does not delete
            await CommitAsync(server.Engine, s => s.Remove(Sites[0], Pictures, "0"));
            await EventuallyAsync(() => reported.Contains(files[0].Id), "it is reported");
            for (var i = 0; i < 5; i++)
                await CommitAsync(server.Engine, s => s.Set(Sites[0], Core.Name, $"{i}"));
            await Task.Delay(50);
            Assert.HasCount(1, reported, "a commit that deletes no file does not try again");
            await CommitAsync(server.Engine, s => s.Remove(Sites[0], Pictures, "1"));
            await EventuallyAsync(() => reported.Count == 2 && server.Store.Open(files[1].Id) is null, "the next is deleted, and it is tried again");
            server.Store.Delete(files[1].Id);
            await EventuallyAsync(() => reported.Count == 3, "and with each deletion");
            Directory.Delete(inTheWay);
            File.WriteAllBytes(inTheWay, [1]);
            await CommitAsync(server.Engine, s => s.Remove(Sites[0], Pictures, "2"));
            await EventuallyHoldsAsync(path + "-files", []);
            Assert.HasCount(3, reported);
        }

        // at a start, which it does not stop
        File.WriteAllBytes(Path.Combine(path + "-files", NameOf(files[0].Id)), [1]);
        Directory.CreateDirectory(inTheWay);
        await using (var server = await StartAsync(path, key))
        {
            server.Store.FileNotDeleted = (file, _) => reported.Enqueue(file);
            Directory.Delete(inTheWay);
            File.WriteAllBytes(inTheWay, [1]);
            server.Store.Delete(files[1].Id);   // the next one, which is not there any more
            await EventuallyHoldsAsync(path + "-files", []);
        }
    }

    [TestMethod]
    public async Task A_file_is_deleted_later_if_the_database_cannot_tell_whether_a_fact_names_it()
    {
        using var folder = new Folder();
        var path = folder.File("nodi.db");
        await using var server = await StartAsync(path, NewKey());
        System.Collections.Concurrent.ConcurrentQueue<Uuid> reported = [];
        server.Store.FileNotDeleted = (file, _) => reported.Enqueue(file);
        var files = await Task.WhenAll(Enumerable.Range(1, 2).Select(size => UploadAsync(server.Engine, Sites[0], Pictures, size)));
        void Rename(string from, string to)
        {
            using var db = Folder.Open(path);
            using var command = db.CreateCommand();
            command.CommandText = $"ALTER TABLE {from} RENAME TO {to}";
            command.ExecuteNonQuery();
        }
        Rename("Facts", "Unreadable");
        server.Store.Delete(files[0].Id);
        await EventuallyAsync(() => reported.Contains(files[0].Id), "it is reported");
        Assert.IsTrue(server.Store.Files.Holds(files[0].Id));
        Rename("Unreadable", "Facts");
        server.Store.Delete(files[1].Id);
        await EventuallyHoldsAsync(path + "-files", []);
        Assert.HasCount(1, reported);
    }

    [TestMethod]
    public async Task What_is_left_of_a_failed_upload_is_deleted_later_if_it_cannot_be_deleted_at_once()
    {
        using var folder = new Folder();
        await using var server = await StartAsync(folder.File("nodi.db"), NewKey());
        System.Collections.Concurrent.ConcurrentQueue<Uuid> reported = [];
        server.Store.FileNotDeleted = (file, _) => reported.Enqueue(file);
        var (failed, steps) = (Uuid.NewRandom(), 0);
        var inTheWay = server.Store.Files.PathOf(failed) + ".partial";
        server.Store.FileDisk = () =>
        {
            if (++steps < 4)
                return;
            File.Delete(inTheWay);   // all of its bytes are written, but it does not have its own name yet
            Directory.CreateDirectory(inTheWay);
            throw new IOException("The disk failed.");
        };
        await Assert.ThrowsExactlyAsync<IOException>(() => server.Store.CreateAsync(failed, new MemoryStream(Content(10)), CancellationToken.None));
        server.Store.FileDisk = null;
        await EventuallyAsync(() => reported.Contains(failed), "it is reported");
        Directory.Delete(inTheWay);
        File.WriteAllBytes(inTheWay, [1]);
        server.Store.Delete(Uuid.NewRandom());   // one that was never there, which is not reported
        await EventuallyHoldsAsync(folder.File("nodi.db-files"), []);
        Assert.AreEqual(failed, reported.Single());
    }

    // ---- the folder ----

    [TestMethod]
    public async Task The_name_of_a_file_is_its_id_and_what_has_another_name_is_left_alone()
    {
        using var folder = new Folder();
        var (path, key, files) = (folder.File("nodi.db"), NewKey(), folder.File("nodi.db-files"));
        FileRef plan;
        await using (var server = await StartAsync(path, key))
        {
            Assert.IsEmpty(InFolder(files));
            Assert.IsNull(server.Store.Open(Uuid.NewRandom()));
            plan = await UploadAsync(server.Engine, Sites[0], FloorPlan, 10);
            await CommitAsync(server.Engine, s => s.Set(Sites[0], FloorPlan, plan));
        }
        var hex = Convert.ToHexString(plan.Id.ToByteArray()).ToLowerInvariant();
        CollectionAssert.AreEqual(new[] { $"{hex[..2]}/{hex}" }, InFolder(files));

        var digits = string.Concat(Enumerable.Repeat("ab", 16));
        string[] others = ["notes.txt", digits, "ab/notes.txt", $"ab/{digits[..31]}", $"ab/{digits}c", $"ab/{digits}.png", $"ab/{digits}.partial.partial", $"ab/{digits[..31]}g", $"cd/{digits}", $"x/{digits}", $"ab/more/{digits}"];
        string[] unnamed = [$"ab/{digits}", $"ab/{digits[..30]}00.partial"];
        foreach (var name in others.Concat(unnamed))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(files, name))!);
            File.WriteAllBytes(Path.Combine(files, name), [1]);
        }
        await using (await StartAsync(path, key))
            CollectionAssert.AreEqual(others.Append($"{hex[..2]}/{hex}").Order(StringComparer.Ordinal).ToList(), InFolder(files));
        var upper = $"ab/ab{digits[2..].ToUpperInvariant()}";   // which Windows takes for the same name as one of the unnamed
        File.WriteAllBytes(Path.Combine(files, upper), [1]);
        await using (await StartAsync(path, key))
            Assert.Contains(upper, InFolder(files));
    }

    [TestMethod]
    public async Task A_file_that_is_not_there_is_reported_and_there_again_once_it_is_copied_back()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        FileRef plan, picture;
        await using (var server = await StartAsync(path, key))
        {
            (plan, picture) = (await UploadAsync(server.Engine, Sites[0], FloorPlan, 10), await UploadAsync(server.Engine, Sites[1], Pictures, 20));
            await CommitAsync(server.Engine, s => { s.Set(Sites[0], FloorPlan, plan); s.Put(Sites[1], Pictures, "k", picture); });
            Assert.IsEmpty(server.Store.MissingFiles);
        }
        var at = Path.Combine(path + "-files", NameOf(picture.Id));
        File.Move(at, folder.File("elsewhere"));
        await using (var server = await StartAsync(path, key))
        {
            var missing = server.Store.MissingFiles.Single();
            Assert.AreEqual((Sites[1], Pictures.Name, "k", picture), (missing.Node, missing.Property, missing.Key, JsonSerializer.Deserialize<FileRef>(missing.Json!, NodiJson.Options)));
            Assert.AreEqual(picture, server.Engine.Read().Get(Sites[1]).Get(Pictures)["k"]);
            Assert.AreEqual("Nodi.NoFile", Assert.ThrowsExactly<Refused>(() => server.Engine.OpenFile(Id("boss"), Sites[1], Pictures, picture.Id)).Name);
            File.Move(folder.File("elsewhere"), at);
            await using var bytes = server.Engine.OpenFile(Id("boss"), Sites[1], Pictures, picture.Id);
            Assert.AreEqual(20, bytes.Length);
        }

        // the whole folder, as if its disk were not mounted
        Directory.Move(path + "-files", folder.File("unmounted"));
        await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(() => SqliteStore.OpenAsync(path, [key]));
        Assert.IsFalse(Directory.Exists(path + "-files"));
        Directory.Move(folder.File("unmounted"), path + "-files");   // the store has released the database
        await using (await StartAsync(path, key))
            HoldsExactly(path + "-files", [plan, picture]);
    }

    [TestMethod]
    public async Task A_folder_is_created_where_no_fact_names_a_file_and_a_new_database_is_not_created_next_to_the_files_of_another()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        FileRef plan;
        await using (await StartAsync(path, key))
        {
        }
        Directory.Delete(path + "-files", recursive: true);
        await using (var server = await StartAsync(path, key))
        {
            plan = await UploadAsync(server.Engine, Sites[0], FloorPlan, 10);
            await CommitAsync(server.Engine, s => s.Set(Sites[0], FloorPlan, plan));
        }
        File.Move(path, folder.File("moved.db"));
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SqliteStore.OpenAsync(path, [key]));
            HoldsExactly(path + "-files", [plan]);
        }
        File.Move(folder.File("moved.db"), path, overwrite: true);
        await using (await StartAsync(path, key))
            HoldsExactly(path + "-files", [plan]);
    }

    // ---- closing ----

    /// <summary>Never ends, and does not notice that it is cancelled.</summary>
    private sealed class Endless(TaskCompletionSource read) : MemoryStream
    {
        private int _reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            if (_reads++ < 2)
                return 1_000;
            read.TrySetResult();
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return 0;
        }
    }

    [TestMethod]
    public async Task A_store_that_is_closed_gives_up_the_files_that_are_being_created()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        var server = await StartAsync(path, key);
        var reads = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource()).ToList();
        var creating = reads.Select(r => server.Store.CreateAsync(Uuid.NewRandom(), new Endless(r), CancellationToken.None)).ToList();
        await Task.WhenAll(reads.Select(r => r.Task));
        Assert.HasCount(3, InFolder(path + "-files"));
        using (var cancelling = new CancellationTokenSource())
        {
            var reading = new TaskCompletionSource();
            var cancelled = server.Store.CreateAsync(Uuid.NewRandom(), new Endless(reading), cancelling.Token);
            await reading.Task;
            await cancelling.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Assert.HasCount(3, InFolder(path + "-files"), "nothing remains of it");
        }

        await Task.WhenAll(server.DisposeAsync().AsTask(), server.DisposeAsync().AsTask());
        Assert.IsTrue(creating.All(c => c.IsCompleted), "when the database is released, nothing writes to the folder any more");
        foreach (var one in creating)
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => one);
        Assert.IsEmpty(InFolder(path + "-files"));
        server.Store.FileDisk = () => Assert.Fail("The folder can be another server's by now.");
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => server.Store.CreateAsync(Uuid.NewRandom(), new MemoryStream(), CancellationToken.None));
        server.Store.Delete(Uuid.NewRandom());   // which never throws
        Assert.IsEmpty(InFolder(path + "-files"));
    }

    [TestMethod]
    public async Task A_store_that_is_closed_releases_the_database_when_it_changes_nothing_in_the_folder_any_more()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        using var reached = new SemaphoreSlim(0);
        using var go = new SemaphoreSlim(0);
        async Task CloseAsync(FileServer server)
        {
            var closing = server.DisposeAsync().AsTask();
            Assert.AreNotSame(closing, await Task.WhenAny(closing, Task.Delay(100)));
            Assert.ThrowsExactly<IOException>(() => new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
            go.Release();
            await closing;
        }

        // while a file is being created
        var server = await StartAsync(path, key);
        var files = await Task.WhenAll(Enumerable.Range(1, 3).Select(size => UploadAsync(server.Engine, Sites[0], Pictures, size)));
        await CommitAsync(server.Engine, s => { for (var i = 0; i < files.Length; i++) s.Put(Sites[0], Pictures, $"{i}", files[i]); });
        server.Store.FileDisk = () => { reached.Release(); go.Wait(); };
        var creating = Task.Run(() => server.Store.CreateAsync(Uuid.NewRandom(), new MemoryStream(Content(10)), CancellationToken.None));
        await reached.WaitAsync();
        await CloseAsync(server);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => creating);
        HoldsExactly(path + "-files", files);

        // while files are being deleted, one at a time
        server = await StartAsync(path, key);
        var inTheWay = server.Store.Files.PathOf(files[0].Id) + ".partial";
        Directory.CreateDirectory(inTheWay);
        server.Store.FileNotDeleted = (_, _) => { reached.Release(); go.Wait(); };
        await CommitAsync(server.Engine, s => s.Remove(Sites[0], Pictures, "0"));
        await reached.WaitAsync();
        await CommitAsync(server.Engine, s => s.Remove(Sites[0], Pictures, "1"));
        await CloseAsync(server);
        Directory.Delete(inTheWay);
        HoldsExactly(path + "-files", files[1..]);   // the next start deletes the second one
        await using (await StartAsync(path, key))
            HoldsExactly(path + "-files", files[2..]);
    }

    // ---- backups ----

    /// <summary>Restores a backup as the documents say: the copy of the database, and a copy of the folder that the backups share.</summary>
    private static string Restore(Folder folder, string backup, string name)
    {
        var restored = folder.File(name);
        File.Copy(backup, restored);
        var files = Path.Combine(Path.GetDirectoryName(backup)!, "files");
        foreach (var file in InFolder(files))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(restored + "-files", file))!);
            File.Copy(Path.Combine(files, file), Path.Combine(restored + "-files", file));
        }
        return restored;
    }

    [TestMethod]
    public async Task Backups_made_while_files_are_uploaded_replaced_and_deleted_have_every_file_that_their_facts_name()
    {
        using var folder = new Folder();
        var (path, key, time) = (folder.File("nodi.db"), NewKey(), new TestTime());
        Directory.CreateDirectory(folder.File("backups"));
        List<string> backups = [];
        await using (var server = await StartAsync(path, key, time))
        {
            using var stop = new CancellationTokenSource();
            var changing = Enumerable.Range(1, 3).Select(seed => Task.Run(async () =>
            {
                for (var random = new Random(seed); !stop.IsCancellationRequested;)
                {
                    try
                    {
                        await ChangeAsync(server.Engine, random);
                    }
                    catch (Refused)
                    {
                    }
                }
            })).ToList();
            for (var i = 0; i < 12; i++)
            {
                await Task.Delay(30);
                backups.Add(Path.Combine(folder.File("backups"), $"{i}.db"));
                await server.Store.BackupAsync(backups[^1]);
            }
            await Task.WhenAll(Enumerable.Range(12, 3).Select(i => server.Store.BackupAsync(Path.Combine(folder.File("backups"), $"{i}.db"))));   // at the same time
            backups.AddRange(Enumerable.Range(12, 3).Select(i => Path.Combine(folder.File("backups"), $"{i}.db")));
            await stop.CancelAsync();
            await Task.WhenAll(changing);
            time.Now += TimeSpan.FromHours(1);
            await EventuallyHoldsAsync(path + "-files", [.. Named(path).Keys], "what could not be deleted during a backup is deleted after it");
        }
        Assert.IsFalse(InFolder(Path.Combine(folder.File("backups"), "files")).Any(f => f.EndsWith(".partial", StringComparison.Ordinal)));
        Assert.IsGreaterThan(20, backups.SelectMany(b => Named(b).Keys).Distinct().Count());
        foreach (var backup in backups)
        {
            var restored = Restore(folder, backup, $"restored {Path.GetFileName(backup)}");
            await using (var store = await SqliteStore.OpenAsync(restored, [key]))
                Assert.IsEmpty(store.MissingFiles);
            HoldsExactly(restored + "-files", Named(backup).Values);
        }
    }

    /// <summary>A server with three files, and a backup of it that waits before one of the steps in which it copies them: five for each file.</summary>
    private static async Task<(FileServer Server, FileRef[] Files, Task Backup, Action GoOn)> CopyingAsync(Folder folder, int waitsAt)
    {
        var server = await StartAsync(folder.File("nodi.db"), NewKey());
        var files = await Task.WhenAll(Enumerable.Range(1, 3).Select(size => UploadAsync(server.Engine, Sites[0], Pictures, size)));
        await CommitAsync(server.Engine, s => { for (var i = 0; i < files.Length; i++) s.Put(Sites[0], Pictures, $"{i}", files[i]); });
        Directory.CreateDirectory(folder.File("backups"));
        var (step, reached, go) = (0, new TaskCompletionSource(), new ManualResetEventSlim());
        server.Store.FileDisk = () =>
        {
            var now = Interlocked.Increment(ref step);
            Assert.IsLessThanOrEqualTo(15, now, "each file is copied once");
            if (now == waitsAt)
            {
                reached.SetResult();
                go.Wait();
            }
        };
        var backup = Task.Run(() => server.Store.BackupAsync(folder.File(Path.Combine("backups", "1.db"))));
        await reached.Task;
        return (server, files, backup, go.Set);
    }

    [TestMethod]
    public async Task A_file_that_a_commit_replaces_while_a_backup_is_being_made_is_copied_and_then_deleted()
    {
        using var folder = new Folder();
        var (server, files, backup, goOn) = await CopyingAsync(folder, waitsAt: 1);
        await using var _ = server;
        await CommitAsync(server.Engine, s => { for (var i = 0; i < files.Length; i++) s.Remove(Sites[0], Pictures, $"{i}"); });
        await Task.Delay(50);
        HoldsExactly(folder.File("nodi.db-files"), files);
        goOn();
        await backup;
        HoldsExactly(folder.File(Path.Combine("backups", "files")), files);
        await EventuallyHoldsAsync(folder.File("nodi.db-files"), []);
    }

    [TestMethod]
    [DataRow(5, DisplayName = "after the first file")]
    [DataRow(11, DisplayName = "before the last file")]
    public async Task A_backup_that_is_being_made_when_the_store_is_closed_fails(int waitsAt)
    {
        using var folder = new Folder();
        var (server, files, backup, goOn) = await CopyingAsync(folder, waitsAt);
        await server.DisposeAsync();
        HoldsExactly(folder.File("nodi.db-files"), files);
        foreach (var file in files)
            File.Delete(Path.Combine(folder.File("nodi.db-files"), NameOf(file.Id)));   // as another server that has the database now can do
        goOn();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => backup);
    }

    [TestMethod]
    public async Task Two_backups_made_in_one_folder_at_the_same_time_copy_each_file_once()
    {
        using var folder = new Folder();
        var (server, files, backup, goOn) = await CopyingAsync(folder, waitsAt: 2);   // when the first file is there in part
        await using var _ = server;
        var other = Task.Run(() => server.Store.BackupAsync(folder.File(Path.Combine("backups", "2.db"))));
        Assert.AreNotSame(other, await Task.WhenAny(other, Task.Delay(200)), "it waits for the files that the first one copies");
        goOn();
        await Task.WhenAll(backup, other);
        HoldsExactly(folder.File(Path.Combine("backups", "files")), files);
    }

    [TestMethod]
    public async Task A_backup_copies_the_files_that_its_facts_name_each_of_them_once()
    {
        using var folder = new Folder();
        var (path, key) = (folder.File("nodi.db"), NewKey());
        Directory.CreateDirectory(folder.File("backups"));
        string Backup(int number) => Path.Combine(folder.File("backups"), $"{number}.db");
        var copies = Path.Combine(folder.File("backups"), "files");
        await using var server = await StartAsync(path, key);
        await server.Store.BackupAsync(Backup(0));
        Assert.IsFalse(Directory.Exists(copies), "no fact names a file yet");

        var (first, second) = (await UploadAsync(server.Engine, Sites[0], FloorPlan, 10), await UploadAsync(server.Engine, Sites[1], FloorPlan, 20));
        await CommitAsync(server.Engine, s => { s.Set(Sites[0], FloorPlan, first); s.Set(Sites[1], FloorPlan, second); });
        var unused = await UploadAsync(server.Engine, Sites[1], FloorPlan, 30);
        await server.Store.BackupAsync(Backup(1));
        HoldsExactly(copies, [first, second]);   // and not the unused one

        // a file that is there is not copied again, and one that is not in the store's folder is left out
        File.WriteAllBytes(Path.Combine(copies, NameOf(first.Id)), [1, 2, 3]);
        File.Delete(Path.Combine(copies, NameOf(second.Id)));
        File.Delete(server.Store.Files.PathOf(second.Id));
        await server.Store.BackupAsync(Backup(2));
        CollectionAssert.AreEqual(new[] { NameOf(first.Id) }, InFolder(copies));
        Assert.AreEqual(3, new FileInfo(Path.Combine(copies, NameOf(first.Id))).Length);
        Assert.IsTrue(server.Store.Files.Holds(unused.Id));
    }
}
