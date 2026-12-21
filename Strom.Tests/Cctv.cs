namespace Strom.Tests;

internal enum RecorderState { Unknown, Online, Offline }

/// <summary>The sample module of doc/strom_core_reference.md, with additions that the tests need.</summary>
internal static class Cctv
{
    public static readonly Permission LiveView = new("Cctv.LiveView"), Playback = new("Cctv.Playback"), Ptz = new("Cctv.Ptz"), DeviceInfo = new("Cctv.DeviceInfo");
    public static readonly Permission Management = new("Cctv.Management", LiveView, Playback, Ptz, DeviceInfo);

    // ---- recorders ----

    public static readonly Property<RecorderState> State = new("Cctv.State") { Read = Permission.Anyone, Write = Permission.Nobody, Memory = true, Initial = RecorderState.Unknown };
    public static readonly Property<string> Host = new("Cctv.Host") { Required = true, MaxLength = 255 };
    public static readonly Property<int> Port = new("Cctv.Port") { Initial = 8000, Min = 1, Max = 65535 };
    public static readonly Property<string> Username = new("Cctv.Username") { Read = Management };
    public static readonly Property<Secret> Password = new("Cctv.Password") { Read = Management };
    public static readonly Property<string> Firmware = new("Cctv.Firmware") { Write = Permission.Nobody };
    public static readonly Property<bool> Recording = new("Cctv.Recording") { Write = Permission.Nobody, Memory = true, Initial = false };

    public static readonly Rule OwnHost = new("Cctv.OwnHost", "has a host and port of its own", n =>
        n.Where(Host, n.Get(Host)).Count(o => o.Id != n.Id && o.Parent == n.Parent && o.Get(Port) == n.Get(Port)));

    public static readonly NodeAction GetDeviceInfo = new("Cctv.GetDeviceInfo", DeviceInfo) { When = [State.Is(RecorderState.Online)], Results = [Firmware] };

    public static readonly Refs Exported = new("Cctv.Exported") { To = () => [Channel!], Required = true };
    public static readonly Property<int> Count = new("Cctv.Count");
    public static readonly NodeAction Export = new("Cctv.Export", Playback) { Arguments = [Exported], Results = [Count] };

    /// <summary>Queries the device, which takes a while, and writes what it learns. The caller may not write that itself.</summary>
    public static readonly NodeAction Identify = new("Cctv.Identify", DeviceInfo) { Results = [Firmware], AsServer = true };

    /// <summary>A rare event, which may be missed (the core's Recipes): what happens often is a <c>Memory</c> fact.</summary>
    public static readonly Property<DateTimeOffset> At = new("Cctv.At") { Required = true };
    public static readonly Refs Interrupted = new("Cctv.Interrupted") { To = () => [Channel!] };
    public static readonly Signal Restarted = new("Cctv.Restarted", DeviceInfo) { Payload = [At, Interrupted] };

    public static readonly NodeType Recorder = new("Cctv.Recorder")
    {
        Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Management,
        Properties =
        [
            // the next free name
            Core.Name with { InitialFrom = n => Enumerable.Range(1, int.MaxValue).Select(i => $"Recorder {i}").First(name => n.Parent?.Children.All(c => c.Get(Core.Name) != name) ?? true) },
            Core.Tags, State, Host, Port, Username, Password, Firmware, Recording,
        ],
        Rules = [OwnHost],
        Actions = [GetDeviceInfo, Export, Identify],
        Signals = [Restarted],
    };

    // ---- channels ----

    public static readonly Property<string> Moved = new("Cctv.Moved");
    public static readonly NodeAction Move = new("Cctv.Move", Ptz) { Results = [Moved], Audit = false };   // a joystick sends many each second

    public static readonly NodeType Channel = new("Cctv.Channel")
    {
        Under = () => [Recorder], Read = LiveView, Manage = Management, Properties = [Core.Name, Core.Tags with { Write = LiveView }, State], Actions = [Move],
    };

    // ---- what refers to channels and recorders ----

    /// <summary>A layout.</summary>
    public static readonly Refs Channels = new("Cctv.Channels") { To = () => [Channel] };
    public static readonly NodeType Group = new("Cctv.Group") { Under = () => [Core.Ambit, Group!], Read = LiveView, Manage = Management, Properties = [Core.Name, Channels] };

    /// <summary>Needs its channel: the channel is not deleted while a tile shows it.</summary>
    public static readonly Ref Shown = new("Cctv.Shown") { Required = true, To = () => [Channel] };
    public static readonly NodeType Tile = new("Cctv.Tile") { Under = () => [Group], Read = LiveView, Manage = Management, Properties = [Core.Name, Shown] };

    /// <summary>Cannot exist without the node it belongs to: deleting that node deletes the bookmark.</summary>
    public static readonly Ref Of = new("Cctv.Of") { Essential = true, To = () => [Channel, Bookmark!] };
    public static readonly NodeType Bookmark = new("Cctv.Bookmark") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Of] };

    /// <summary>Prevents its recorder from being deleted while it is there. A restart removes it.</summary>
    public static readonly Ref Recorded = new("Cctv.Recorded") { To = () => [Recorder], Required = true };
    public static readonly NodeType Session = new("Cctv.Session") { Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Permission.Nobody, Memory = true, Properties = [Recorded] };

    /// <summary>Each account's own.</summary>
    public static readonly Refs Favourites = new("Cctv.Favourites") { To = () => [Channel], Needs = LiveView };
    public static readonly NodeType FavouriteList = new("Cctv.FavouriteList") { Under = () => [Core.Account], Read = Permission.Self, Manage = Permission.Self, Properties = [Core.Name, Favourites] };

    // ---- what it adds to ambits ----

    public static readonly Property<int> Retention = new("Cctv.Retention") { Initial = 30, Min = 1 };
    public static readonly Extension OfAmbits = new(Core.Ambit) { Read = DeviceInfo, Manage = Management, Properties = [Retention] };

    public static readonly Module Module = new("Cctv")
    {
        Permissions = [LiveView, Playback, Ptz, DeviceInfo, Management], Types = [Recorder, Channel, Group, Tile, Bookmark, Session, FavouriteList], Extensions = [OfAmbits],
    };

    /// <summary>The module with its handlers.</summary>
    /// <param name="module">Another version of the module.</param>
    /// <param name="device">What <see cref="Identify"/> waits for.</param>
    public static Server LoadInto(Server server, Module? module = null, Func<Task>? device = null) => server.Load(module ?? Module)
        .Handle(GetDeviceInfo, c =>
        {
            c.Results.Set(Firmware, c.Node.Get(Firmware));
            return Task.CompletedTask;
        })
        .Handle(Export, c =>
        {
            c.Results.Set(Count, c.Arguments.Get(Exported).Count);
            return Task.CompletedTask;
        })
        .Handle(Move, c =>
        {
            c.Results.Set(Moved, "moved");
            return Task.CompletedTask;
        })
        .Handle(Identify, async c =>
        {
            var host = c.Node.Get(Host);
            await (device?.Invoke() ?? Task.CompletedTask);
            c.Renew();
            if (c.Node.Get(Host) != host)
                throw new Refused(Why.NotNow, "Cctv.HostChanged", "The recorder has another host now.");
            c.Scope.Set(c.Node.Id, Firmware, $"of {host}");
            c.Results.Set(Firmware, $"of {host}");
        });
}
