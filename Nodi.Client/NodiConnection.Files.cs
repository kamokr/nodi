using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Nodi;

/// <summary>Files, whose bytes do not pass through the connection, but through requests of their own with its token (Files' B3 and B6).</summary>
public sealed partial class NodiConnection
{
    private readonly HttpClient _http;

    /// <summary>Uploads a file for the place where it will be used. A write or an invocation then uses it there, with what this returns.</summary>
    /// <param name="place">With names from <see cref="FilePlace.Named"/>, where the application has no declarations.</param>
    /// <param name="name">One that <see cref="FileRef.IsName"/> allows.</param>
    /// <param name="mediaType">One that <see cref="FileRef.IsMediaType"/> allows.</param>
    /// <param name="content">Read from its position to its end. It must know its length.</param>
    /// <param name="progress">Told how many bytes have been sent so far.</param>
    /// <exception cref="Refused">The account may not use such a file there now, or has too many uploads.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached, does not admit clients, or did not answer. The file can be uploaded again.</exception>
    public async Task<FileRef> UploadAsync(FilePlace place, string name, string mediaType, Stream content, IProgress<long>? progress = null, CancellationToken cancelled = default)
    {
        if (!FileRef.IsName(name))
            throw new ArgumentException("A file cannot have this name.", nameof(name));
        if (!FileRef.IsMediaType(mediaType))
            throw new ArgumentException("This is not a media type in lower case and without parameters.", nameof(mediaType));
        if (!content.CanSeek)
            throw new ArgumentException("The stream does not know its length.", nameof(content));
        string[] path = place.TypeOrAction is { } typeOrAction ? [typeOrAction, place.Property] : [place.Property];
        using var request = new HttpRequestMessage(HttpMethod.Post, FileAddress(place.Node, path, $"?name={Uri.EscapeDataString(name)}")) { Content = new Sent(content, progress) };
        request.Content.Headers.ContentType = new(mediaType);
        request.Headers.ExpectContinue = true;   // so that a refusal arrives before the bytes are sent
        using var response = await SendAsync(request, cancelled).ConfigureAwait(false);
        return JsonSerializer.Deserialize<FileRef>(await response.Content.ReadAsByteArrayAsync(cancelled).ConfigureAwait(false), NodiJson.Options)!;
    }

    /// <summary>The bytes of a file, from the property of a node where the account reads what names it.</summary>
    /// <param name="progress">Told how many bytes have been read from the stream so far.</param>
    /// <returns>A stream that receives them as it is read. The caller disposes it.</returns>
    /// <exception cref="Refused"><see cref="Why.NotFound"/>: the file is not there for the account, or no longer.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached, does not admit clients, or did not answer.</exception>
    public Task<Stream> DownloadAsync(Uuid node, Valued<FileRef> property, FileRef file, IProgress<long>? progress = null, CancellationToken cancelled = default)
        => DownloadAsync(node, property.Name, file.Id, progress, cancelled);

    /// <summary>The same with a name and an id.</summary>
    /// <inheritdoc cref="DownloadAsync(Uuid, Valued{FileRef}, FileRef, IProgress{long}, CancellationToken)"/>
    public async Task<Stream> DownloadAsync(Uuid node, string property, Uuid file, IProgress<long>? progress = null, CancellationToken cancelled = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, FileAddress(node, [property, file.ToString()]));
        var response = await SendAsync(request, cancelled).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsStreamAsync(cancelled).ConfigureAwait(false);   // disposing it ends the response
        return progress is null ? bytes : new Received(bytes, progress);
    }

    private Uri FileAddress(Uuid node, string[] path, string query = "")
        => new(_server.Address, $"files/{node}/{string.Join('/', path.Select(Uri.EscapeDataString))}{query}");

    /// <returns>The answer, if the server did what was asked. Its content is still arriving.</returns>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancelled)
    {
        lock (_lock)
        {
            if (_stopped is { } stopped)
                throw stopped;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancelled).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposed.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(NodiConnection));
        }
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            if (response.Content.Headers.ContentType?.MediaType != "application/json")   // the server does not admit clients, or the answer comes from a proxy
                throw new HttpRequestException($"The server answered {(int)response.StatusCode}.", null, response.StatusCode);
            using var refusal = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancelled).ConfigureAwait(false));
            throw Wire.Refusal(refusal.RootElement, cancelled);
        }
    }

    /// <summary>The body of an upload. It leaves the stream open, which belongs to the application.</summary>
    private sealed class Sent(Stream content, IProgress<long>? progress) : HttpContent
    {
        private readonly long _start = content.Position;

        protected override bool TryComputeLength(out long length)
        {
            length = content.Length - _start;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancelled)
        {
            var buffer = new byte[64 * 1024];
            var sent = 0L;
            while (await content.ReadAsync(buffer, cancelled).ConfigureAwait(false) is > 0 and var read)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), cancelled).ConfigureAwait(false);
                progress?.Report(sent += read);
            }
        }
    }

    /// <summary>The body of a download, which reports how much of it has been read.</summary>
    private sealed class Received(Stream bytes, IProgress<long> progress) : Stream
    {
        private long _received;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default) => Report(await bytes.ReadAsync(buffer, cancelled).ConfigureAwait(false));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancelled) => ReadAsync(buffer.AsMemory(offset, count), cancelled).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => Report(bytes.Read(buffer, offset, count));

        private int Report(int read)
        {
            if (read > 0)
                progress.Report(_received += read);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                bytes.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
