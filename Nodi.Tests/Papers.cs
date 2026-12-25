using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>A module that holds files in every shape and at every kind of place, on top of the sample module.</summary>
internal static class Papers
{
    /// <summary>On ambits.</summary>
    public static readonly Property<FileRef> FloorPlan = new("Paper.FloorPlan") { Accept = ["image/png", "image/jpeg"] };
    public static readonly Map<FileRef> Pictures = new("Paper.Pictures") { Accept = ["image/*"], MaxSize = 1_000 };
    public static readonly Property<FileRef> Private = new("Paper.Private") { Read = Management };

    /// <summary>On groups: a picture for each channel.</summary>
    public static readonly Refs<FileRef> Shots = new("Paper.Shots") { To = () => [Channel] };

    /// <summary>On accounts, which each writes for itself, and administrators for others.</summary>
    public static readonly Property<FileRef> Portrait = new("Paper.Portrait") { Write = Core.ManageAccess };

    public static readonly Property<FileRef> Content = new("Paper.Content") { Required = true, MaxSize = 100 };
    public static readonly Property<FileRef> Copied = new("Paper.Copied") { InitialFrom = n => n.Get(Content) };
    public static readonly NodeType Document = new("Paper.Document") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Core.Name, Content] };

    /// <summary>Names the same file twice, once by itself.</summary>
    public static readonly NodeType Paired = new("Paper.Paired") { Under = () => [Core.Ambit], Read = LiveView, Manage = Management, Properties = [Content, Copied] };

    public static readonly Property<FileRef> Image = new("Paper.Image") { Required = true, Accept = ["application/octet-stream", "image/png"] };
    public static readonly Map<FileRef> Parts = new("Paper.Parts");

    /// <summary>Its handler is given by each test.</summary>
    public static readonly NodeAction Install = new("Paper.Install", Management) { When = [State.Is(RecorderState.Online)], Arguments = [Image, Parts, Count] };

    public static readonly Module Module = new("Paper")
    {
        Types = [Document, Paired],
        Extensions =
        [
            new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Properties = [FloorPlan, Pictures, Private] },
            new Extension(Group) { Read = LiveView, Manage = Management, Properties = [Shots] },
            new Extension(Core.Account) { Read = Permission.Self, Manage = Core.ManageAccess, Properties = [Portrait] },
            new Extension(Recorder) { Read = LiveView, Manage = Management, Actions = [Install] },
        ],
    };

    public static Task<TestServer> StartAsync(Func<ActionContext, Task>? install = null, FileSettings? files = null)
        => TestServer.StartAsync(s => s.Load(Module).Handle(Install, install ?? (_ => Task.CompletedTask)), files: files);

    public static Stream Bytes(int size) => new MemoryStream([.. Enumerable.Range(0, size).Select(i => (byte)i)]);

    public static Task<FileRef> UploadAsync(this TestServer t, string account, FilePlace place, int size = 10, string name = "north.png", string mediaType = "image/png", Stream? content = null)
        => t.Engine.UploadAsync(Id(account), place, name, mediaType, size, content ?? Bytes(size));

    /// <summary>One that no server returned.</summary>
    public static FileRef Unknown => new(Uuid.NewRandom(), "north.png", "image/png", 10);

    public static string Describe(Refused refused) => $"{refused.Why} {refused.Name}";
}
