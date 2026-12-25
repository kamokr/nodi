using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nodi.GuiConsole;

/// <summary>
/// A file that a property or an argument names (Files' B2). When the user chooses one, it is uploaded at once for the place where it
/// will be used (B3), so that a <c>form</c> can already check it. It cannot be sent before the upload is done, nor after it failed,
/// until the user has chosen another file or dismissed the failure.
/// </summary>
internal sealed class FileEditor : Editor
{
    private readonly string? _json;
    private readonly FileRef? _original;
    private FileRef? _file;
    private CancellationTokenSource? _upload;
    private string? _uploading, _failure;
    private double _progress;

    /// <param name="place">Where the file will be used.</param>
    /// <param name="property">The property or the argument, with its <c>max_size</c> and <c>accept</c>.</param>
    public FileEditor(FilePlace place, PropertyInfo property, string? json, bool nullable)
    {
        (Place, Property, Nullable, _json) = (place, property, nullable, json);
        _file = _original = json is null ? null : Files.Of(JsonNode.Parse(json));
    }

    public FilePlace Place { get; }

    public PropertyInfo Property { get; }

    public bool Nullable { get; }

    /// <summary>The file that is entered. While another one is being uploaded, and if that fails, it stays. Null: none.</summary>
    public FileRef? File
    {
        get => _file;
        private set => SetProperty(ref _file, value);
    }

    /// <summary>The name of the file that is being uploaded. Null: none is.</summary>
    public string? Uploading
    {
        get => _uploading;
        private set => SetProperty(ref _uploading, value);
    }

    /// <summary>How much of the file that is being uploaded has been sent, from 0 to 1.</summary>
    public double Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>Why the file that the user chose last was not uploaded. Null: it was, or the user has dismissed the failure.</summary>
    public string? Failure
    {
        get => _failure;
        private set => SetProperty(ref _failure, value);
    }

    public override string? Json => _file == _original ? _json : _file is null ? null : JsonSerializer.Serialize(_file, NodiJson.Options);

    public override string? Error
        => _uploading is { } name ? string.Format(CultureInfo.CurrentCulture, Strings.StillUploading, name)
            : _failure ?? (Json is null && !Nullable ? Strings.NoFileChosen : null);

    /// <summary>Uploads a file of this computer, and enters it. An upload that is still running is cancelled first.</summary>
    /// <param name="texts">How the console says why the server refuses it.</param>
    /// <param name="cancelled">When the user leaves the form.</param>
    public async Task UploadAsync(NodiConnection connection, string path, ProblemTexts texts, CancellationToken cancelled = default)
    {
        _upload?.Cancel();
        using var upload = CancellationTokenSource.CreateLinkedTokenSource(cancelled);
        _upload = upload;
        var name = Path.GetFileName(path);
        (Uploading, Progress, Failure) = (name, 0, null);
        OnEdited();
        FileRef? file = null;
        string? why;
        try
        {
            await using var bytes = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);   // also one that another program has open
            var size = bytes.Length;
            var type = Files.MediaTypeOf(name, Property.Accept);
            why = WhyNot(name, size, type);
            if (why is null)
                file = await connection.UploadAsync(Place, name, type!, bytes, new Progress<long>(sent => Progress = (double)sent / size), upload.Token);
        }
        catch (Exception e)
        {
            why = Files.MessageOf(e, texts);
        }
        if (_upload != upload)
            return;   // the user has dismissed it, or chosen another file
        _upload = null;
        Uploading = null;
        if (file is not null)
            File = file;
        else if (!cancelled.IsCancellationRequested)
            Failure = string.Format(CultureInfo.CurrentCulture, Strings.NotUploaded, name, why);
        OnEdited();
    }

    /// <summary>What the console can tell itself, before it asks the server: a file that could not be used is not sent.</summary>
    private string? WhyNot(string name, long size, string? type)
    {
        var culture = CultureInfo.CurrentCulture;
        if (!FileRef.IsName(name))
            return Strings.FileNameNotAllowed;
        if (type is null)
            return string.Format(culture, Strings.ProblemAccept, Property.DisplayName, string.Join(Strings.Or, Property.Accept!));
        return size > Property.MaxSize ? string.Format(culture, Strings.ProblemMaxSize, Property.DisplayName, Files.SizeOf(Property.MaxSize.Value)) : null;
    }

    /// <summary>Cancels the upload that is running, or dismisses the failure of the last one. What was entered before stays.</summary>
    public void Dismiss()
    {
        _upload?.Cancel();
        _upload = null;
        (Uploading, Failure) = (null, null);
        OnEdited();
    }

    /// <summary>Enters nothing, where that is allowed.</summary>
    public void Clear()
    {
        Dismiss();
        if (!Nullable || _file is null)
            return;
        File = null;
        OnEdited();
    }
}
