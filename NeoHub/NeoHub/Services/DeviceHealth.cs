using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services.Models;

namespace NeoHub.Services;

internal record TroubleObservation(TroubleEntry Entry, DateTime Received, bool Live);
internal record DeviceHealthSnapshot
{
    public DateTime? Attempt { get; init; }
    public DateTime? SummaryAt { get; init; }
    public bool Reading { get; init; }
    public string? Error { get; init; }
    public TroubleCategory[] Missing { get; init; } = [];
    public TroubleObservation[] Observations { get; init; } = [];

    public bool IsUnconfirmed(TroubleObservation item) =>
        item.Entry.Condition == TroubleCondition.Active &&
        (Error != null ? item.Received < Attempt :
            Missing.Contains(item.Entry.Category) && item.Received < SummaryAt);

    public bool Incomplete => Error != null || SummaryAt == null || Missing.Length > 0;
}

internal sealed class DeviceHealth
{
    private readonly object gate = new();
    private readonly Dictionary<(TroubleCategory, int), TroubleObservation> known = new();
    private readonly HashSet<(TroubleCategory, int)> duringRead = new();
    public volatile DeviceHealthSnapshot Current = new();

    public event Action? Changed;

    private void Publish(DeviceHealthSnapshot snapshot) =>
        Current = snapshot with { Observations = known.Values.OrderByDescending(v => v.Received).ToArray() };

    public void Apply(TroubleEntry[] updates, DateTime received)
    {
        lock (gate)
        {
            foreach (var update in updates)
            {
                var key = (update.Category, update.Slot);
                if (known.TryGetValue(key, out var previous) && previous.Live && previous.Received > received) continue;
                known[key] = new(update, received, true);
                if (Current.Reading) duringRead.Add(key);
            }
            Publish(Current);
        }
        Changed?.Invoke();
    }

    // The caller holds the session configuration lock. Do not enter installer mode.
    internal async Task ReadAsync(SessionState panel, IMediator mediator, ILogger logger, CancellationToken ct)
    {
        lock (gate)
        {
            if (Current.Reading) return;
            duringRead.Clear();
            Current = Current with { Reading = true };
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, panel.Disconnected.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var active = new List<TroubleEntry>();
        var missing = new List<TroubleCategory>();
        DateTime? summaryAt = null;
        string? error = null;
        async Task<T> Query<T>(T request) where T : class, IMessageData
        {
            timeout.Token.ThrowIfCancellationRequested();
            var response = await mediator.Send(new SessionCommand {
                SessionID = panel.SessionId, MessageData = new CommandRequestMessage { Request = request }
            }, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            // The HS3128 returns 1A instead of an empty 0822 list. A failed
            // detail query still leaves its advertised category unresolved.
            if (!response.Success && request is SystemTroubleSummary &&
                response.PanelResponseCode == 0x1A)
                return (T)(object)new SystemTroubleSummary { Data = [] };
            if (!response.Success || response.MessageData is not T data)
                throw new InvalidDataException(response.ErrorMessage ?? "Unexpected panel response.");
            return data;
        }
        try
        {
            var categories = (await Query(SystemTroubleSummary.Request())).Decode();
            summaryAt = DateTime.UtcNow;
            missing.AddRange(categories);
            foreach (var category in categories.Take(32))
            {
                if (category.Device > 255 || category.Trouble > 255) continue;
                try
                {
                    var detail = await Query(new DeviceTroubleDetail {
                        Device = (byte)category.Device, Trouble = (byte)category.Trouble
                    });
                    var entries = detail.Decode(category).ToArray();
                    if (entries.Length == 0) continue;
                    active.AddRange(entries);
                    missing.Remove(category);
                }
                catch (InvalidDataException ex)
                {
                    logger.LogWarning("0x0817 device {Device} trouble {Trouble}: {Reason}",
                        category.Device, category.Trouble, ex.Message);
                }
            }
            logger.LogInformation("Device troubles: {Groups} categories, {Count} affected slots, {Missing} unresolved categories",
                categories.Length, active.Count, missing.Count);
        }
        catch (Exception ex)
        {
            error = timeout.IsCancellationRequested ? "Trouble read interrupted or timed out."
                : ex is InvalidDataException ? $"Trouble summary (0x0822): {ex.Message}"
                : "Trouble read failed. Check panel diagnostics.";
            logger.LogWarning(ex, "Device trouble read interrupted for {Session}", panel.SessionId);
        }
        finally
        {
            lock (gate)
            {
                if (summaryAt.HasValue)
                {
                    // A notification arriving during the scan takes precedence over its bitmap.
                    foreach (var key in known.Keys.ToArray())
                        if (!duringRead.Contains(key) && !missing.Contains(key.Item1) &&
                            known[key].Entry.Condition == TroubleCondition.Active)
                            known.Remove(key);
                    foreach (var entry in active)
                    {
                        var key = (entry.Category, entry.Slot);
                        if (!duringRead.Contains(key)) known[key] = new(entry, summaryAt.Value, false);
                    }
                }
                Publish(Current with { Reading = false, Attempt = DateTime.UtcNow, Error = error,
                    SummaryAt = summaryAt ?? Current.SummaryAt,
                    Missing = summaryAt.HasValue ? missing.ToArray() : Current.Missing });
                duringRead.Clear();
            }
            Changed?.Invoke();
        }
        ct.ThrowIfCancellationRequested();
    }
}

internal sealed class DeviceTroubleHandler(IPanelStateService panels, ILogger<DeviceTroubleHandler> logger)
    : INotificationHandler<SessionNotification<DeviceTroubleChanges>>
{
    public Task Handle(SessionNotification<DeviceTroubleChanges> n, CancellationToken ct)
    {
        try { panels.GetSession(n.SessionId)?.Health.Apply(n.MessageData.Decode(), n.ReceivedAt); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            logger.LogWarning("Ignored malformed 0x0823 notification: {Reason}", ex.Message);
        }
        return Task.CompletedTask;
    }
}
