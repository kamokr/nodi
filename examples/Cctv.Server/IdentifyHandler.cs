using Strom;

namespace Examples;

/// <summary>Handles <see cref="Cctv.Identify"/>. The server creates an instance from the container for each invocation.</summary>
public sealed class IdentifyHandler(IDevices devices) : IActionHandler
{
    public async Task HandleAsync(ActionContext context)
    {
        var recorder = context.Node;
        var host = recorder.Get(Cctv.Host)!;
        var firmware = await devices.IdentifyAsync(host, recorder.Get(Cctv.Port), recorder.Get(Cctv.Password)?.Value, context.Cancelled);

        context.Renew();   // the world may have changed while the recorder answered
        if (context.Node.Get(Cctv.Host) != host)
            throw new Refused(Why.NotNow, "Cctv.HostChanged", "The recorder has another host now.");

        context.Scope.Set(recorder.Id, Cctv.Firmware, firmware);   // committed when the handler returns
        context.Results.Set(Cctv.Firmware, firmware);
    }
}
