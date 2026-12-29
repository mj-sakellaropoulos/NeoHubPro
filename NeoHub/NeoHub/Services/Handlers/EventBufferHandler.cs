using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;

namespace NeoHub.Services.Handlers;

public sealed class EventBufferHandler(IPanelStateService panels, ILogger<EventBufferHandler> logger)
    : INotificationHandler<SessionNotification<EventBufferNotification>>
{
    public Task Handle(SessionNotification<EventBufferNotification> notification, CancellationToken ct)
    {
        var session = panels.GetSession(notification.SessionId);
        if (session == null) return Task.CompletedTask;
        var message = notification.MessageData;
        var decoded = message.Decode();
        if (decoded == null) logger.LogWarning("Unexpected 0x0110 payload ({Size} bytes)", message.Data.Length);
        else logger.LogDebug("0x0110 partition {Partition} event 0x{Code:X}", decoded.Partition, decoded.Code);
        if (decoded != null && PanelActivity.Decode(decoded, notification.ReceivedAt) is { } activity)
            session.PublishActivity(activity);
        session.RequestAlarmCheck();
        session.EventLog.Append(new(notification.ReceivedAt, decoded, BitConverter.ToString(message.Data).Replace('-', ' ')));
        return Task.CompletedTask;
    }
}
