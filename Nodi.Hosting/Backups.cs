using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Nodi;

/// <summary>H9: makes a backup when the folder contains none that is recent enough, or before an upgrade, and then deletes the oldest ones.</summary>
internal sealed class Backups(BackupSettings settings, TimeProvider time, ILogger log)
{
    private const string Before = "nodi-", After = ".db", Partial = ".partial", Format = "yyyyMMdd'T'HHmmss'Z'";
    private static readonly TimeSpan Retry = TimeSpan.FromHours(1);

    /// <summary>What every SQLite database starts with.</summary>
    private static ReadOnlySpan<byte> Header => "SQLite format 3\0"u8;

    /// <param name="withStore">Runs what it is given while the store is open, and nothing else makes a backup.</param>
    public async Task RunAsync(Func<Func<SqliteStore, Task>, Task> withStore, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            var wait = await MakeIfDueAsync(withStore).ConfigureAwait(false);
            try
            {
                await Task.Delay(wait, time, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <returns>How long to wait before looking again.</returns>
    private async Task<TimeSpan> MakeIfDueAsync(Func<Func<SqliteStore, Task>, Task> withStore)
    {
        try
        {
            var now = time.GetUtcNow();
            var due = Files(After).Select(b => b.Made).Where(made => made <= now).DefaultIfEmpty(DateTimeOffset.MinValue).Max() + settings.Every;
            if (due > now)
                return due - now;

            await withStore(store => MakeAsync(store.BackupAsync)).ConfigureAwait(false);
            return settings.Every;
        }
        catch (Exception e)
        {
            log.LogError(e, "The backup in {Folder} failed. The server tries again in 1 hour.", settings.Folder);
            return Retry;
        }
    }

    /// <param name="make">Makes a backup at a path, with its files next to it (P8).</param>
    public async Task MakeAsync(Func<string, Task> make)
    {
        foreach (var interrupted in Files(After + Partial))
            File.Delete(interrupted.Path);
        var path = Path.Combine(settings.Folder, Before + time.GetUtcNow().ToString(Format, CultureInfo.InvariantCulture) + After);
        await make(path + Partial).ConfigureAwait(false);
        File.Move(path + Partial, path);
        log.LogInformation("The server has made the backup {Path}.", path);
        var old = Files(After).OrderByDescending(b => b.Made).Skip(settings.Retained).ToList();
        foreach (var backup in old)
            File.Delete(backup.Path);
        if (old.Count > 0)
            DeleteFiles();
    }

    /// <summary>Those that no backup in the folder names any more. The new backup is complete, whatever happens to them.</summary>
    private void DeleteFiles()
    {
        try
        {
            var own = Files(After).Select(b => b.Path).ToHashSet();
            SqliteStore.DeleteFilesOfOldBackups(settings.Folder, Directory.EnumerateFiles(settings.Folder).Where(f => own.Contains(f) || IsDatabase(f)),
                (file, e) => log.LogError(e, "The file {File} of an old backup could not be deleted. The server tries again after it has deleted the next backup.", file));
        }
        catch (Exception e)
        {
            log.LogError(e, "The files of old backups in {Folder} remain, because not all of the backups there can be read. The server tries again after it has deleted the next backup.", settings.Folder);
        }
    }

    /// <summary>Whether it is one that the server does not count as its own, such as a backup that an operator has renamed to keep it.</summary>
    private static bool IsDatabase(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = new byte[Header.Length];
        file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        return Header.SequenceEqual(start);
    }

    /// <summary>The files whose names have the form that the server gives to its backups. It touches no others.</summary>
    private List<(string Path, DateTimeOffset Made)> Files(string suffix)
    {
        List<(string, DateTimeOffset)> found = [];
        foreach (var path in Directory.EnumerateFiles(settings.Folder))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(Before, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal)
                && DateTimeOffset.TryParseExact(name[Before.Length..^suffix.Length], Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var made))
            {
                found.Add((path, made));
            }
        }
        return found;
    }
}
