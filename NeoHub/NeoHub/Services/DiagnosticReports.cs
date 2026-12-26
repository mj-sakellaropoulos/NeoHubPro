using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;

namespace NeoHub.Services;

internal sealed record DiagnosticRow(DateTime Time, string Direction, ushort Code, string Text, byte[] Payload)
{
    public string Hex => Payload.Length == 0 ? "Empty" : BitConverter.ToString(Payload).Replace('-', ' ');
}

internal sealed class DiagnosticReports
{
    private readonly object gate = new();
    public volatile DiagnosticRow[] Rows = [];

    public void Add(string direction, DiagnosticReport message, string text)
    {
        lock (gate)
        {
            Rows = [new(DateTime.UtcNow, direction, message.Code(), text, message.Data), .. Rows.Take(29)];
        }
    }

    public void Receive(DiagnosticReport report, ILogger logger)
    {
        string description;
        try
        {
            switch (report)
            {
                case BusStatusReport bus:
                    var b = bus.Decode();
                    description = $"Bus {b.Bus} · State 0x{b.State:X2}";
                    break;
                case SignalStrengthReport signal:
                    var s = signal.Decode();
                    description = $"Type {s.Type} · Status {s.Status} · Format {s.Format} · Strength {s.Strength} (0x{s.Strength:X})";
                    break;
                case DiagnosticStatusReport diagnostic:
                    var d = diagnostic.Decode();
                    description = $"Device {d.Device} · Measurement {d.Measurement} · Factor {d.Factor} · {d.Pairs.Length} pairs";
                    if (d.Pairs.Length > 0)
                        description += " · " + string.Join(", ", d.Pairs.Select(p => $"({p.First}, {p.Second})"));
                    break;
                default: return;
            }
        }
        catch (InvalidDataException ex) { description = $"Unrecognized layout. {ex.Message}"; }
        Add("RX", report, description);
        logger.LogDebug("Diagnostic RX 0x{Code:X4} {Bytes} bytes {Payload}", report.Code(),
            report.Data.Length, Convert.ToHexString(report.Data));
    }
}

internal sealed class DiagnosticReportHandler(IPanelStateService panels, ILogger<DiagnosticReportHandler> logger) :
    INotificationHandler<SessionNotification<DiagnosticStatusReport>>,
    INotificationHandler<SessionNotification<SignalStrengthReport>>,
    INotificationHandler<SessionNotification<BusStatusReport>>
{
    public Task Handle(SessionNotification<DiagnosticStatusReport> n, CancellationToken ct) => Receive(n);
    public Task Handle(SessionNotification<SignalStrengthReport> n, CancellationToken ct) => Receive(n);
    public Task Handle(SessionNotification<BusStatusReport> n, CancellationToken ct) => Receive(n);

    private Task Receive<T>(SessionNotification<T> n) where T : DiagnosticReport
    {
        panels.GetSession(n.SessionId)?.Reports.Receive(n.MessageData, logger);
        return Task.CompletedTask;
    }
}
