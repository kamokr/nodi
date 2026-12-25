using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Nodi;

/// <summary>The endpoints for files, whose requests carry a token in a header (Files' B3 and B6), and the records of downloads (B9).</summary>
public sealed partial class Gateway
{
    /// <summary>The route of <see cref="UploadAsync"/> and <see cref="DownloadAsync"/>.</summary>
    public const string FilesRoute = "/files/{**path}";

    // under _lock, except for what cancels
    private readonly CancellationTokenSource _stoppingFiles = new();
    private readonly TaskCompletionSource _noTransfers = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _transfers;

    /// <summary>The uploads and downloads that are running: for tests.</summary>
    internal int Transfers
    {
        get { lock (_lock) return _transfers; }
    }

    /// <summary><c>POST /files/…</c>: the kernel judges the upload before any of the body is read (B3).</summary>
    public Task UploadAsync(HttpContext context) => TransferAsync(context, ReceiveAsync);

    /// <summary><c>GET /files/…</c> (B6).</summary>
    public Task DownloadAsync(HttpContext context) => TransferAsync(context, SendAsync);

    /// <summary>For the account whose token the request carries, until the client or the Gateway gives up.</summary>
    private async Task TransferAsync(HttpContext context, Func<HttpContext, Uuid, Task> transfer)
    {
        if (!IsSecure(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        lock (_lock)
        {
            if (!_admits)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            _transfers++;
        }
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _stoppingFiles.Token);
        context.RequestAborted = ending.Token;
        try
        {
            if (AccountOf(context.Request) is { } account)
            {
                await transfer(context, account).ConfigureAwait(false);
                return;
            }
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, Trouble.NotSignedIn).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (--_transfers == 0 && !_admits)
                    _noTransfers.TrySetResult();
            }
        }
    }

    private Uuid? AccountOf(HttpRequest request)
    {
        const string Scheme = "Bearer ";
        return request.Headers.Authorization is [{ } value] && value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) ? Engine.AccountOf(value[Scheme.Length..]) : null;
    }

    private async Task ReceiveAsync(HttpContext context, Uuid account)
    {
        var request = context.Request;
        if (request.ContentLength is not { } size)
        {
            await RefuseAsync(context, StatusCodes.Status411LengthRequired, Trouble.Malformed("Content-Length is the size of the file.")).ConfigureAwait(false);
            return;
        }
        if (!TryReadUpload(request, out var place, out var name, out var mediaType, out var malformed))
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Trouble.Malformed(malformed)).ConfigureAwait(false);
            return;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { } most)
            most.MaxRequestBodySize = null;   // the kernel judges the size
        var body = new Body(request.Body);
        try
        {
            var file = await Engine.UploadAsync(account, place, name, mediaType, size, body, context.RequestAborted).ConfigureAwait(false);
            await RespondAsync(context, StatusCodes.Status201Created, JsonSerializer.SerializeToUtf8Bytes(file, NodiJson.Options)).ConfigureAwait(false);
        }
        catch (Refused refused)
        {
            await RespondAsync(context, StatusOf(refused), Messages.Refusal(null, refused)).ConfigureAwait(false);
        }
        catch (Exception e) when (body.IsLost || e is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();   // the client gave up, or the Gateway stops: after an answer, the server would go on receiving the body for a while
        }
        catch (Exception e)
        {
            Settings.OnFault?.Invoke("an upload", e);
            await RefuseAsync(context, StatusCodes.Status500InternalServerError, Trouble.Failed).ConfigureAwait(false);
        }
    }

    private static bool TryReadUpload(HttpRequest request, out FilePlace place, out string name, out string mediaType, out string malformed)
    {
        (place, name, mediaType, malformed) = (null!, request.Query["name"].ToString(), request.ContentType ?? "", "");
        if (PathOf(request) is [var node, .. var rest] && Uuid.TryParse(node, out var id) && rest is [_] or [_, _] && !rest.Contains(""))
            place = FilePlace.Named(id, rest.Length == 2 ? rest[0] : null, rest[^1]);
        else
            malformed = "The path is /files/{node}/{property}, /files/{parent}/{type}/{property} or /files/{node}/{action}/{argument}.";
        if (request.Query["name"].Count != 1 || !FileRef.IsName(name))
            malformed = "The query has one name, that of the file: 1 to 255 characters, without control characters, / and \\, and neither . nor ..";
        if (!FileRef.IsMediaType(mediaType))
            malformed = "Content-Type is the media type of the file, in lower case and without parameters.";
        return malformed == "";
    }

    private async Task SendAsync(HttpContext context, Uuid account)
    {
        if (PathOf(context.Request) is not [var nodeId, var property, var fileId] || !Uuid.TryParse(nodeId, out var node) || !Uuid.TryParse(fileId, out var id))
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Trouble.Malformed("The path is /files/{node}/{property}/{file}.")).ConfigureAwait(false);
            return;
        }
        var (arrived, address) = (Engine.Time.GetUtcNow(), ClientAddress(context));
        var isRecorded = Settings.Recorded is not null && Engine.Schema.FindProperty(property) is Valued<FileRef> { AuditDownloads: true } && Engine.Read().Find(node) is not null;
        var (file, refusal) = ((FileRef?)null, (Trouble?)null);
        try
        {
            var found = Engine.FindFile(account, node, property, id);
            var bytes = Engine.OpenFile(id);
            file = found;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.CacheControl = "private, no-cache";
            await Results.File(bytes, file.MediaType, file.Name, entityTag: new EntityTagHeaderValue($"\"{id}\""), enableRangeProcessing: true).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (Refused refused)
        {
            refusal = Trouble.Of(refused.Problems[0]);
            await RespondAsync(context, StatusOf(refused), Messages.Refusal(null, refused)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            (file, refusal) = (null, Trouble.Failed);
            Settings.OnFault?.Invoke("a download", e);
            if (context.Response.HasStarted)
            {
                context.Abort();   // so that the client does not take the part that it received for the file
                return;
            }
            context.Response.Clear();   // the headers of the file
            await RefuseAsync(context, StatusCodes.Status500InternalServerError, Trouble.Failed).ConfigureAwait(false);
        }
        finally
        {
            if (isRecorded)
                Record();
        }

        void Record()
        {
            var request = Messages.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("op", "download");
                w.WriteString("node", node.ToString());
                w.WriteString("property", property);
                w.WriteString("file", id.ToString());
                if (file is not null)
                {
                    w.WritePropertyName("value");
                    JsonSerializer.Serialize(w, file, NodiJson.Options);
                }
                w.WriteEndObject();
            });
            Settings.Recorded!(new RequestRecord(Uuid.NewRandom(), arrived, Engine.Time.GetUtcNow(), account, address, System.Text.Encoding.UTF8.GetString(request), request.Length, refusal?.Why, refusal?.Name));
        }
    }

    /// <summary>What comes after <c>/files/</c>, part by part.</summary>
    private static string[] PathOf(HttpRequest request) => (request.RouteValues["path"] as string ?? "").Split('/');

    private static int StatusOf(Refused refused) => refused.Name switch
    {
        "Nodi.MaxSize" => StatusCodes.Status413PayloadTooLarge,
        "Nodi.Accept" => StatusCodes.Status415UnsupportedMediaType,
        "Nodi.TooManyUploads" => StatusCodes.Status429TooManyRequests,
        _ => refused.Why switch
        {
            Why.NotFound => StatusCodes.Status404NotFound,
            Why.Forbidden => StatusCodes.Status403Forbidden,
            Why.Invalid => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        },
    };

    private static Task RefuseAsync(HttpContext context, int status, Trouble trouble) => RespondAsync(context, status, Messages.Refusal(null, trouble));

    /// <summary>The body of an upload, which knows whether reading it failed because the client did not send all of it, and not because the store failed.</summary>
    private sealed class Body(Stream request) : Stream
    {
        public bool IsLost { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            try
            {
                return await request.ReadAsync(buffer, cancelled).ConfigureAwait(false);
            }
            catch (IOException)
            {
                IsLost = true;
                throw;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancelled) => ReadAsync(buffer.AsMemory(offset, count), cancelled).AsTask();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
