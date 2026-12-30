using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using DSC.TLink.DLSProNet;
using NeoHub.Services.Models;

namespace NeoHub.Services.Handlers;

public sealed class EventBufferHandler(IPanelStateService panels, ISender sender, ILogger<EventBufferHandler> logger)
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
        var received = notification.ReceivedAt;
        var payload = Convert.ToHexString(message.Data);
        var definition = decoded == null ? (NeoEventDefinition?)null : NeoEventCatalog.Resolve(decoded.Code);
        var code = decoded == null ? null : $"0x{decoded.Code:X6}";
        var activity = (decoded == null ? null : PanelActivity.Decode(decoded, received))
            ?? new PanelActivity(decoded?.Partition ?? 0, code ?? "", received, null, null, null);
        session.PublishActivity(activity with
        {
            EventBuffer = new(decoded?.Partition, code, received, definition?.Description ?? "Undecoded notification",
                definition?.Group, definition?.Index, payload)
        });
        if (decoded != null)
        {
            session.OpenClose.Add(session, decoded, received);
            if (decoded.Partition != 0 && decoded.Type is 3 or 4 &&
                definition is { Group: "User", Index: int number } &&
                number > 0 && number <= session.MaxUsers && session.UserList.Label(number) == null &&
                session.UserList.PendingLabels.TryAdd(number, 0))
                _ = FetchLabelAsync(session, number);
        }
        session.RequestAlarmCheck();
        session.EventLog.Append(new(notification.ReceivedAt, decoded, BitConverter.ToString(message.Data).Replace('-', ' ')));
        return Task.CompletedTask;
    }

    // Read one public label within the correlation window. Keep the receive path free.
    private async Task FetchLabelAsync(SessionState session, int number)
    {
        try
        {
            await Task.Yield();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Disconnected.Token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
            var ct = timeout.Token;
            if (!session.IsInitialized || session.UserList.IsReading || session.IsInProgrammingMode ||
                panels.GetSession(session.SessionId) != session || !await session.ConfigLock.WaitAsync(0, ct)) return;
            try
            {
                var response = await sender.Send(new SessionCommand
                {
                    SessionID = session.SessionId,
                    MessageData = new CommandRequestMessage
                    {
                        Request = new NotificationLabelText
                        {
                            Collection = NotificationLabelText.LabelCollection.User,
                            Start = number, End = number
                        }
                    }
                }, ct);
                if (response.Success && response.MessageData is NotificationLabelText
                    { Collection: NotificationLabelText.LabelCollection.User, Labels.Length: 1 } reply &&
                    reply.Start == number && panels.GetSession(session.SessionId) == session)
                    session.UserList.SetLabel(number, reply.Labels[0]);
                else
                    logger.LogDebug("No matching label for user {Number}", number);
            }
            finally { session.ConfigLock.Release(); }
        }
        catch (OperationCanceledException) { logger.LogDebug("User label lookup cancelled"); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not read label for user {Number}", number); }
        finally { session.UserList.PendingLabels.TryRemove(number, out _); }
    }
}
