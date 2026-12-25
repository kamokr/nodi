using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Nodi.Tests.Installation;

namespace Nodi.Tests;

/// <summary>Files on a hosted server: its settings, what its own log says about them (H10), what remains when it stops (H8), and the files of its backups (H9).</summary>
[TestClass]
public sealed class FileTests
{
    private static byte[] Bytes(int size) => RandomNumberGenerator.GetBytes(size);

    private static Task<FileRef> UploadAsync(NodiConnection client, byte[] bytes, string name = "a.png")
        => client.UploadAsync(FilePlace.Of(Core.RootId, Work.Picture), name, "image/png", new MemoryStream(bytes));

    private static async Task<byte[]> DownloadAsync(NodiConnection client, FileRef file)
    {
        await using var stream = await client.DownloadAsync(Core.RootId, Work.Picture, file);
        var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    /// <summary>The bytes of the files under a folder, by the id that the name of each says.</summary>
    private static Dictionary<Uuid, byte[]> In(string folder)
        => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f).Length == 32).ToDictionary(f => new Uuid(Convert.FromHexString(Path.GetFileName(f))), File.ReadAllBytes);

    /// <summary>The ids of the files that the facts in a database name, read without the store.</summary>
    private static HashSet<Uuid> NamedIn(string database)
    {
        HashSet<Uuid> named = [];
        using var db = Folder.Open(database);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT Json FROM Facts WHERE Property IN ('Work.Picture', 'Work.Pictures') AND Json IS NOT NULL";
        using var row = command.ExecuteReader();
        while (row.Read())
            named.Add(JsonSerializer.Deserialize<FileRef>(row.GetString(0), NodiJson.Options)!.Id);
        return named;
    }

    private static int Logged(Installation installation, LogLevel level, string text) => installation.Log.Count(l => l.Level == level && l.Text.Contains(text, StringComparison.Ordinal));

    [TestMethod]
    public async Task A_server_serves_files_within_the_limits_of_its_settings()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Files = new() { UnusedFiles = 1, UnusedLifetime = TimeSpan.FromMinutes(10) } };
        var (folder, bytes) = (installation.Database + "-files", Bytes(200_000));
        FileRef picture;
        await using (var app = await installation.StartAsync())
        {
            await using var client = await ConnectAsync(app);
            await UploadAsync(client, bytes);
            Assert.AreEqual("Nodi.TooManyUploads", (await Assert.ThrowsExactlyAsync<Refused>(() => UploadAsync(client, bytes))).Name);
            Assert.HasCount(1, In(folder));
            time.Now += TimeSpan.FromMinutes(10);
            await UntilAsync(() => In(folder).Count == 0, "the unused file is deleted");

            picture = await UploadAsync(client, bytes);
            await client.WriteAsync(w => w.Set(Core.RootId, Work.Picture, picture));
            CollectionAssert.AreEqual(bytes, await DownloadAsync(client, picture));
            RequestEntry? recorded = null;
            await UntilAsync(() => (recorded ??= DownloadIn(client).GetAwaiter().GetResult()) is not null, "the download is in the audit log");
            Assert.Contains($"{picture.Id}", recorded!.Request.Json!);
            await app.StopAsync();
        }
        CollectionAssert.AreEqual(bytes, In(folder)[picture.Id]);
        await using (var app = await installation.StartAsync())
        {
            await using var client = await ConnectAsync(app);
            CollectionAssert.AreEqual(bytes, await DownloadAsync(client, picture));
            await app.StopAsync();
        }

        static async Task<RequestEntry?> DownloadIn(NodiConnection client)
        {
            await foreach (var page in client.ReadLogAsync(new() { Node = Core.RootId }))
            {
                if (page.Entries.OfType<RequestEntry>().FirstOrDefault(e => e.Request.Json?.Contains("download", StringComparison.Ordinal) == true) is { } found)
                    return found;
            }
            return null;
        }
    }

    [TestMethod]
    public async Task What_goes_wrong_with_files_is_in_the_log()
    {
        using var installation = new Installation();
        var folder = installation.Database + "-files";
        string PathOf(FileRef file) => PathIn(folder, file.Id);
        SqliteStore? store = null;
        FileRef first, second;
        await using (var app = await installation.StartAsync(opened: s => store = s))
        {
            await using var client = await ConnectAsync(app);
            store!.FileDisk = () => throw new IOException("The disk is full.");
            await Assert.ThrowsExactlyAsync<Failed>(() => UploadAsync(client, Bytes(10)));
            Assert.AreEqual(1, Logged(installation, LogLevel.Error, "A fault in the Gateway: an upload."));
            Assert.AreEqual(1, Logged(installation, LogLevel.Error, "The disk is full."));
            store.FileDisk = null;

            first = await UploadAsync(client, Bytes(10));
            await client.WriteAsync(w => w.Set(Core.RootId, Work.Picture, first));
            Directory.CreateDirectory(PathOf(first) + ".partial");   // a folder, which cannot be deleted as a file
            second = await UploadAsync(client, Bytes(20));
            await client.WriteAsync(w => w.Set(Core.RootId, Work.Picture, second));
            await UntilAsync(() => Logged(installation, LogLevel.Error, $"The file {first.Id}, which nothing needs any more, could not be deleted.") == 1, "it is reported");
            await app.StopAsync();
        }

        // a file that is not there
        Assert.AreEqual(0, Logged(installation, LogLevel.Warning, "is not in the folder of the server's files"));
        File.Move(PathOf(second), Path.Combine(installation.Root, "elsewhere"));
        await using (var app = await installation.StartAsync())
        {
            Assert.AreEqual(1, Logged(installation, LogLevel.Warning, $"The file {second.Id}, which Work.Picture of node {Core.RootId} names, is not in the folder of the server's files."));
            await using var client = await ConnectAsync(app);
            Assert.AreEqual("Nodi.NoFile", (await Assert.ThrowsExactlyAsync<Refused>(() => DownloadAsync(client, second))).Name);
            await app.StopAsync();
        }

        // the folder is not there, such as after the database alone was restored
        Directory.Move(folder, folder + "-elsewhere");
        Assert.Contains(folder, (await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(() => installation.StartAsync())).Message);
        Directory.Move(folder + "-elsewhere", folder);
        await using (var app = await installation.StartAsync())
            await app.StopAsync();
    }

    /// <summary>Gives half of what it says it has, and then nothing more.</summary>
    private sealed class Stuck(int size, TaskCompletionSource reached) : MemoryStream(new byte[size])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            if (Position < size / 2)
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, size / 2)], cancelled);
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancelled);
            return 0;
        }
    }

    [TestMethod]
    public async Task A_server_stops_while_clients_upload_and_download()
    {
        using var installation = new Installation();
        await using var app = await installation.StartAsync();
        await using var client = await ConnectAsync(app);
        var bytes = Bytes(16_000_000);
        var picture = await UploadAsync(client, bytes);
        await client.WriteAsync(w => w.Set(Core.RootId, Work.Picture, picture));
        var reached = new TaskCompletionSource();
        var uploading = client.UploadAsync(FilePlace.Of(Core.RootId, Work.Picture), "b.png", "image/png", new Stuck(400_000, reached));
        await reached.Task;
        await UntilAsync(() => Directory.EnumerateFiles(installation.Database + "-files", "*.partial", SearchOption.AllDirectories).Any(), "the server receives it");
        await using var downloading = await client.DownloadAsync(Core.RootId, Work.Picture, picture);
        Assert.AreEqual(bytes[0], downloading.ReadByte());

        await app.StopAsync();
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => uploading);
        Assert.AreEqual(0, Logged(installation, LogLevel.Warning, "within the time limit"));
        Assert.AreEqual(0, Logged(installation, LogLevel.Error, ""));
        Assert.AreEqual(picture.Id, In(installation.Database + "-files").Keys.Single());
        Assert.IsEmpty(Directory.EnumerateFiles(installation.Database + "-files", "*.partial", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task The_pages_of_other_origins_may_use_files_only_with_the_settings_of_the_program()
    {
        using var installation = new Installation();
        await installation.SetUpAsync();
        foreach (var isAllowed in new[] { false, true })
        {
            await using var app = installation.Build(services: s => s.AddCors(c => c.AddDefaultPolicy(p => p.WithOrigins("https://vms.example").WithHeaders("Authorization", "Content-Type").WithMethods("GET", "POST"))));
            if (isAllowed)
                app.UseCors();
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = ServerAt(app).Address };
            foreach (var (method, path) in new[] { ("POST", "sign-in"), ("POST", $"files/{Core.RootId}/Work.Picture?name=a.png"), ("GET", $"files/{Core.RootId}/Work.Picture/{Uuid.NewRandom()}") })
            {
                using var asking = new HttpRequestMessage(HttpMethod.Options, path) { Headers = { { "Origin", "https://vms.example" }, { "Access-Control-Request-Method", method }, { "Access-Control-Request-Headers", "authorization,content-type" } } };
                using var allowed = await http.SendAsync(asking);
                Assert.AreEqual(isAllowed ? "https://vms.example" : null, Origin(allowed), path);
                using var request = new HttpRequestMessage(new(method), path) { Headers = { { "Origin", "https://vms.example" } } };
                using var answer = await http.SendAsync(request);
                Assert.AreEqual(isAllowed ? "https://vms.example" : null, Origin(answer), path);
                Assert.AreEqual(path == "sign-in" ? HttpStatusCode.BadRequest : HttpStatusCode.Unauthorized, answer.StatusCode);
            }
            await app.StopAsync();
        }

        static string? Origin(HttpResponseMessage response) => response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins) ? origins.Single() : null;
    }

    [TestMethod]
    public async Task The_backups_in_a_folder_have_every_file_that_one_of_them_names_and_no_other()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) { Retained = 3 } };
        var (random, contents, files) = (new Random(5), new Dictionary<Uuid, byte[]>(), Path.Combine(installation.Backups, "files"));
        string At(string name) => Path.Combine(installation.Backups, name);
        string Of(int day) => At($"nodi-202612{day:00}T120000Z.db");
        string[] others = [Path.Combine(files, "notes.txt"), Path.Combine(files, "ab", "notes.txt")];
        Directory.CreateDirectory(Path.Combine(files, "ab"));
        foreach (var other in others)
            File.WriteAllText(other, "someone else's");
        const string Unread = "The files of old backups in";
        var deleted = 0;

        await using (var app = await installation.StartAsync())
        {
            for (var day = 3; day <= 20; day++)
            {
                await UntilAsync(() => File.Exists(Of(day)) && time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), $"the backup of day {day}");
                var isUnread = day is >= 11 and <= 14;
                var named = Directory.EnumerateFiles(installation.Backups, "*.db").Where(b => !isUnread || Path.GetFileName(b) != "damaged.db").SelectMany(NamedIn).ToHashSet();
                var there = In(files);
                Assert.IsTrue(named.IsSubsetOf(there.Keys), $"day {day}");
                if (!isUnread)
                    Assert.HasCount(named.Count, there, $"day {day}: the others are deleted");
                else if (day == 14)
                    Assert.IsGreaterThan(named.Count, there.Count, "nothing is deleted while a backup cannot be read");
                Assert.IsTrue(there.All(f => f.Value.AsSpan().SequenceEqual(contents[f.Key])), $"day {day}");
                Assert.AreEqual(Math.Max(0, Math.Min(day, 14) - 10), Logged(installation, LogLevel.Error, Unread), $"day {day}");
                deleted = contents.Count - there.Count;

                switch (day)
                {
                    case 7:
                        File.Move(Of(5), At("before the move.db"));   // an operator keeps the one that is deleted next
                        break;
                    case 8:
                        await app.BackupAsync(At("mine.db"));
                        break;
                    case 10:
                        File.WriteAllBytes(At("damaged.db"), [.. "SQLite format 3\0"u8, .. new byte[5_000]]);
                        break;
                    case 14:
                        Assert.AreEqual(4, Logged(installation, LogLevel.Error, "damaged.db cannot be read as a backup"));
                        File.Delete(At("damaged.db"));
                        break;
                    default:
                        break;
                }

                var scope = EngineOf(app).Begin();
                for (var i = 0; i < 2; i++)
                {
                    var bytes = Bytes(random.Next(100_000));
                    var file = await scope.CreateFileAsync($"{day}.png", "image/png", new MemoryStream(bytes));
                    contents[file.Id] = bytes;
                    scope.Put(Core.RootId, Work.Pictures, $"{random.Next(6)}", file);
                }
                await scope.CommitAsync();
                time.Now += TimeSpan.FromHours(24);
            }
            await UntilAsync(() => File.Exists(Of(21)) && time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "the last one");
            await app.StopAsync();
        }
        Assert.IsGreaterThan(10, deleted);
        Assert.IsTrue(others.All(o => File.ReadAllText(o) == "someone else's"));
        Assert.AreEqual(4, Logged(installation, LogLevel.Error, ""));

        // restored as the document says, each has all of its files
        var own = installation.Database + "-files";
        foreach (var backup in new[] { "mine.db", "before the move.db", Path.GetFileName(Of(19)), Path.GetFileName(Of(20)), Path.GetFileName(Of(21)) })
        {
            File.Copy(At(backup), installation.Database, overwrite: true);
            Directory.Delete(own, recursive: true);
            foreach (var file in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(own, Path.GetRelativePath(files, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            installation.Settings = installation.Settings with { Backups = null };
            await using var app = await installation.StartAsync();
            var pictures = EngineOf(app).Read().Get(Core.RootId).Get(Work.Pictures).Values.Select(f => f.Id).ToHashSet();
            Assert.IsNotEmpty(pictures);
            Assert.IsTrue(pictures.SetEquals(In(own).Keys), backup);
            await app.StopAsync();
        }
        Assert.AreEqual(0, Logged(installation, LogLevel.Warning, "is not in the folder"));
    }

    private static string PathIn(string folder, Uuid file)
    {
        var digits = Convert.ToHexStringLower(file.ToByteArray());
        return Path.Combine(folder, digits[..2], digits);
    }

    /// <summary>Replaces the picture of the root, and returns where the backups have the file.</summary>
    private static async Task<string> ReplaceAsync(WebApplication app, Installation installation)
    {
        var scope = EngineOf(app).Begin();
        var file = await scope.CreateFileAsync("a.png", "image/png", new MemoryStream([1]));
        scope.Set(Core.RootId, Work.Picture, file);
        await scope.CommitAsync();
        return PathIn(Path.Combine(installation.Backups, "files"), file.Id);
    }

    private static async Task NextDayAsync(Installation installation, TestTime time)
    {
        time.Now += TimeSpan.FromHours(24);
        await UntilAsync(() => File.Exists(Path.Combine(installation.Backups, $"nodi-{time.Now:yyyyMMdd'T'HHmmss'Z'}.db")) && time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "a backup");
    }

    [TestMethod]
    [DataRow("nodi-20270101T000000Z.db", "This is not a database.", true, DisplayName = "one of the server's own that is damaged")]
    [DataRow("kept.db", "SQLite format 3\0 and then nothing that SQLite can read", true, DisplayName = "one that an operator has renamed, and that is damaged")]
    [DataRow("kept.db", "This is not a database.", false, DisplayName = "a file that only has the name of a database")]
    [DataRow("notes.txt", "Notes", false, DisplayName = "a short file")]
    [DataRow("notes.txt", "", false, DisplayName = "an empty file")]
    public async Task No_file_of_an_old_backup_is_deleted_while_a_backup_cannot_be_read(string name, string content, bool isBackup)
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) { Retained = 2 } };
        File.WriteAllText(Path.Combine(installation.Backups, name), content);
        var stray = PathIn(Path.Combine(installation.Backups, "files"), Uuid.NewRandom());   // such as one that an interrupted backup has copied
        Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
        File.WriteAllBytes(stray, [1]);
        await using var app = await installation.StartAsync();
        await UntilAsync(() => time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "a backup");
        Assert.IsTrue(File.Exists(stray), "no backup has been deleted");
        List<string> paths = [];
        for (var day = 0; day < 4; day++)
        {
            paths.Add(await ReplaceAsync(app, installation));
            await NextDayAsync(installation, time);
        }
        CollectionAssert.AreEqual(new[] { isBackup, isBackup, isBackup, true, true }, paths.Prepend(stray).Select(File.Exists).ToList());
        Assert.AreEqual(isBackup, installation.Log.Any(l => l.Level >= LogLevel.Warning));
        await app.StopAsync();
    }

    [TestMethod]
    public async Task A_file_of_an_old_backup_that_cannot_be_deleted_is_in_the_log_and_deleted_after_the_next_backup()
    {
        using var installation = new Installation();
        var time = new TestTime();
        installation.Settings = installation.Settings with { Time = time, Backups = new(installation.Backups) { Retained = 1 } };
        await using var app = await installation.StartAsync();
        await UntilAsync(() => time.HasTimerAt(time.Now + TimeSpan.FromHours(24)), "a backup");
        List<string> paths = [await ReplaceAsync(app, installation)];
        await NextDayAsync(installation, time);
        Directory.CreateDirectory(paths[0] + ".partial");
        paths.Add(await ReplaceAsync(app, installation));
        await NextDayAsync(installation, time);
        Assert.AreEqual(1, Logged(installation, LogLevel.Error, $"The file {paths[0]} of an old backup could not be deleted."));
        Assert.IsTrue(File.Exists(paths[1]));
        Directory.Delete(paths[0] + ".partial");
        File.WriteAllBytes(paths[0], [1]);
        await NextDayAsync(installation, time);
        Assert.IsFalse(File.Exists(paths[0]));
        Assert.IsTrue(File.Exists(paths[1]));
        Assert.AreEqual(1, Logged(installation, LogLevel.Error, ""));
        await app.StopAsync();
    }
}
