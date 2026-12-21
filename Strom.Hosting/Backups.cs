using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Strom;

/// <summary>H9: makes a backup when the folder contains none that is recent enough, or before an upgrade, and then deletes the oldest ones.</summary>
internal sealed class Backups(Func<string, Task> make, BackupSettings settings, TimeProvider time, ILogger log)
{
    private const string Before = "strom-", After = ".db", Partial = ".partial", Format = "yyyyMMdd'T'HHmmss'Z'";
    private static readonly TimeSpan Retry = TimeSpan.FromHours(1);

    public async Task RunAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            var wait = await MakeIfDueAsync().ConfigureAwait(false);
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
    private async Task<TimeSpan> MakeIfDueAsync()
    {
        try
        {
            var now = time.GetUtcNow();
            var due = Files(After).Select(b => b.Made).Where(made => made <= now).DefaultIfEmpty(DateTimeOffset.MinValue).Max() + settings.Every;
            if (due > now)
                return due - now;

            await MakeAsync(now).ConfigureAwait(false);
            return settings.Every;
        }
        catch (Exception e)
        {
            log.LogError(e, "The backup in {Folder} failed. The server tries again in 1 hour.", settings.Folder);
            return Retry;
        }
    }

    public async Task MakeAsync(DateTimeOffset now)
    {
        foreach (var interrupted in Files(After + Partial))
            File.Delete(interrupted.Path);
        var path = Path.Combine(settings.Folder, Before + now.ToString(Format, CultureInfo.InvariantCulture) + After);
        await make(path + Partial).ConfigureAwait(false);
        File.Move(path + Partial, path);
        log.LogInformation("The server has made the backup {Path}.", path);
        foreach (var old in Files(After).OrderByDescending(b => b.Made).Skip(settings.Retained))
            File.Delete(old.Path);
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
