using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;

namespace NeoHub.Services.Handlers;

public sealed class KeypadHandler(IPanelStateService panels, ILogger<KeypadHandler> logger) :
    INotificationHandler<SessionNotification<PartitionBuzzerNotification>>,
    INotificationHandler<SessionNotification<KeypadLcd>>,
    INotificationHandler<SessionNotification<KeypadCursor>>,
    INotificationHandler<SessionNotification<KeypadLed>>
{
    public Task Handle(SessionNotification<KeypadLcd> n, CancellationToken ct) => Receive(n);
    public Task Handle(SessionNotification<KeypadCursor> n, CancellationToken ct) => Receive(n);
    public Task Handle(SessionNotification<KeypadLed> n, CancellationToken ct) => Receive(n);

    public Task Handle(SessionNotification<PartitionBuzzerNotification> n, CancellationToken ct)
    {
        var message = n.MessageData;
        logger.LogDebug("0x0246 P{Partition} buzzer {Type}, duration {Duration}",
            message.Partition, message.BuzzerType, message.Duration);
        panels.GetSession(n.SessionId)?.Keypad.NotifyBuzzer(message);
        return Task.CompletedTask;
    }

    private Task Receive<T>(SessionNotification<T> n) where T : KeypadUpdate
    {
        var display = panels.GetSession(n.SessionId)?.Keypad;
        if (display == null) return Task.CompletedTask;
        display.Receive(n.MessageData, n.ReceivedAt);
        if (!logger.IsEnabled(LogLevel.Debug)) return Task.CompletedTask;
        var update = n.MessageData;
        var frame = display.Snapshot;
        var target = frame.Selected && frame.Partition == update.Partition && frame.Number == update.Keypad;
        var data = update.Data;
        if (update is KeypadLed)
        {
            if (data is [var led, var cadence])
                logger.LogDebug("0x0F04 P{Partition} K{Keypad} LED={Led} cadence={Cadence} target={Target} stored={Stored}",
                    update.Partition, update.Keypad, led, cadence, target,
                    led is >= 1 and <= 11 ? frame.Indicators[led-1] : null);
            else logger.LogWarning("0x0F04 unexpected LED payload length {Length}", data.Length);
        }
        if (update is KeypadLcd && data.Length >= 5 && data[0] <= 4 && data.Length >= data[0]+5)
        {
            var i = 1 + data[0];
            var layout = InspectLcd(data.AsSpan(i + 4), data[i+3]);
            logger.LogDebug("0x0F02 P{Partition} K{Keypad} target={Target} row={Row} col={Col} format={Format} bytes={Actual}/{Declared} wireNonBlank={Count} first={First} last={Last} NULs={Nuls} renderedNonBlank={Rendered} rejectedTotal={Rejected}",
                update.Partition, update.Keypad, target, data[i], data[i+1], data[i+3],
                data.Length-i-4, data[i+2], layout.Count, layout.First, layout.Last, layout.Nuls,
                frame.Text.Count(c => !char.IsWhiteSpace(c)), frame.Rejected);
        }
        return Task.CompletedTask;
    }

    // Inspect fixed-width wire units independently of the display decoder.
    // No LCD text, code digits, or keypresses are recorded.
    internal static (int Count, int First, int Last, int Nuls) InspectLcd(ReadOnlySpan<byte> data, byte format)
    {
        int width = format == 3 ? 2 : 1;
        int count = 0, first = -1, last = -1, nuls = 0;
        for (int i = 0; i + width <= data.Length; i += width)
        {
            int unit = width == 2 ? (data[i] << 8) | data[i+1] : data[i];
            if (unit == 0) nuls++;
            if (unit <= 32) continue;
            if (count++ == 0) first = i / width;
            last = i / width;
        }
        return (count, first, last, nuls);
    }
}
