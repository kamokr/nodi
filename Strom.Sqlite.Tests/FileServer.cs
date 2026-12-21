using System.Security.Cryptography;

namespace Strom.Tests;

/// <summary>A server whose facts are stored in a file, with the sample module unless told otherwise, and restarted from the file.</summary>
internal sealed class FileServer : IAsyncDisposable
{
    private FileServer(SqliteStore store, Engine engine) => (Store, Engine) = (store, engine);

    public SqliteStore Store { get; }
    public Engine Engine { get; }

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <param name="fill">Give it the sample tree, because a new file has none.</param>
    /// <param name="setup">What it loads. Null: the sample module.</param>
    /// <param name="through">What stands between the engine and the store.</param>
    public static async Task<FileServer> StartAsync(string path, IReadOnlyList<byte[]> keys, bool fill = false, Action<Server>? setup = null, bool forgetLost = false, TimeProvider? time = null, bool endSessions = false, Func<SqliteStore, IStore>? through = null)
    {
        var store = await SqliteStore.OpenAsync(path, keys, forgetLost, endSessions);
        try
        {
            var server = new Server(through?.Invoke(store) ?? store) { Time = time ?? TimeProvider.System, SignIn = TestServer.Quick with { TokenKey = store.TokenKey } };
            (setup ?? (s => Cctv.LoadInto(s)))(server);
            var engine = await server.StartAsync();
            if (fill)
                await engine.DoAsync(TestServer.Fill);
            return new(store, engine);
        }
        catch
        {
            await store.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => Store.DisposeAsync();
}
