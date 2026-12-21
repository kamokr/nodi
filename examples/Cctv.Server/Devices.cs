namespace Examples;

/// <summary>Talks to the recorders. The server's container provides it to handlers and services.</summary>
public interface IDevices
{
    Task<RecorderState> StateAsync(string host, int port, CancellationToken cancelled);

    Task<string> IdentifyAsync(string host, int port, string? password, CancellationToken cancelled);
}

/// <summary>Stands in for real recorders: each answers after a moment, and is online.</summary>
public sealed class SimulatedDevices : IDevices
{
    public async Task<RecorderState> StateAsync(string host, int port, CancellationToken cancelled)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500), cancelled);
        return RecorderState.Online;
    }

    public async Task<string> IdentifyAsync(string host, int port, string? password, CancellationToken cancelled)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(200), cancelled);
        return $"4.2.1 at {host}:{port}";
    }
}
