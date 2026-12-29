using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services.Models;

namespace NeoHub.Services;

public sealed class AlarmHints(IPanelStateService panels) :
    INotificationHandler<SessionNotification<AlarmMemoryChanged>>,
    INotificationHandler<SessionNotification<AlarmBellChanged>>,
    INotificationHandler<SessionNotification<EntryDelayChanged>>,
    INotificationHandler<SessionNotification<ModulePartitionStatus>>
{
    private Task Refresh(string id)
    {
        panels.GetSession(id)?.RequestAlarmCheck();
        return Task.CompletedTask;
    }
    public Task Handle(SessionNotification<AlarmMemoryChanged> n, CancellationToken ct) => Refresh(n.SessionId);
    public Task Handle(SessionNotification<AlarmBellChanged> n, CancellationToken ct) => Refresh(n.SessionId);
    public Task Handle(SessionNotification<EntryDelayChanged> n, CancellationToken ct)
    {
        var panel = panels.GetSession(n.SessionId);
        if (panel != null && panel.Partitions.Values.Any(p => p.Status != PartitionStatus.Pending))
            panel.RequestAlarmCheck();
        return Task.CompletedTask;
    }
    public Task Handle(SessionNotification<ModulePartitionStatus> n, CancellationToken ct)
    {
        if (panels.GetSession(n.SessionId) is { IsInitialized: true } panel)
            AlarmStatusMonitor.Apply(panels, panel, n.MessageData);
        return Task.CompletedTask;
    }
}

internal sealed class AlarmStatusMonitor(IPanelStateService panels, IMediator mediator,
    ILogger<AlarmStatusMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(300));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await Task.WhenAll(panels.GetAllSessions().Values.Select(s => Check(s, stoppingToken)));
    }

    private async Task Check(SessionState panel, CancellationToken stop)
    {
        if (!panel.IsInitialized || panel.IsInProgrammingMode || panel.ConnectionPhase != ConnectionPhase.Connected ||
            panel.ConfigLock.CurrentCount == 0) return;
        try
        {
            var revision = Volatile.Read(ref panel.AlarmRevision);
            var requested = revision != panel.CheckedAlarmRevision;
            if (!requested && DateTime.UtcNow < panel.NextAlarmCheck) return;
            var partitions = panel.Partitions.Values.Where(p => requested || p.IsArmed ||
                p.Status is PartitionStatus.Pending or PartitionStatus.Triggered).ToArray();
            panel.NextAlarmCheck = DateTime.UtcNow.AddSeconds(1);
            if (partitions.Length == 0 && !panel.RefreshAlarmZones) return;
            panel.CheckedAlarmRevision = revision;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop, panel.Disconnected.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var ct = timeout.Token;
            async Task<IMessageData?> Read(IMessageData query)
            {
                if (panel.ConfigLock.CurrentCount == 0 || panel.IsInProgrammingMode) return null;
                var reply = await mediator.Send(new SessionCommand { SessionID = panel.SessionId,
                    MessageData = new CommandRequestMessage { Request = query } }, ct);
                ct.ThrowIfCancellationRequested();
                return reply.Success && panels.GetSession(panel.SessionId) == panel ? reply.MessageData : null;
            }
            foreach (var p in partitions)
            {
                var stamp = p.LastUpdated;
                if (await Read(new ModulePartitionStatus { Partition = p.PartitionNumber }) is ModulePartitionStatus status
                    && status.Partition == p.PartitionNumber && stamp == p.LastUpdated)
                    Apply(panels, panel, status);
            }
            if (panel.RefreshAlarmZones && panel.MaxZones > 0)
            {
                foreach (var query in ModuleZoneStatus.StatusRequests(panel.MaxZones))
                {
                    if (await Read(query) is not ModuleZoneStatus report ||
                        report.ZoneStart != query.ZoneStart || report.ZoneCount != query.ZoneCount) return;
                    foreach (var (number, flags) in report.DecodeZones(panel.MaxZones))
                    {
                        var zone = panels.GetZone(panel.SessionId, number);
                        if (zone == null)
                        {
                            if (!panel.Inventory.Deferred || !flags.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Alarm)) continue;
                            zone = new ZoneState { ZoneNumber = number };
                        }
                        bool alarm = flags.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Alarm);
                        bool memory = flags.HasFlag(ModuleZoneStatus.ZoneStatusEnum.AlarmMemory);
                        if (zone.InAlarm == alarm && zone.AlarmMemory == memory) continue;
                        zone.InAlarm = alarm;
                        zone.AlarmMemory = memory;
                        panels.UpdateZone(panel.SessionId, zone);
                    }
                }
                panel.RefreshAlarmZones = false;
            }
            panel.NextAlarmCheck = DateTime.UtcNow.AddSeconds(partitions.Any(p =>
                p.Status is PartitionStatus.Pending or PartitionStatus.Triggered) ? 2 : 10);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested || panel.Disconnected.IsCancellationRequested) { }
        catch (Exception ex)
        {
            panel.NextAlarmCheck = DateTime.UtcNow.AddSeconds(10);
            logger.LogWarning("Alarm refresh failed for {Session}: {Reason}", panel.SessionId, ex.Message);
        }
    }

    internal static void Apply(IPanelStateService panels, SessionState panel, ModulePartitionStatus report)
    {
        if (report.Partition is < 1 or > 255 || report.PartitionStatus.Length < 2 ||
            panels.GetSession(panel.SessionId) != panel ||
            panels.GetPartition(panel.SessionId, (byte)report.Partition) is not { } partition) return;
        var status = AlarmStatus.Decode(report);
        bool memory = report.Status2.HasFlag(ModulePartitionStatus.PartitionStatus2.AlarmsInMemory);
        if (status == partition.Status && memory == partition.AlarmMemory) return;
        if (memory != partition.AlarmMemory || status == PartitionStatus.Triggered || partition.Status == PartitionStatus.Triggered)
            panel.RefreshAlarmZones = true;
        partition.AlarmMemory = memory;
        partition.Status = status;
        if (status == PartitionStatus.Triggered) partition.ExitDelayActive = false;
        partition.LastUpdated = DateTime.UtcNow;
        panels.UpdatePartition(panel.SessionId, partition);
    }
}
