namespace Nodi;

/// <summary>A folder with the bytes of files, each named after its id: the one next to the database (P9), and the one that the backups in a folder share (P8).</summary>
internal sealed class FileFolder(string path)
{
    /// <summary>P9: what the name of a file ends with until all of its bytes are on disk.</summary>
    private const string Unfinished = ".partial";

    public string Path => path;

    /// <summary>For tests: a disk that may fail before each step of writing a file, and after the last.</summary>
    public Action? Disk { get; set; }

    /// <summary>The id as 32 hexadecimal digits, in a subfolder that has the first two of them as its name.</summary>
    public string PathOf(Uuid file)
    {
        var name = Convert.ToHexStringLower(file.ToByteArray());
        return System.IO.Path.Combine(path, name[..2], name);
    }

    public bool Holds(Uuid file) => File.Exists(PathOf(file));

    /// <summary>Writes a file, and returns when its bytes are on disk under its name. If it throws, part of it can remain, which <see cref="Delete"/> removes.</summary>
    /// <returns>The number of bytes.</returns>
    public async Task<long> WriteAsync(Uuid file, Stream content, CancellationToken cancelled)
    {
        var complete = PathOf(file);
        Disk?.Invoke();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(complete)!);
        var size = 0L;
        await using (var bytes = new FileStream(complete + Unfinished, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.Asynchronous))
        {
            var buffer = new byte[80 * 1024];
            while (await content.ReadAsync(buffer, cancelled).AsTask().WaitAsync(cancelled).ConfigureAwait(false) is > 0 and var read)   // also if the content does not notice that it is cancelled
            {
                Disk?.Invoke();
                await bytes.WriteAsync(buffer.AsMemory(0, read), cancelled).ConfigureAwait(false);
                size += read;
            }
            Disk?.Invoke();
            bytes.Flush(flushToDisk: true);
        }
        Disk?.Invoke();
        File.Move(complete + Unfinished, complete);
        Disk?.Invoke();
        return size;
    }

    /// <summary>The bytes, as a stream that can seek. The file can be deleted in the meantime, and is still read to its end.</summary>
    /// <returns>Null: it is not there.</returns>
    public Stream? Open(Uuid file)
    {
        try
        {
            return new FileStream(PathOf(file), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Deletes what there is of a file, complete or not.</summary>
    public void Delete(Uuid file)
    {
        var complete = PathOf(file);
        if (!Directory.Exists(System.IO.Path.GetDirectoryName(complete)))
            return;
        File.Delete(complete);
        File.Delete(complete + Unfinished);
    }

    /// <summary>
    /// Gives a file its own name if it does not have it yet. Only for one that a stored fact names: its bytes were on disk before
    /// the commit, so it is complete, and only its new name was lost when the power failed.
    /// </summary>
    public void Complete(Uuid file)
    {
        if (!Holds(file))
            File.Move(PathOf(file) + Unfinished, PathOf(file));
        else
            File.Delete(PathOf(file) + Unfinished);
    }

    /// <summary>The files in it, and whether each has its own name. Whatever is named in another way is not the store's.</summary>
    public IEnumerable<(Uuid File, bool IsComplete)> Files()
    {
        foreach (var folder in Directory.EnumerateDirectories(path))
        {
            foreach (var name in Directory.EnumerateFiles(folder).Select(f => System.IO.Path.GetFileName(f)))
            {
                var isComplete = !name.EndsWith(Unfinished, StringComparison.Ordinal);
                var digits = isComplete ? name : name[..^Unfinished.Length];
                if (digits.Length == 32 && digits.All(char.IsAsciiHexDigitLower) && digits[..2] == System.IO.Path.GetFileName(folder))
                    yield return (new Uuid(Convert.FromHexString(digits)), isComplete);
            }
        }
    }
}
