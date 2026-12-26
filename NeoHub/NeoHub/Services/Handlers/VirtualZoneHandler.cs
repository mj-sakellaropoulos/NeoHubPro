using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;

namespace NeoHub.Services.Handlers;

public sealed class VirtualZoneHandler(IPanelStateService panels, ILogger<VirtualZoneHandler> logger)
    : INotificationHandler<SessionNotification<VirtualZoneAssignments>>
{
    public Task Handle(SessionNotification<VirtualZoneAssignments> n, CancellationToken ct)
    {
        var panel = panels.GetSession(n.SessionId);
        if (panel == null) return Task.CompletedTask;
        try
        {
            foreach (var (slot, zone) in n.MessageData.Decode())
                panel.VirtualZones.Assign(slot, zone);
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning("Ignored 0x0773 notification: {Reason}", ex.Message);
        }
        return Task.CompletedTask;
    }
}
