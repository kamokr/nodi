using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.Papers;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>Files over HTTP: the paths, headers and statuses of uploads (Files' B3 and B4) and downloads (B6), the records of downloads (B9), what happens to both when the server stops (H8), and the library's part.</summary>
[TestClass]
public sealed class FileEndpointTests
{
    /// <summary>On ambits, for managers: its downloads are recorded.</summary>
    internal static readonly Property<FileRef> Contract = new("Deed.Contract") { Read = Management, AuditDownloads = true };

    /// <summary>Larger than what Kestrel accepts by default.</summary>
    private static readonly Property<FileRef> Film = new("Deed.Film") { MaxSize = 64 << 20, AuditDownloads = true };

    internal static readonly Module Deeds = new("Deed") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [Contract, Film] }] };

    private sealed record Served(TestServer Test, GatewayHost Host, HttpClient Http, ConcurrentQueue<string> Faults, ConcurrentQueue<RequestRecord> Records) : IAsyncDisposable
    {
        public Engine Engine => Test.Engine;

        /// <summary>A request as an account makes it.</summary>
        public async Task<HttpResponseMessage> SendAsync(string? account, HttpMethod method, string path, HttpContent? content = null, Action<HttpRequestMessage>? more = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            if (account is not null)
                request.Headers.Authorization = new("Bearer", await Test.Token(account));
            more?.Invoke(request);
            return await Http.SendAsync(request);
        }

        public Task<HttpResponseMessage> UploadAsync(string? account, string path, byte[]? bytes = null, string? type = "image/png")
            => SendAsync(account, HttpMethod.Post, path, Bytes(bytes ?? [1, 2, 3], type));

        public Task<HttpResponseMessage> DownloadAsync(string? account, Uuid node, string property, Uuid file, Action<HttpRequestMessage>? more = null)
            => SendAsync(account, HttpMethod.Get, $"files/{node}/{property}/{file}", more: more);

        /// <summary>Uploads a file and writes it, without the Gateway.</summary>
        public async Task<FileRef> HoldAsync(Uuid node, Property<FileRef> property, byte[] bytes, string name = "north.png")
        {
            var file = await Engine.UploadAsync(Id("boss"), FilePlace.Of(node, property), name, "image/png", bytes.Length, new MemoryStream(bytes));
            await Test.Do("boss", s => s.Set(node, property, file));
            return file;
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Host.DisposeAsync();
        }
    }

    private static async Task<Served> StartAsync(FileSettings? files = null, bool isTrusted = true)
    {
        var (faults, records) = (new ConcurrentQueue<string>(), new ConcurrentQueue<RequestRecord>());
        var test = await TestServer.StartAsync(s => s.Load(Papers.Module).Load(Deeds).Handle(Install, _ => Task.CompletedTask), files: files);
        var host = await GatewayHost.StartAsync(test.Engine, new GatewaySettings { TrustedProxies = isTrusted ? GatewayHost.Loopback : [], Recorded = records.Enqueue, OnFault = (where, _) => faults.Enqueue(where) });
        return new(test, host, host.Http(), faults, records);
    }

    private static ByteArrayContent Bytes(byte[] bytes, string? type = "image/png")
    {
        var content = new ByteArrayContent(bytes);
        if (type is not null)
            content.Headers.TryAddWithoutValidation("Content-Type", type);
        return content;
    }

    private static byte[] RandomBytes(int size) => RandomNumberGenerator.GetBytes(size);

    /// <summary>The status, and the first problem if there is one.</summary>
    private static async Task<string> Outcome(HttpResponseMessage response)
    {
        using var _ = response;
        var body = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode || body == "")
            return $"{(int)response.StatusCode}";
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.ToString());
        using var refusal = JsonDocument.Parse(body);
        Assert.IsFalse(refusal.RootElement.TryGetProperty("id", out var _), body);
        Assert.AreEqual(JsonValueKind.Null, refusal.RootElement.GetProperty("retry_after").ValueKind);
        return $"{(int)response.StatusCode} {refusal.RootElement.Refusal()}";
    }

    private static async Task<FileRef> Uploaded(HttpResponseMessage response)
    {
        using var _ = response;
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.ToString());
        return JsonSerializer.Deserialize<FileRef>(await response.Content.ReadAsStringAsync(), NodiJson.Options)!;
    }

    // ---- uploading (B3) ----

    [TestMethod]
    public async Task A_file_is_uploaded_for_each_kind_of_place_and_then_used_there_with_what_the_answer_holds()
    {
        await using var server = await StartAsync();
        await using var boss = await RawClient.HelloAsync(server.Host, await server.Test.Token("boss"));
        var (a, document) = (Id("A"), Uuid.NewRandom());
        async Task<string> Answer(string path)
        {
            using var response = await server.UploadAsync("boss", path);
            var answer = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, answer);
            return answer;
        }

        var plan = await Answer($"files/{a}/Paper.FloorPlan?name=north%20%2B%C5%BE.png");
        using (var parsed = JsonDocument.Parse(plan))
            Assert.AreEqual($$"""{"id":"{{parsed.RootElement.GetProperty("id").GetString()}}","name":"north +ž.png","media_type":"image/png","size":3}""", plan);
        var content = await Answer($"files/{a}/Paper.Document/Paper.Content?name=a.png");
        await server.Test.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        var image = await Answer($"files/{Id("ra")}/Paper.Install/Paper.Image?name=a.png");

        foreach (var request in new[]
        {
            $$$"""{"id": 1, "op": "write", "writes": [{"do": "set", "node": "{{{a}}}", "property": "Paper.FloorPlan", "value": {{{plan}}}}, {"do": "create", "type": "Paper.Document", "parent": "{{{a}}}", "node": "{{{document}}}", "values": {"Nodi.Name": "d", "Paper.Content": {{{content}}}}}]}""",
            $$$"""{"id": 2, "op": "invoke", "node": "{{{Id("ra")}}}", "action": "Paper.Install", "arguments": {"Paper.Image": {{{image}}}}}""",
        })
            Assert.IsTrue((await boss.AskAsync(request)).TryGetProperty("sequence", out var _), request);
        Assert.AreEqual(plan, JsonSerializer.Serialize(server.Engine.Read().Get(a).Get(FloorPlan), NodiJson.Options));
        Assert.AreEqual("a.png", server.Engine.Read().Get(document).Get(Content)!.Name);
        Assert.IsEmpty(server.Faults);
    }

    [TestMethod]
    public async Task A_refused_upload_has_the_status_and_the_problem_of_B3()
    {
        await using var server = await StartAsync();
        var (a, ra) = (Id("A"), Id("ra"));
        await server.Test.Do(null, s => s.Set(ra, State, RecorderState.Offline));
        async Task Is(string expected, string? account, string path, byte[]? bytes = null, string? type = "image/png")
            => Assert.AreEqual(expected, await Outcome(await server.UploadAsync(account, path, bytes, type)), $"{account} {path} {type}");
        var plan = $"files/{a}/Paper.FloorPlan";

        foreach (var path in new[] { "files", "files/", $"files/{a}", $"files/{a}/", $"files/x/Paper.FloorPlan", $"files/{a}//Paper.FloorPlan", $"files/{a}/Paper.Document/", $"files/{a}/Paper.Document/Paper.Content/more" })
            await Is("400 malformed Nodi.Malformed", "boss", $"{path}?name=a.png");
        foreach (var query in new[] { "", "?name=", "?name=..", "?name=a%2Fb", "?name=a%5Cb", "?name=a%0A", "?name=a&name=b", "?nam=a", $"?name={new string('n', 256)}" })
            await Is("400 malformed Nodi.Malformed", "boss", plan + query);
        foreach (var type in new[] { null, "image", "Image/png", "image/png; q=1", "image/*" })
            await Is("400 malformed Nodi.Malformed", "boss", $"{plan}?name=a.png", type: type);

        await Is("400 invalid Nodi.NoType", "boss", $"files/{a}/Paper.Nothing/Paper.Content?name=a.png");
        await Is("400 invalid Nodi.NoProperty", "boss", $"files/{a}/Paper.Nothing?name=a.png");
        await Is("400 invalid Nodi.NoProperty", "boss", $"files/{ra}/Paper.FloorPlan?name=a.png");
        await Is("400 invalid Nodi.NoAction", "boss", $"files/{a}/Paper.Install/Paper.Image?name=a.png");
        await Is("400 invalid Nodi.WrongParent", "boss", $"files/{ra}/Paper.Document/Paper.Content?name=a.png");
        await Is("400 invalid Nodi.WrongPlace", "boss", $"files/{a}/Nodi.Name?name=a.png");

        await Is("403 forbidden Nodi.Forbidden", "olga", $"{plan}?name=a.png");
        await Is("404 not_found Nodi.NotFound", "olga", $"files/{Id("B")}/Paper.FloorPlan?name=a.png");
        await Is("404 not_found Nodi.NotFound", "olga", $"files/{Uuid.NewRandom()}/Paper.FloorPlan?name=a.png");
        await Is("409 not_now Nodi.NotNow", "boss", $"files/{ra}/Paper.Install/Paper.Image?name=a.png");
        await Is("413 invalid Nodi.MaxSize", "boss", $"files/{a}/Paper.Pictures?name=a.png", new byte[1_001]);
        await Is("415 invalid Nodi.Accept", "boss", $"{plan}?name=a.gif", type: "image/gif");

        var chunked = new StreamContent(new Endless(3));
        chunked.Headers.ContentType = new("image/png");
        Assert.AreEqual("411 malformed Nodi.Malformed", await Outcome(await server.SendAsync("boss", HttpMethod.Post, $"{plan}?name=a.png", chunked)));

        Assert.IsEmpty(server.Test.Store.Files, "nothing of any of them is stored");
        Assert.IsEmpty(server.Faults);
        Assert.IsEmpty(server.Records, "and no record is made");
        Assert.AreEqual(0, (await Uploaded(await server.UploadAsync("boss", $"files/{a}/Paper.Pictures?name=a.png", []))).Size);
        Assert.AreEqual(1_000, (await Uploaded(await server.UploadAsync("boss", $"files/{a}/Paper.Pictures?name=a.png", new byte[1_000]))).Size);
    }

    /// <summary>Does not know its length.</summary>
    private sealed class Endless(int size) : MemoryStream(new byte[size])
    {
        public override bool CanSeek => false;
    }

    [TestMethod]
    public async Task Requests_for_files_need_a_valid_token_in_the_header()
    {
        await using var server = await StartAsync();
        var (file, olga) = (await server.HoldAsync(Id("A"), FloorPlan, [1, 2, 3]), await server.Test.Token("olga"));
        var paths = new[] { (HttpMethod.Post, $"files/{Id("A")}/Paper.FloorPlan?name=a.png"), (HttpMethod.Get, $"files/{Id("A")}/Paper.FloorPlan/{file.Id}"), (HttpMethod.Get, "files/x") };
        foreach (var (method, path) in paths)
        {
            foreach (var header in new[] { null, "", "Bearer", "Bearer ", "Bearer x", olga, $"Basic {olga}", $"Digest {olga}", $"Bearer {olga}x", $"Bearer {olga}, Bearer {olga}" })
            {
                using var response = await server.SendAsync(null, method, path, method == HttpMethod.Post ? Bytes([1]) : null, r =>
                {
                    if (header is not null)
                        r.Headers.TryAddWithoutValidation("Authorization", header);
                });
                Assert.AreEqual("Bearer", response.Headers.WwwAuthenticate.ToString());
                Assert.AreEqual("401 forbidden Nodi.NotSignedIn", await Outcome(response), $"{method} {header}");
            }
        }
        using (var twice = await Socket.ConnectAsync(server))
        {
            await twice.BeginAsync(server, "boss", 1, $"Authorization: Bearer {olga}\r\n");
            Assert.StartsWith("HTTP/1.1 401 Unauthorized\r\n", await twice.ReceiveAsync("Nodi.NotSignedIn"));
        }
        Assert.AreEqual("200", await Outcome(await server.SendAsync(null, HttpMethod.Get, paths[1].Item2, more: r => r.Headers.TryAddWithoutValidation("Authorization", $"bearer {olga}"))), "the name of the scheme can be in any case");
        await server.Test.Do(null, s => s.Set(Id("olga"), Core.Enabled, false));
        Assert.AreEqual("401 forbidden Nodi.NotSignedIn", await Outcome(await server.SendAsync(null, HttpMethod.Get, paths[1].Item2, more: r => r.Headers.Authorization = new("Bearer", olga))));
    }

    [TestMethod]
    public async Task Files_are_served_only_over_HTTPS_or_to_a_trusted_proxy()
    {
        await using var server = await StartAsync(isTrusted: false);
        Assert.AreEqual("403", await Outcome(await server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png")));
        Assert.AreEqual("403", await Outcome(await server.DownloadAsync("boss", Id("A"), "Paper.FloorPlan", Uuid.NewRandom())));
    }

    [TestMethod]
    public async Task A_server_whose_store_holds_no_files_and_one_whose_store_fails_say_so()
    {
        await using (var server = await StartAsync())
        {
            server.Test.Store.Creating = _ => throw new IOException("The disk is full.");
            Assert.AreEqual("500 failed Nodi.Failed", await Outcome(await server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png")));
            Assert.AreEqual("an upload", server.Faults.Single());
            server.Test.Store.Creating = _ => throw new OperationCanceledException("The store gives up by itself.");
            Assert.AreEqual("500 failed Nodi.Failed", await Outcome(await server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png")));
            Assert.HasCount(2, server.Faults);
        }
        var withoutFiles = Cctv.LoadInto(new Server { SignIn = Quick }).Load(Papers.Module).Handle(Install, _ => Task.CompletedTask);   // and without a store
        var engine = await withoutFiles.StartAsync();
        await engine.DoAsync(Fill);
        await using var host = await GatewayHost.StartAsync(engine);
        using var http = host.Http();
        http.DefaultRequestHeaders.Authorization = new("Bearer", (await engine.SignInAsync("boss", Passphrase, IPAddress.Loopback)).Token);
        Assert.AreEqual("400 invalid Nodi.NoFiles", await Outcome(await http.PostAsync($"files/{Id("A")}/Paper.FloorPlan?name=a.png", Bytes([1]))));
        Assert.AreEqual("404 not_found Nodi.NoFile", await Outcome(await http.GetAsync($"files/{Id("A")}/Paper.FloorPlan/{Uuid.NewRandom()}")));
    }

    /// <summary>A connection on which a test sees each byte that the server sends, and sends each byte itself.</summary>
    private sealed class Socket : IDisposable
    {
        private readonly TcpClient _client = new();

        public static async Task<Socket> ConnectAsync(Served server)
        {
            var socket = new Socket();
            await socket._client.ConnectAsync(IPAddress.Loopback, server.Host.Port);
            return socket;
        }

        /// <summary>The head of an upload to a floor plan of site A.</summary>
        public async Task BeginAsync(Served server, string account, long size, string more = "")
            => await SendAsync(Encoding.ASCII.GetBytes($"POST /files/{Id("A")}/Paper.FloorPlan?name=a.png HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer {await server.Test.Token(account)}\r\nContent-Type: image/png\r\nContent-Length: {size}\r\n{more}\r\n"));

        public Task SendAsync(byte[] bytes) => _client.GetStream().WriteAsync(bytes).AsTask();

        /// <summary>What arrives until it contains a text, or nothing more arrives for a while.</summary>
        public async Task<string> ReceiveAsync(string until, TimeSpan? within = null)
        {
            var (text, buffer) = ("", new byte[4096]);
            using var timeout = new CancellationTokenSource(within ?? Machine.More(TimeSpan.FromSeconds(4)));   // less than the 5 seconds for which Kestrel reads on
            try
            {
                while (!text.Contains(until, StringComparison.Ordinal) && await _client.GetStream().ReadAsync(buffer, timeout.Token) is > 0 and var read)
                    text += Encoding.ASCII.GetString(buffer, 0, read);
            }
            catch (OperationCanceledException)
            {
            }
            return text;
        }

        public void Dispose() => _client.Dispose();
    }

    [TestMethod]
    public async Task A_refusal_comes_before_the_bytes_and_the_server_asks_for_them_only_if_it_accepts_the_upload()
    {
        await using var server = await StartAsync();
        using (var refused = await Socket.ConnectAsync(server))
        {
            await refused.BeginAsync(server, "olga", 1_000_000, "Expect: 100-continue\r\n");
            var answer = await refused.ReceiveAsync("Nodi.Forbidden");
            Assert.StartsWith("HTTP/1.1 403 Forbidden\r\n", answer, "without 100 Continue before it");
            Assert.Contains("Nodi.Forbidden", answer);
        }
        using (var refused = await Socket.ConnectAsync(server))
        {
            await refused.BeginAsync(server, "olga", 1_000_000);
            await refused.SendAsync(new byte[10]);
            Assert.StartsWith("HTTP/1.1 403 Forbidden\r\n", await refused.ReceiveAsync("Nodi.Forbidden"), "without waiting for the rest");
        }
        using var accepted = await Socket.ConnectAsync(server);
        await accepted.BeginAsync(server, "boss", 5, "Expect: 100-continue\r\n");
        Assert.AreEqual("HTTP/1.1 100 Continue\r\n\r\n", await accepted.ReceiveAsync("\r\n\r\n"));
        await accepted.SendAsync([1, 2, 3, 4, 5]);
        Assert.StartsWith("HTTP/1.1 201 Created\r\n", await accepted.ReceiveAsync("\"size\":5}"));
        Assert.HasCount(1, server.Test.Store.Files);
    }

    [TestMethod]
    public async Task Nothing_remains_of_an_upload_whose_client_goes_away()
    {
        await using var server = await StartAsync(new() { Uploads = 2 });
        for (var i = 0; i < 6; i++)
        {
            using var socket = await Socket.ConnectAsync(server);
            await socket.BeginAsync(server, "boss", 1_000, "Expect: 100-continue\r\n");
            Assert.AreEqual("HTTP/1.1 100 Continue\r\n\r\n", await socket.ReceiveAsync("\r\n\r\n"), "earlier ones do not count any more");
            await socket.SendAsync(new byte[500]);
            if (i % 2 == 0)
                await Task.Delay(20);
            socket.Dispose();
            await ProtocolTests.WaitAsync(() => server.Host.Gateway.Transfers == 0);
        }
        Assert.IsEmpty(server.Test.Store.Files);
        Assert.IsEmpty(server.Faults, "which is no fault of the server");
    }

    [TestMethod]
    public async Task An_account_has_as_many_uploads_at_the_same_time_as_B4_allows()
    {
        await using var server = await StartAsync(new() { Uploads = 2 });
        var (go, begun) = (new TaskCompletionSource(), 0);
        server.Test.Store.Creating = _ => { Interlocked.Increment(ref begun); return go.Task; };
        var path = $"files/{Id("A")}/Paper.FloorPlan?name=a.png";
        var running = Enumerable.Range(0, 2).Select(_ => server.UploadAsync("boss", path)).ToList();
        await ProtocolTests.WaitAsync(() => Volatile.Read(ref begun) == 2);
        Assert.AreEqual("429 not_now Nodi.TooManyUploads", await Outcome(await server.UploadAsync("boss", path)));
        go.SetResult();
        foreach (var upload in running)
            await Uploaded(await upload);
        await Uploaded(await server.UploadAsync("boss", path));
    }

    // ---- downloading (B6) ----

    [TestMethod]
    public async Task A_download_has_the_headers_of_B6_and_can_be_partial_or_left_out()
    {
        await using var server = await StartAsync();
        var bytes = RandomBytes(100_000);
        var file = await server.HoldAsync(Id("A"), FloorPlan, bytes, "Süd \"1\".png");
        using (var whole = await server.DownloadAsync("olga", Id("A"), "Paper.FloorPlan", file.Id))
        {
            Assert.AreEqual(HttpStatusCode.OK, whole.StatusCode);
            CollectionAssert.AreEqual(bytes, await whole.Content.ReadAsByteArrayAsync());
            Assert.AreEqual(("image/png", 100_000L), (whole.Content.Headers.ContentType?.ToString(), whole.Content.Headers.ContentLength!.Value));
            Assert.AreEqual(("attachment", file.Name), (whole.Content.Headers.ContentDisposition!.DispositionType, whole.Content.Headers.ContentDisposition.FileNameStar));
            Assert.AreEqual("nosniff", whole.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.AreEqual($"\"{file.Id}\"", whole.Headers.ETag!.ToString());
            CollectionAssert.AreEquivalent(new[] { "private", "no-cache" }, whole.Headers.CacheControl!.ToString().Split(", "));
        }
        using (var part = await server.DownloadAsync("olga", Id("A"), "Paper.FloorPlan", file.Id, r => r.Headers.Range = new(10, 19)))
        {
            Assert.AreEqual(HttpStatusCode.PartialContent, part.StatusCode);
            CollectionAssert.AreEqual(bytes[10..20], await part.Content.ReadAsByteArrayAsync());
            Assert.AreEqual("bytes 10-19/100000", part.Content.Headers.ContentRange!.ToString());
        }
        using (var none = await server.DownloadAsync("olga", Id("A"), "Paper.FloorPlan", file.Id, r => r.Headers.IfNoneMatch.Add(new($"\"{file.Id}\""))))
        {
            Assert.AreEqual(HttpStatusCode.NotModified, none.StatusCode);
            Assert.IsEmpty(await none.Content.ReadAsByteArrayAsync());
        }
        Assert.AreEqual("404 not_found Nodi.NoFile", await Outcome(await server.DownloadAsync("max", Id("A"), "Paper.Private", file.Id, r => r.Headers.IfNoneMatch.Add(new($"\"{file.Id}\"")))), "who may not read it does not learn that it is the same");
        foreach (var path in new[] { "files", $"files/{Id("A")}", $"files/{Id("A")}/Paper.FloorPlan", $"files/{Id("A")}/Paper.FloorPlan/x", $"files/x/Paper.FloorPlan/{file.Id}", $"files/{Id("A")}/Paper.FloorPlan/{file.Id}/more" })
            Assert.AreEqual("400 malformed Nodi.Malformed", await Outcome(await server.SendAsync("olga", HttpMethod.Get, path)), path);
        Assert.IsEmpty(server.Faults);
        Assert.IsEmpty(server.Records, "FloorPlan has no AuditDownloads");
    }

    [TestMethod]
    public async Task An_account_downloads_exactly_what_its_view_names_where_it_names_it()
    {
        await using var server = await StartAsync();
        var (a, b) = (Id("A"), Id("B"));
        var (plan, secret, deed, portrait) = (await server.HoldAsync(a, FloorPlan, [1]), await server.HoldAsync(a, Private, [2]), await server.HoldAsync(b, Contract, [3]), await server.HoldAsync(Id("olga"), Portrait, [4]));
        await server.Test.Do("boss", s => { s.Set(b, FloorPlan, plan); s.Put(a, Pictures, "a/b", plan); });
        var (unused, there) = (await server.Engine.UploadAsync(Id("boss"), FilePlace.Of(Id("olga"), Portrait), "a.png", "image/png", 1, new MemoryStream([5])), 0);
        Uuid[] files = [plan.Id, secret.Id, deed.Id, portrait.Id, unused.Id, Uuid.NewRandom()];
        foreach (var account in new[] { "boss", "ada", "max", "olga", "tom" })
        {
            var (token, view) = (await server.Test.Token(account), server.Engine.Read(Id(account)));
            foreach (var node in new[] { a, b, Id("olga"), Id("ada"), Core.RootId, Uuid.NewRandom() })
            {
                foreach (var property in new Property[] { FloorPlan, Private, Pictures, Contract, Portrait, Core.Name })
                {
                    foreach (var file in files)
                    {
                        var isRead = view.Find(node)?.Facts().Any(f => f.Property == property.Name && (f.Json?.Contains(file.ToString(), StringComparison.Ordinal) ?? false)) ?? false;
                        var outcome = await Outcome(await server.SendAsync(null, HttpMethod.Get, $"files/{node}/{property.Name}/{file}", more: r => r.Headers.Authorization = new("Bearer", token)));
                        Assert.AreEqual(isRead ? "200" : "404 not_found Nodi.NoFile", outcome, $"{account} {NameOf(node)} {property} {file}");
                        there += isRead ? 1 : 0;
                    }
                }
            }
        }
        Assert.IsGreaterThan(10, there);
    }

    [TestMethod]
    public async Task A_download_that_has_started_completes_whatever_happens_to_the_file()
    {
        await using var server = await StartAsync();
        var bytes = RandomBytes(20_000_000);
        var film = await server.HoldAsync(Id("A"), Film, bytes);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"files/{Id("A")}/Deed.Film/{film.Id}");
        request.Headers.Authorization = new("Bearer", await server.Test.Token("olga"));
        using var response = await server.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        await server.Test.Do(null, s => { s.Set(Id("olga"), Core.Enabled, false); s.Clear(Id("A"), Film); });
        Assert.DoesNotContain(film.Id, server.Test.Store.Files);
        CollectionAssert.AreEqual(bytes, await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>A file whose disk fails after some of it.</summary>
    private sealed class Failing(byte[] bytes, int after) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
            => Position >= after ? throw new IOException("The disk failed.") : base.ReadAsync(buffer[..Math.Min(buffer.Length, after - (int)Position)], cancelled);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancelled) => ReadAsync(buffer.AsMemory(offset, count), cancelled).AsTask();
    }

    [TestMethod]
    public async Task A_download_whose_disk_fails_does_not_look_like_a_whole_file()
    {
        await using var server = await StartAsync();
        var contract = await server.HoldAsync(Id("A"), Contract, RandomBytes(300_000));
        server.Test.Store.Opening = _ => new Failing(new byte[300_000], 100_000);
        await Assert.ThrowsAsync<HttpRequestException>(() => server.DownloadAsync("boss", Id("A"), "Deed.Contract", contract.Id));
        server.Test.Store.Opening = _ => new Failing(new byte[300_000], 0);
        using (var none = await server.DownloadAsync("boss", Id("A"), "Deed.Contract", contract.Id))
        {
            Assert.IsNull(none.Headers.ETag);
            Assert.IsNull(none.Content.Headers.ContentDisposition);
            Assert.AreEqual("500 failed Nodi.Failed", await Outcome(none));
        }
        server.Test.Store.Opening = _ => throw new IOException("The disk failed.");
        Assert.AreEqual("500 failed Nodi.Failed", await Outcome(await server.DownloadAsync("boss", Id("A"), "Deed.Contract", contract.Id)));
        await ProtocolTests.WaitAsync(() => server.Records.Count == 3);
        CollectionAssert.AreEqual(new[] { "a download", "a download", "a download" }, server.Faults.ToList());
        Assert.IsTrue(server.Records.All(r => (r.Why, r.Name) == ("failed", "Nodi.Failed") && !r.Request!.Contains("value", StringComparison.Ordinal)));
        Assert.IsEmpty(server.Host.KestrelErrors, "the Gateway cuts the answer off itself");

        server.Test.Store.Opening = _ => null;   // the file is deleted after the account was found to read it
        Assert.AreEqual("404 not_found Nodi.NoFile", await Outcome(await server.DownloadAsync("boss", Id("A"), "Deed.Contract", contract.Id)));
        await ProtocolTests.WaitAsync(() => server.Records.Count == 4);
        Assert.IsTrue(server.Records.Last() is { Name: "Nodi.NoFile" } last && !last.Request!.Contains("value", StringComparison.Ordinal));
    }

    /// <summary>A file whose disk answers only when the reader gives up.</summary>
    private sealed class Silent(TaskCompletionSource reached) : MemoryStream(new byte[1_000])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancelled = default)
        {
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancelled);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancelled) => ReadAsync(buffer.AsMemory(offset, count), cancelled).AsTask();
    }

    [TestMethod]
    public async Task A_download_ends_when_its_client_goes_away()
    {
        await using var server = await StartAsync();
        var contract = await server.HoldAsync(Id("A"), Contract, new byte[1_000]);
        var (reached, giving) = (new TaskCompletionSource(), new CancellationTokenSource());
        server.Test.Store.Opening = _ => new Silent(reached);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"files/{Id("A")}/Deed.Contract/{contract.Id}");
        request.Headers.Authorization = new("Bearer", await server.Test.Token("boss"));
        var download = server.Http.SendAsync(request, giving.Token);
        await reached.Task;
        server.Test.Time.Now += TimeSpan.FromSeconds(3);
        await giving.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => download);
        await ProtocolTests.WaitAsync(() => server.Host.Gateway.Transfers == 0);
        Assert.IsEmpty(server.Faults);
        var record = server.Records.Single();
        Assert.AreEqual((null, TimeSpan.FromSeconds(3)), (record.Why, record.Ended - record.Arrived));
    }

    // ---- the records of downloads (B9) ----

    [TestMethod]
    public async Task Each_request_for_a_file_from_a_property_with_AuditDownloads_has_a_record_unless_its_node_does_not_exist()
    {
        await using var server = await StartAsync();
        var (a, b) = (Id("A"), Id("B"));
        var contract = await server.HoldAsync(a, Contract, RandomBytes(1_000), "contract \"ž\".png");
        await server.Test.Do("boss", s => s.Set(b, Contract, contract));
        var gone = Uuid.NewRandom();
        var json = JsonSerializer.Serialize(contract, NodiJson.Options);
        List<string> expected = [];
        async Task Get(string status, string account, Uuid node, Uuid file, Action<HttpRequestMessage>? more = null)
        {
            server.Test.Time.Now += TimeSpan.FromSeconds(1);
            var outcome = await Outcome(await server.DownloadAsync(account, node, "Deed.Contract", file, r => { r.Headers.Add("X-Forwarded-For", "198.51.100.7"); more?.Invoke(r); }));
            Assert.AreEqual(status, outcome);
            var refusal = outcome.StartsWith("404", StringComparison.Ordinal);
            expected.Add($$$"""{{{NameOf(Id(account))}}} 198.51.100.7 {{{server.Test.Time.Now:T}}} {"op":"download","node":"{{{node}}}","property":"Deed.Contract","file":"{{{file}}}"{{{(refusal ? "" : $",\"value\":{json}")}}}} {{{(refusal ? "not_found Nodi.NoFile" : " ")}}}""");
        }
        await Get("200", "boss", a, contract.Id);
        await Get("206", "boss", a, contract.Id, r => r.Headers.Range = new(0, 9));
        await Get("304", "boss", a, contract.Id, r => r.Headers.IfNoneMatch.Add(new($"\"{contract.Id}\"")));
        await Get("404 not_found Nodi.NoFile", "boss", a, gone);
        await Get("404 not_found Nodi.NoFile", "olga", a, contract.Id);
        await Get("404 not_found Nodi.NoFile", "olga", b, contract.Id);   // which she does not see
        await Get("404 not_found Nodi.NoFile", "boss", Id("ra"), contract.Id);   // whose type does not have the property

        // none of these
        await server.DownloadAsync("boss", gone, "Deed.Contract", contract.Id);
        await server.DownloadAsync("boss", a, "Paper.FloorPlan", contract.Id);
        await server.DownloadAsync("boss", a, "Deed.Nothing", contract.Id);
        await server.DownloadAsync(null, a, "Deed.Contract", contract.Id);
        await server.SendAsync("boss", HttpMethod.Get, $"files/{a}/Deed.Contract/x");
        await server.UploadAsync("boss", $"files/{a}/Deed.Contract?name=a.png");
        await ProtocolTests.WaitAsync(() => server.Host.Gateway.Transfers == 0);

        var records = server.Records.ToList();
        Assert.AreEqual(string.Join("\n", expected), string.Join("\n", records.Select(r => $"{NameOf(r.Account)} {r.Address} {r.Arrived:T} {r.Request} {r.Why} {r.Name}")));
        Assert.HasCount(7, records.Select(r => r.Id).Distinct());
        Assert.IsTrue(records.All(r => r.Ended == r.Arrived && r.Size == Encoding.UTF8.GetByteCount(r.Request!)));
        CollectionAssert.AreEqual(new[] { a, a, a, a, a, b, Id("ra") }, records.Select(r => r.Nodes().Single()).ToList(), "each concerns its node (E6)");
    }

    // ---- stopping (H8) ----

    [TestMethod]
    public async Task A_Gateway_that_stops_gives_up_the_uploads_and_downloads_that_are_running()
    {
        await using var server = await StartAsync();
        var film = await server.HoldAsync(Id("A"), Film, RandomBytes(60_000_000));
        var before = server.Test.Store.Files;
        using var upload = await Socket.ConnectAsync(server);
        await upload.BeginAsync(server, "boss", 1_000, "Expect: 100-continue\r\n");
        await upload.ReceiveAsync("\r\n\r\n");
        await upload.SendAsync(new byte[500]);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"files/{Id("A")}/Deed.Film/{film.Id}");
        request.Headers.Authorization = new("Bearer", await server.Test.Token("boss"));
        using var download = await server.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.AreEqual(2, server.Host.Gateway.Transfers);

        await server.Host.Gateway.StopAsync().WaitAsync(Machine.More(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(0, server.Host.Gateway.Transfers, "it has waited for them");
        await Assert.ThrowsAsync<IOException>(() => upload.ReceiveAsync("\r\n\r\n"));
        await Assert.ThrowsAsync<HttpRequestException>(() => download.Content.ReadAsByteArrayAsync());
        Assert.IsTrue(before.SetEquals(server.Test.Store.Files), "nothing remains of the upload");
        Assert.IsEmpty(server.Faults);
        var record = server.Records.Single();
        Assert.IsTrue(record.Why is null && record.Request!.Contains("\"value\"", StringComparison.Ordinal), "the client has received a part of the file");
        Assert.AreEqual("503", await Outcome(await server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png")));
        Assert.AreEqual("503", await Outcome(await server.DownloadAsync("boss", Id("A"), "Deed.Film", film.Id)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_Gateway_that_stops_waits_until_the_store_has_given_up_an_upload(bool storeFails)
    {
        await using var server = await StartAsync();
        await Uploaded(await server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png"));   // which ends before
        var (go, begun) = (new TaskCompletionSource(), new TaskCompletionSource());
        server.Test.Store.Creating = _ => { begun.SetResult(); return go.Task; };
        var upload = server.UploadAsync("boss", $"files/{Id("A")}/Paper.FloorPlan?name=a.png");
        await begun.Task;
        var stopping = server.Host.Gateway.StopAsync();
        Assert.AreNotSame(stopping, await Task.WhenAny(stopping, Task.Delay(100)));
        if (storeFails)
            go.SetException(new IOException("The disk is full."));
        else
            go.SetResult();
        await stopping.WaitAsync(Machine.More(TimeSpan.FromSeconds(5)));
        if (storeFails)
            Assert.AreEqual("500 failed Nodi.Failed", await Outcome(await upload));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => upload);
        Assert.HasCount(storeFails ? 1 : 0, server.Faults);
    }

    // ---- Nodi.Client ----

    private sealed class Told : IProgress<long>
    {
        public List<long> Values { get; } = [];
        public void Report(long value) => Values.Add(value);
    }

    [TestMethod]
    public async Task The_library_uploads_and_downloads_files_of_any_size_and_reports_its_progress()
    {
        await using var server = await StartAsync();
        await using var boss = await NodiClient.ConnectAsync(server.Host.Server(), await server.Test.Token("boss"));
        var (a, bytes) = (Id("A"), RandomBytes(31_000_000));   // Kestrel accepts 30 MB by default
        using var content = new MemoryStream(bytes) { Position = 1_000 };
        var (sent, received) = (new Told(), new Told());
        var film = await boss.UploadAsync(FilePlace.Of(a, Film), "a.mkv", "video/x-matroska", content, sent);
        Assert.AreEqual(("a.mkv", "video/x-matroska", 30_999_000L), (film.Name, film.MediaType, film.Size), "from its position");
        Assert.IsTrue(content.CanRead, "the stream belongs to the application");
        await boss.WriteAsync(w => w.Set(a, Film, film));
        Assert.AreEqual(film, boss.Copy.Get(a).Get(Film));
        await using (var stream = await boss.DownloadAsync(a, Film, film, received))
        {
            var read = new MemoryStream();
            await stream.CopyToAsync(read);
            Assert.IsTrue(read.ToArray().AsSpan().SequenceEqual(bytes.AsSpan(1_000)));
        }
        foreach (var told in new[] { sent, received })
        {
            Assert.IsGreaterThan(10, told.Values.Count);
            CollectionAssert.AreEqual(told.Values.Order().Distinct().ToList(), told.Values);
            Assert.AreEqual(film.Size, told.Values[^1]);
        }

        // with names, for each kind of place
        await server.Test.Do(null, s => s.Set(Id("ra"), State, RecorderState.Online));
        foreach (var (node, typeOrAction, property) in new[] { (a, null, "Paper.FloorPlan"), (a, "Paper.Document", "Paper.Content"), (Id("ra"), "Paper.Install", "Paper.Image") })
            Assert.AreEqual(3, (await boss.UploadAsync(FilePlace.Named(node, typeOrAction, property), "a.png", "image/png", new MemoryStream([1, 2, 3]))).Size);
        await using var same = await boss.DownloadAsync(a, "Deed.Film", film.Id);
        Assert.AreEqual(bytes[1_000], same.ReadByte());
        await using var last = await boss.DownloadAsync(a, "Deed.Film", film.Id, received);
        Assert.AreEqual(bytes[1_000], last.ReadByte());
        Assert.AreEqual(1, received.Values[^1]);
        Assert.AreEqual(2, server.Host.Gateway.Transfers);
        await same.DisposeAsync();
        await last.DisposeAsync();
        await ProtocolTests.WaitAsync(() => server.Host.Gateway.Transfers == 0);
        Assert.IsEmpty(server.Host.KestrelErrors);
    }

    [TestMethod]
    public async Task Random_names_of_files_arrive_unchanged_or_are_not_sent()
    {
        await using var server = await StartAsync();
        await using var boss = await NodiClient.ConnectAsync(server.Host.Server(), await server.Test.Token("boss"));
        var (random, refused) = (new Random(7), 0);
        string[] parts = ["a", "é", "😀", "\uD83D", "/", "\\", ".", "\u001F", " ", "\"", "%2F", "%", "+", "&name=b", "=", "#", "?", ";", "'", "\u2028", "\uFFFD"];
        for (var i = 0; i < 200; i++)
        {
            var name = string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => Randomly.Pick(random, parts)));
            if (!FileRef.IsName(name))
            {
                Assert.AreEqual("name", (await Assert.ThrowsExactlyAsync<ArgumentException>(() => boss.UploadAsync(FilePlace.Of(Id("A"), FloorPlan), name, "image/png", new MemoryStream([1])))).ParamName);
                refused++;
                continue;
            }
            var file = await boss.UploadAsync(FilePlace.Of(Id("A"), FloorPlan), name, "image/png", new MemoryStream([1]));
            Assert.AreEqual(name, file.Name);
            await server.Test.Do("boss", s => s.Set(Id("A"), FloorPlan, file));
            using var response = await server.DownloadAsync("boss", Id("A"), "Paper.FloorPlan", file.Id);
            Assert.AreEqual(name, response.Content.Headers.ContentDisposition!.FileNameStar);
        }
        Assert.IsInRange(40, 160, refused);
    }

    [TestMethod]
    public async Task The_library_throws_what_the_server_refused_and_what_it_does_not_send()
    {
        var server = await StartAsync();
        await using var olga = await NodiClient.ConnectAsync(server.Host.Server(), await server.Test.Token("olga"));
        var (a, one) = (Id("A"), new MemoryStream(new byte[2_000]));   // .NET sends up to 1 KiB even after a refusal, so that it can use the TCP connection again
        var told = new Told();
        var refused = await Assert.ThrowsExactlyAsync<Refused>(() => olga.UploadAsync(FilePlace.Of(a, FloorPlan), "a.png", "image/png", one, told));
        Assert.AreEqual((Why.Forbidden, "Nodi.Forbidden", (Uuid?)a, "Paper.FloorPlan"), (refused.Why, refused.Name, refused.Problems[0].Node, refused.Problems[0].Property));
        Assert.IsEmpty(told.Values, "none of the bytes were sent");
        Assert.AreEqual("Nodi.NoFile", (await Assert.ThrowsExactlyAsync<Refused>(() => olga.DownloadAsync(a, FloorPlan, Unknown))).Name);
        Assert.AreEqual("mediaType", (await Assert.ThrowsExactlyAsync<ArgumentException>(() => olga.UploadAsync(FilePlace.Of(a, FloorPlan), "a.png", "image/PNG", one))).ParamName);
        Assert.AreEqual("content", (await Assert.ThrowsExactlyAsync<ArgumentException>(() => olga.UploadAsync(FilePlace.Of(a, FloorPlan), "a.png", "image/png", new Endless(1)))).ParamName);
        Assert.AreEqual("Nodi.NoProperty", (await Assert.ThrowsExactlyAsync<Refused>(() => olga.UploadAsync(FilePlace.Named(a, null, "Paper.FloorPlan?name=b#/x"), "a.png", "image/png", one))).Name, "a name stays one part of the path");

        // a download that does not complete
        var plan = await server.HoldAsync(a, FloorPlan, RandomBytes(300_000));
        server.Test.Store.Opening = _ => new Failing(new byte[300_000], 100_000);
        await using (var stream = await olga.DownloadAsync(a, FloorPlan, plan))
            await Assert.ThrowsAsync<IOException>(() => stream.CopyToAsync(new MemoryStream()));

        // while the server does not admit clients, and when it is gone
        await server.Host.Gateway.StopAsync();
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await Assert.ThrowsExactlyAsync<HttpRequestException>(() => olga.DownloadAsync(a, FloorPlan, Unknown))).StatusCode);
        await server.DisposeAsync();
        Assert.IsNull((await Assert.ThrowsExactlyAsync<HttpRequestException>(() => olga.DownloadAsync(a, FloorPlan, Unknown))).StatusCode);
        await olga.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => olga.DownloadAsync(a, FloorPlan, Unknown));
    }

    [TestMethod]
    public async Task The_library_ends_uploads_with_its_connection_and_sends_none_after_the_token_is_no_longer_valid()
    {
        await using var server = await StartAsync();
        var (path, go, begun) = (FilePlace.Of(Id("A"), FloorPlan), new TaskCompletionSource(), new TaskCompletionSource());
        server.Test.Store.Creating = _ => { begun.TrySetResult(); return go.Task; };
        var boss = await NodiClient.ConnectAsync(server.Host.Server(), await server.Test.Token("boss"));
        var running = boss.UploadAsync(path, "a.png", "image/png", new MemoryStream([1]));
        await begun.Task;
        await boss.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => running);
        go.SetResult();

        await using var ada = await NodiClient.ConnectAsync(server.Host.Server(), await server.Test.Token("ada"));
        var stopped = new TaskCompletionSource<Exception>();
        ada.Stopped += (_, why) => stopped.TrySetResult(why);
        await server.Test.Do(null, s => s.Set(Id("ada"), Core.Enabled, false));
        var why = await stopped.Task.WaitAsync(Machine.More(TimeSpan.FromSeconds(10)));
        Assert.AreSame(why, await Assert.ThrowsAsync<Exception>(() => ada.UploadAsync(path, "a.png", "image/png", new MemoryStream([1]))));
    }
}
