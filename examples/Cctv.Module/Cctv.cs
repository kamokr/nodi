using Strom;

namespace Examples;

/// <summary>The state of a recorder or a channel, as the server last saw it.</summary>
public enum RecorderState { Unknown, Online, Offline }

/// <summary>
/// A module for video recorders and their channels, after the example in doc/strom_core_reference.md.
/// The server loads it, and clients use the same declarations to read their copies and to write.
/// </summary>
public static class Cctv
{
    // ---- permissions ----

    /// <summary>Watching a channel.</summary>
    public static readonly Permission LiveView = new("Cctv.LiveView");

    /// <summary>Seeing recorders, and asking them what they are.</summary>
    public static readonly Permission DeviceInfo = new("Cctv.DeviceInfo");

    /// <summary>Creating, changing and deleting recorders and channels. Whoever holds it also holds the other two.</summary>
    public static readonly Permission Management = new("Cctv.Management", LiveView, DeviceInfo);

    // ---- recorders ----

    /// <summary>Everyone who sees the node reads it, and only the server writes it. It is held in memory, so after a restart it is unknown until the server has asked again.</summary>
    public static readonly Property<RecorderState> State = new("Cctv.State") { Read = Permission.Anyone, Write = Permission.Nobody, Memory = true, Initial = RecorderState.Unknown };

    /// <summary>The recorder's address.</summary>
    public static readonly Property<string> Host = new("Cctv.Host") { Required = true, MaxLength = 255 };

    /// <summary>The recorder's port.</summary>
    public static readonly Property<int> Port = new("Cctv.Port") { Initial = 8000, Min = 1, Max = 65535 };

    /// <summary>What the server signs in to the recorder with. Accounts may write it, and read only that there is one.</summary>
    public static readonly Property<Secret> Password = new("Cctv.Password") { Read = Management };

    /// <summary>What the recorder reported the last time it was identified. Only the server writes it.</summary>
    public static readonly Property<string> Firmware = new("Cctv.Firmware") { Write = Permission.Nobody };

    /// <summary>Asks the recorder what it is, and writes its firmware. The caller may not write that, so the handler acts as the server.</summary>
    public static readonly NodeAction Identify = new("Cctv.Identify", DeviceInfo) { Results = [Firmware], AsServer = true };

    /// <summary>A recorder, in an ambit such as a site.</summary>
    public static readonly NodeType Recorder = new("Cctv.Recorder")
    {
        Under = () => [Core.Ambit], Read = DeviceInfo, Manage = Management,
        Properties = [Core.Name, Core.Tags, State, Host, Port, Password, Firmware],
        Actions = [Identify],
    };

    // ---- channels ----

    /// <summary>A camera that a recorder records.</summary>
    public static readonly NodeType Channel = new("Cctv.Channel")
    {
        Under = () => [Recorder], Read = LiveView, Manage = Management, Properties = [Core.Name, State],
    };

    /// <summary>What the server loads.</summary>
    public static readonly Module Module = new("Cctv") { Permissions = [LiveView, DeviceInfo, Management], Types = [Recorder, Channel] };
}
