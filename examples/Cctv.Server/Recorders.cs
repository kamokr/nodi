using Strom;

namespace Examples;

/// <summary>
/// Runs inside the server, and keeps the state of each recorder and its channels up to date.
/// It follows the whole world as the server, so it wakes after every commit, including its own.
/// A real service would also ask the recorders again from time to time.
/// </summary>
public sealed class Recorders(Engine engine, IDevices devices) : IService
{
    public async Task RunAsync(CancellationToken stopping)
    {
        var follower = engine.Follow(null);
        await foreach (var _ in follower.ReadAllAsync(stopping))
        {
            var states = new Dictionary<Uuid, RecorderState>();
            foreach (var recorder in engine.Read().OfType(Cctv.Recorder).Where(r => r.Get(Cctv.State) == RecorderState.Unknown))
                states[recorder.Id] = await devices.StateAsync(recorder.Get(Cctv.Host)!, recorder.Get(Cctv.Port), stopping);
            if (states.Count == 0)
                continue;

            await engine.DoAsync(scope =>   // for the server; repeated if a recorder changed in the meantime
            {
                foreach (var (id, state) in states)
                {
                    if (scope.Find(id) is not { } recorder)
                        continue;   // deleted in the meantime
                    scope.Set(id, Cctv.State, state);
                    foreach (var channel in recorder.Children)
                        scope.Set(channel.Id, Cctv.State, state);
                }
            }, cancelled: stopping);
        }
    }
}
