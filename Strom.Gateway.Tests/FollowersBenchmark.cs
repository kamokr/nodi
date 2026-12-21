using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using static Strom.Tests.TestServer;

namespace Strom.Tests;

/// <summary>
/// What many followers of one account cost, for the core's open question 4. Not a test of a law: it only reports.
/// Run it with <c>dotnet test --filter TestCategory=Benchmark</c>; it is left out of other runs by its category only if the filter says so.
/// </summary>
[TestClass]
[TestCategory("Benchmark")]
public sealed class FollowersBenchmark
{
    private static readonly string? Out = Environment.GetEnvironmentVariable("STROM_BENCH_OUT");

    private static void Report(string line)
    {
        Console.WriteLine(line);
        if (Out is not null)
            File.AppendAllText(Out, line + Environment.NewLine);
    }

    private static List<Uuid> Channels(TestServer test) => [.. test.Engine.Read(null).OfType(W.Channel).Select(n => n.Id)];

    /// <summary>A commit in which the server sets the state of some channels, as a service does.</summary>
    private static Task<long> Touch(TestServer test, List<Uuid> channels, Random random, int count, string state)
        => test.Do(null, s =>
        {
            foreach (var i in Enumerable.Range(0, count).Select(_ => random.Next(channels.Count)).Distinct())
                s.Set(channels[i], W.State, state);
        });

    private static double Percentile(List<double> values, double p)
    {
        var sorted = values.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];
    }

    /// <summary>In the kernel alone: what it costs to compute and serialize each follower's message after a commit, one follower after another on one thread.</summary>
    [TestMethod]
    public async Task Followers_in_the_kernel()
    {
        var test = await W.StartAsync();
        var channels = Channels(test);
        var random = new Random(1);
        Report($"## Kernel: followers of one account (boss, sees everything) in the example world, {Environment.ProcessorCount} logical processors");
        Report("| followers | first messages, total s (in parallel) | retained memory per follower, KB | touched per commit | per commit, all followers, ms (median) | per follower, µs (median) | p95 per commit, ms |");
        Report("|---|---|---|---|---|---|---|");
        foreach (var n in new[] { 1, 10, 100, 1000 })
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var before = GC.GetTotalMemory(true);
            var followers = Enumerable.Range(0, n).Select(_ => test.Engine.Follow(Id("boss"))).ToArray();
            var watch = Stopwatch.StartNew();
            Parallel.ForEach(followers, f => Assert.IsNotNull(f.Next()));
            var first = watch.Elapsed.TotalSeconds;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var perFollower = (GC.GetTotalMemory(true) - before) / 1024.0 / n;

            foreach (var touched in new[] { 10, 1000 })
            {
                var times = new List<double>();
                var commits = touched == 10 ? 100 : 20;
                for (var c = 0; c < commits + 5; c++)
                {
                    await Touch(test, channels, random, touched, c % 2 == 0 ? "Online" : "Offline");
                    watch.Restart();
                    foreach (var follower in followers)
                    {
                        var change = follower.Next();
                        Assert.IsNotNull(change);
                        _ = Messages.Change(change);
                    }
                    if (c >= 5)   // after some to warm up
                        times.Add(watch.Elapsed.TotalMilliseconds);
                }
                var median = Percentile(times, 0.5);
                Report($"| {n} | {first:F1} | {perFollower:F0} | {touched} | {median:F2} | {median * 1000 / n:F0} | {Percentile(times, 0.95):F2} |");
            }
            GC.KeepAlive(followers);
        }
    }

    /// <summary>A client that reads every message, and notes when the copy first reaches each commit, without parsing more than the sequence.</summary>
    private sealed class Listener : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private readonly byte[] _buffer = new byte[1 << 20];
        private readonly Stopwatch _clock;
        private Task? _reading;

        public Listener(Stopwatch clock) => _clock = clock;

        /// <summary>When the copy reached each commit, by sequence: the first message whose sequence is that or later.</summary>
        public SortedList<long, double> Reached { get; } = [];
        public long Sequence { get; private set; }
        public long Bytes { get; private set; }

        public async Task ConnectAsync(GatewayHost host, string token)
        {
            _socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
            await _socket.ConnectAsync(new UriBuilder(host.Address) { Scheme = "ws", Path = "/connect" }.Uri, CancellationToken.None);
            await _socket.SendAsync(Encoding.UTF8.GetBytes($$"""{"id": 0, "op": "hello", "protocol": 1, "token": "{{token}}"}"""), WebSocketMessageType.Text, true, CancellationToken.None);
            var gotFirst = new TaskCompletionSource();
            _reading = ReadAsync(gotFirst);
            await gotFirst.Task;
        }

        private async Task ReadAsync(TaskCompletionSource gotFirst)
        {
            try
            {
                while (true)
                {
                    var (head, length) = (Array.Empty<byte>(), 0);
                    ValueWebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(_buffer.AsMemory(), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                            return;
                        if (length == 0)
                            head = _buffer[..Math.Min(result.Count, 64)];
                        length += result.Count;
                    } while (!result.EndOfMessage);
                    Bytes += length;
                    var text = Encoding.UTF8.GetString(head);
                    if (!text.Contains("\"op\":\"change\""))
                        continue;
                    var at = text.IndexOf("\"sequence\":", StringComparison.Ordinal) + 11;
                    var end = at;
                    while (end < text.Length && char.IsAsciiDigit(text[end]))
                        end++;
                    var sequence = long.Parse(text[at..end]);
                    lock (Reached)
                        Reached[sequence] = _clock.Elapsed.TotalMilliseconds;
                    Sequence = sequence;
                    gotFirst.TrySetResult();
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
                gotFirst.TrySetException(e);
            }
        }

        /// <summary>When the copy reached a commit. Null: it has not.</summary>
        public double? When(long sequence)
        {
            lock (Reached)
            {
                foreach (var (s, at) in Reached)
                    if (s >= sequence)
                        return at;
            }
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                if (_reading is not null)
                    await _reading.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception)
            {
            }
            _socket.Dispose();
        }
    }

    /// <summary>Through the Gateway, with compression: connections of one account while the server commits ten times a second, and how long each commit takes to reach the last of them.</summary>
    [TestMethod]
    public async Task Connections_through_the_Gateway()
    {
        var test = await W.StartAsync();
        var channels = Channels(test);
        var random = new Random(2);
        await using var host = await GatewayHost.StartAsync(test.Engine, new GatewaySettings { TrustedProxies = GatewayHost.Loopback, MaxConnections = 1000 });
        var token = await test.Token("boss");
        Report($"## Gateway: connections of one account (boss), compressed, on loopback, clients in the same process, {Environment.ProcessorCount} logical processors");
        Report("| connections | connecting, s each (median) | touched per commit | commits | to the last client, ms: median | p95 | max | process CPU per commit, ms |");
        Report("|---|---|---|---|---|---|---|---|");
        foreach (var n in new[] { 1, 10, 100 })
        {
            var clock = Stopwatch.StartNew();
            var listeners = new List<Listener>();
            var connecting = new List<double>();
            for (var i = 0; i < n; i++)   // one after another, so that each first message is measured alone
            {
                var listener = new Listener(clock);
                var started = clock.Elapsed.TotalSeconds;
                await listener.ConnectAsync(host, token);
                connecting.Add(clock.Elapsed.TotalSeconds - started);
                listeners.Add(listener);
            }
            foreach (var touched in new[] { 10, 1000 })
            {
                await Task.Delay(500);
                var commits = new List<(long Sequence, double At)>();
                var count = touched == 10 ? 100 : 30;
                var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                for (var c = 0; c < count; c++)
                {
                    var due = clock.Elapsed.TotalMilliseconds + 100;
                    var sequence = await Touch(test, channels, random, touched, c % 2 == 0 ? "Online" : "Offline");
                    commits.Add((sequence, clock.Elapsed.TotalMilliseconds));
                    var wait = due - clock.Elapsed.TotalMilliseconds;
                    if (wait > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(wait));
                }
                var last = commits[^1].Sequence;
                var waited = Stopwatch.StartNew();
                while (listeners.Any(l => l.Sequence < last) && waited.Elapsed < TimeSpan.FromSeconds(120))
                    await Task.Delay(20);
                var used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / count;
                var delays = commits.Select(c => listeners.Max(l => l.When(c.Sequence) ?? double.PositiveInfinity) - c.At).ToList();
                Report($"| {n} | {Percentile(connecting, 0.5):F2} | {touched} | {count} | {Percentile(delays, 0.5):F1} | {Percentile(delays, 0.95):F1} | {delays.Max():F1} | {used:F1} |");
            }
            foreach (var listener in listeners)
                await listener.DisposeAsync();
            await Task.Delay(1000);
        }
    }
}
