using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Nodi.GuiConsole;

/// <summary>Files (Files' B1) as the console shows, chooses and saves them.</summary>
internal static class Files
{
    /// <summary>The media type of any bytes.</summary>
    private const string AnyBytes = "application/octet-stream";

    /// <summary>The media types of common files, by their extensions. The first extension of a type is its usual one.</summary>
    private static readonly Dictionary<string, string> TypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".jfif"] = "image/jpeg", [".gif"] = "image/gif", [".bmp"] = "image/bmp", [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml", [".tif"] = "image/tiff", [".tiff"] = "image/tiff", [".ico"] = "image/x-icon", [".heic"] = "image/heic", [".heif"] = "image/heif", [".avif"] = "image/avif",
        [".txt"] = "text/plain", [".log"] = "text/plain", [".csv"] = "text/csv", [".htm"] = "text/html", [".html"] = "text/html", [".css"] = "text/css", [".js"] = "text/javascript", [".md"] = "text/markdown",
        [".json"] = "application/json", [".xml"] = "application/xml", [".yaml"] = "application/yaml", [".yml"] = "application/yaml",
        [".pdf"] = "application/pdf", [".rtf"] = "application/rtf",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".odt"] = "application/vnd.oasis.opendocument.text", [".ods"] = "application/vnd.oasis.opendocument.spreadsheet", [".odp"] = "application/vnd.oasis.opendocument.presentation",
        [".zip"] = "application/zip", [".gz"] = "application/gzip", [".7z"] = "application/x-7z-compressed", [".tar"] = "application/x-tar", [".rar"] = "application/vnd.rar",
        [".mp3"] = "audio/mpeg", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg", [".m4a"] = "audio/mp4", [".aac"] = "audio/aac", [".flac"] = "audio/flac",
        [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".mov"] = "video/quicktime", [".avi"] = "video/x-msvideo", [".mkv"] = "video/x-matroska", [".mpg"] = "video/mpeg", [".mpeg"] = "video/mpeg",
    };

    // ---- showing ----

    /// <summary>The file that a value of the type <c>file</c> names.</summary>
    /// <returns>Null: the JSON is not that of a <see cref="FileRef"/>.</returns>
    public static FileRef? Of(JsonNode? value)
    {
        try
        {
            return value.Deserialize<FileRef>(NodiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The name and the size, such as <c>north.png (470.8 KiB)</c>.</summary>
    public static string TextOf(FileRef file) => $"{file.Name} ({SizeOf(file.Size)})";

    public static string SizeOf(long bytes)
    {
        var (size, unit) = ((double)bytes, 0);
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        for (; size >= 1024 && unit < units.Length - 1; unit++)
            size /= 1024;
        return $"{size.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    /// <summary>Which files a property or an argument can hold: their types, if it has <c>accept</c>, and their largest size.</summary>
    public static string? LimitsOf(PropertyInfo property)
    {
        var most = property.MaxSize is { } size ? string.Format(CultureInfo.CurrentCulture, Strings.FileAtMost, SizeOf(size)) : null;
        return property.Accept is { } accept ? string.Join("; ", new[] { string.Join(", ", accept), most }.OfType<string>()) : most;
    }

    // ---- choosing ----

    /// <summary>The extensions of the files that the user can choose for a property with this <c>accept</c>.</summary>
    /// <returns>Null: any. The property accepts every type, or one whose extensions the console does not know.</returns>
    public static IReadOnlyList<string>? ExtensionsOf(IReadOnlyList<string>? accept)
        => accept is null || accept.Any(a => !HasExtensions(a)) ? null : [.. TypesByExtension.Where(t => accept.Any(a => Fits(t.Value, a))).Select(t => t.Key)];

    /// <summary>
    /// The media type with which a file is uploaded for a property with this <c>accept</c>. It follows from the extension of the file:
    /// from the console's own list, or else from what Windows knows. Any file can be uploaded as <c>application/octet-stream</c> where
    /// that is accepted. A file whose type is not known is of the one accepted type for which the console knows no extension.
    /// </summary>
    /// <returns>Null: the property does not accept the file.</returns>
    public static string? MediaTypeOf(string name, IReadOnlyList<string>? accept)
    {
        var known = KnownTypeOf(Path.GetExtension(name));
        if (accept is null || accept.Any(a => Fits(known ?? AnyBytes, a)))
            return known ?? AnyBytes;
        if (accept.Contains(AnyBytes))
            return AnyBytes;
        return known is null && accept.Where(a => !a.EndsWith("/*", StringComparison.Ordinal) && !HasExtensions(a)).ToList() is [var only] ? only : null;
    }

    private static string? KnownTypeOf(string extension)
    {
        if (TypesByExtension.TryGetValue(extension, out var type))
            return type;
        using var key = Registry.ClassesRoot.OpenSubKey(extension);
        return key?.GetValue("Content Type") is string registered && FileRef.IsMediaType(registered.ToLowerInvariant()) ? registered.ToLowerInvariant() : null;
    }

    private static bool HasExtensions(string accepted) => TypesByExtension.Values.Any(t => Fits(t, accepted));

    /// <summary>Whether a media type is one of those that an element of <c>accept</c> stands for (Files' B2).</summary>
    private static bool Fits(string type, string accepted)
        => accepted.EndsWith("/*", StringComparison.Ordinal) ? type.StartsWith(accepted[..^1], StringComparison.Ordinal) : type == accepted;

    // ---- saving ----

    /// <summary>
    /// Saves a file that a property of a node names. Until all of its bytes have arrived, they are in another file in the same folder,
    /// so that what was there before stays if they do not. Windows is told that the file comes from elsewhere, as browsers do, because
    /// its bytes come from another user (Files, "What follows" from B6).
    /// </summary>
    /// <param name="path">Where the file is saved. A file that is there is replaced. An empty one is what the dialog of Windows makes when the user chooses a new name, so it goes if saving fails.</param>
    public static async Task SaveAsync(NodiConnection connection, Uuid node, string property, FileRef file, string path, IProgress<long>? progress = null, CancellationToken cancelled = default)
    {
        var part = Path.Combine(Path.GetDirectoryName(path)!, $"{Uuid.NewRandom()}.part");
        try
        {
            await using (var bytes = await connection.DownloadAsync(node, property, file.Id, progress, cancelled).ConfigureAwait(false))
            await using (var saved = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                await bytes.CopyToAsync(saved, cancelled).ConfigureAwait(false);
            MarkAsFromElsewhere(part);
            File.Move(part, path, overwrite: true);
        }
        catch
        {
            Try(() => File.Delete(part));
            if (new FileInfo(path) is { Exists: true, Length: 0 })
                Try(() => File.Delete(path));
            throw;
        }
    }

    /// <summary>The name under which Windows can save the file: B1 allows characters that Windows does not.</summary>
    public static string LocalNameOf(FileRef file)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. file.Name.Select(c => invalid.Contains(c) ? '_' : c)]).TrimEnd('.', ' ');
        return name.Length > 0 ? name : file.Id.ToString();
    }

    /// <summary>The mark that Windows keeps with a file from the Internet zone. A disk that is not NTFS cannot hold it.</summary>
    private static void MarkAsFromElsewhere(string path) => Try(() => File.WriteAllText($"{path}:Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"));

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    // ---- failures ----

    /// <summary>What to tell the user about an upload or a download that failed.</summary>
    public static string MessageOf(Exception e, ProblemTexts texts) => e switch
    {
        Refused refused => texts.TextOf(refused),
        HttpRequestException http => string.Format(CultureInfo.CurrentCulture, Strings.ServerUnreachable, http.Message),
        ConnectionLost or ObjectDisposedException => Strings.SessionEnded,
        _ => e.Message,
    };
}
