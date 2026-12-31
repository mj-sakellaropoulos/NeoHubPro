using System.Buffers.Binary;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Options;
using NeoHub.Services.Models;
using NeoHub.Services.PanelConfiguration;
using NeoHub.Services.Settings;

namespace NeoHub.Services;

internal sealed record PowerGIdentification(string EnrollmentId, string LabelCode, string? Model)
{
    // Observed combinations only. The high word alone is not a verified model field.
    private static readonly Dictionary<(ushort Prefix, ushort HighWord), string> Models = new()
    {
        [(101, 0x0614)] = "PG9945"
    };

    public static PowerGIdentification? Decode(ReadOnlySpan<byte> record)
    {
        if (record.Length != 8) return null;
        var prefix = BinaryPrimitives.ReadUInt16LittleEndian(record);
        var code = BinaryPrimitives.ReadUInt32LittleEndian(record[2..]);
        if (prefix is 0 or > 999 || code is 0 or uint.MaxValue) return null;
        // Matches the eight observed enrollments. Retain all bits for comparison.
        var suffix = code & 0x1FFF;
        return new(FormattableString.Invariant($"{prefix:D3}-{suffix:D4}"), code.ToString("X8"),
            Models.GetValueOrDefault((prefix, (ushort)(code >> 16))));
    }
}

internal record EnrolledDevice(int Section, int Address, string Type, int Slot, string Record)
{
    public PowerGIdentification? PowerG => Section == 804 && Record.Length == 16
        ? PowerGIdentification.Decode(Convert.FromHexString(Record)) : null;
    public EnrolledDevice? IntegratedHost { get; init; }
    public bool IsPowerGHost => IntegratedHost != null || (Section == 903 && Address == 461);
    public string Bus => Section == 804 ? "PowerG" : "Corbus";
    // Keep the address out of identity so moving a device preserves its history.
    public string Id => $"{Bus}-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Convert.FromHexString(Record)))[..24]}";
    public int? ZoneNumber => Section == 804 && Address is >= 1 and <= 248 ? Address : null;
    public string? ZoneLabel(SessionState? panel) =>
        ZoneNumber is int zone && panel != null && panel.Zones.TryGetValue((byte)zone, out var value)
            ? value.DisplayName : null;

    public static EnrolledDevice? Decode(int section, int address, string type, int slot, ReadOnlySpan<byte> bytes)
    {
        int size = section switch { 804 => 8, 903 => 4, _ => throw new InvalidDataException("Unknown enrollment section.") };
        if (bytes.Length != size) throw new InvalidDataException("Invalid enrollment width.");
        if (bytes.IndexOfAnyExcept((byte)0) < 0 || bytes.IndexOfAnyExcept(byte.MaxValue) < 0) return null;
        return new(section, address, type, slot, Convert.ToHexString(bytes));
    }
}
internal record InventorySnapshot
{
    public DateTime? Attempt { get; init; }
    public DateTime? Completed { get; init; }
    public EnrolledDevice[] Devices { get; init; } = [];
    public string[] Issues { get; init; } = [];
    public bool Reading { get; init; }
    public bool Deferred { get; init; }
    public string[] Conflicts { get; init; } = [];
    public bool Complete => Completed.HasValue && Issues.Length == 0 && !Reading;
    public bool Ambiguous(EnrolledDevice device) => Devices.Count(d => d.Id == device.Id) > 1;
}

internal static class DeviceInventory
{
    // HS3128 enrollment ranges. The third word is the
    // enrollment index, not the interactive [903] confirmation menu.
    private record Group(int Section, int First, int Count, string Type);
    private static readonly Group[] Groups =
    [
        new(903, 1, 16, "Keypad"), new(903, 101, 15, "Zone expander"),
        new(903, 201, 16, "Output module"), new(903, 301, 15, "8 I/O expander"),
        new(903, 461, 1, "HSM2HOST"), new(903, 481, 1, "Module"),
        new(903, 501, 4, "Power supply"), new(903, 521, 4, "High-current output"),
        new(903, 551, 4, "3 A power supply"), new(903, 601, 8, "Corbus repeater"),
        new(804, 1, 248, "Wireless zone"), new(804, 521, 8, "Repeater"),
        new(804, 551, 16, "Siren"), new(804, 601, 32, "Wireless key"),
        new(804, 701, 16, "Wireless keypad")
    ];

    // Installer reads must wait for a positive disarmed status. The capability
    // count includes unused partitions, which can return Invalid Partition.
    internal static async Task<bool> CanScanAsync(SessionState panel, IMediator mediator, CancellationToken ct)
    {
        if (panel.IsInProgrammingMode || panel.MaxPartitions is <= 0 or > 31) return false;
        var confirmed = false;
        for (int number = 1; number <= panel.MaxPartitions; number++)
        {
            // The request selects partitions by bit. A value of 3 can return
            // partition 1 again, so never use the ordinal as a multi-bit mask.
            var selector = 1 << (number - 1);
            var reply = await mediator.Send(new SessionCommand
            {
                SessionID = panel.SessionId,
                IsPartitionDiscovery = true,
                MessageData = new CommandRequestMessage { Request = new ModulePartitionStatus { Partition = selector } }
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (!reply.Success && reply.PanelResponseCode == 0x14) continue;
            if (!reply.Success || reply.MessageData is not ModulePartitionStatus status ||
                (status.Partition != number && status.Partition != selector) || status.PartitionStatus.Length < 2 ||
                AlarmStatus.Decode(status) != PartitionStatus.Disarmed ||
                (status.Status1 & (ModulePartitionStatus.PartitionStatus1.EntryDelayInProgress |
                    ModulePartitionStatus.PartitionStatus1.ExitDelayInProgress |
                    ModulePartitionStatus.PartitionStatus1.QuickExitInProgress |
                    ModulePartitionStatus.PartitionStatus1.WalkTestMode)) != 0 ||
                status.Status2.HasFlag(ModulePartitionStatus.PartitionStatus2.InProgrammingMode)) return false;
            confirmed = true;
        }
        return confirmed && !panel.IsInProgrammingMode &&
            !panel.Partitions.Values.Any(p => p.ExitDelayActive || p.IsArmed ||
                p.Status is PartitionStatus.Pending or PartitionStatus.Triggered);
    }

    internal static async Task ReadAsync(SessionState panel, SendSectionRead send, ILogger log, CancellationToken ct)
    {
        var previous = panel.Inventory with { Deferred = false };
        panel.Inventory = previous with { Reading = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var rows = new List<EnrolledDevice>();
        var issues = new List<string>();
        try
        {
            foreach (var group in Groups)
            {
                var total = group.Section == 804 && group.First == 1 ? Math.Min(group.Count, panel.MaxZones) : group.Count;
                int width = group.Section == 804 ? 8 : 4;
                for (int offset = 0; offset < total;)
                {
                    var count = (byte)Math.Min(29, total - offset);
                    ushort[] address = [(ushort)group.Section, 0, (ushort)(group.First + offset)];
                    deadline.Token.ThrowIfCancellationRequested();
                    var response = await send(new SectionRead { SectionAddress = address, Count = count }, deadline.Token);
                    deadline.Token.ThrowIfCancellationRequested();
                    if (response is not { Module: null, Index: 0 } || !response.SectionAddress.SequenceEqual(address)
                        || response.Count != count || response.SectionData.Length != width * count)
                    {
                        var detail = response == null ? "no response or rejected"
                            : $"received [{string.Join("][", response.SectionAddress)}], count {response.Count}, {response.SectionData.Length} bytes";
                        var issue = $"[{group.Section}][000][{address[2]:000}] × {count} — {detail}";
                        issues.Add(issue);
                        log.LogWarning("Device inventory: {Issue}", issue);
                        break;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        var raw = response.SectionData[(i * width)..((i + 1) * width)];
                        if (EnrolledDevice.Decode(group.Section, address[2] + i, group.Type, offset + i + 1, raw) is { } device)
                            rows.Add(device);
                    }
                    offset += count;
                }
            }
            var recordCount = rows.Count;
            CombineHost(rows);
            var conflicts = new List<string>();
            foreach (var duplicate in rows.GroupBy(d => d.Id).Where(g => g.Count() > 1))
            {
                var locations = string.Join(", ", duplicate.Select(d => $"{d.Address} ({d.Type} slot {d.Slot})"));
                var detail = $"Matching {duplicate.First().Bus} records at {locations}. Identity unresolved. Only these records are excluded from Home Assistant.";
                conflicts.Add(detail);
                log.LogWarning("{Conflict}", detail);
            }
            panel.Inventory = new() { Attempt = DateTime.UtcNow, Completed = DateTime.UtcNow,
                Devices = rows.ToArray(), Issues = issues.ToArray(), Conflicts = conflicts.ToArray() };
            log.LogInformation("Device inventory returned {Records} records, {Count} devices, {Errors} incomplete groups",
                recordCount, rows.Count, issues.Count);
        }
        catch (Exception ex)
        {
            panel.Inventory = previous with { Attempt = DateTime.UtcNow, Issues = ["Inventory interrupted. Previous results retained."] };
            ct.ThrowIfCancellationRequested();
            log.LogWarning(ex, "Device inventory interrupted");
        }
    }

    // The RF keypad reports its own enrollment again in the HSM2HOST serial field.
    // A third match or a different pair of roles is still an identity conflict.
    internal static void CombineHost(List<EnrolledDevice> rows)
    {
        var host = rows.FirstOrDefault(d => d.Section == 903 && d.Address == 461);
        if (host == null) return;
        var matches = rows.Where(d => d.Id == host.Id).ToArray();
        if (matches.Length != 2) return;
        var keypad = matches.FirstOrDefault(d => d.Section == 903 && d.Type == "Keypad");
        if (keypad == null) return;
        rows[rows.IndexOf(keypad)] = keypad with { IntegratedHost = host };
        rows.Remove(host);
    }
}

internal sealed class DevicePoller(IPanelStateService panels, IPanelConfigurationService config,
    IOptionsMonitor<PanelConnectionsSettings> settings, IMediator mediator, ILogger<DevicePoller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stop))
            await Task.WhenAll(panels.GetAllSessions().Values.Select(panel => Poll(panel, stop)));
    }

    private async Task Poll(SessionState panel, CancellationToken stop)
    {
        var inventoryStarted = false;
        try
        {
            var id = panel.SessionId;
            var options = settings.CurrentValue.FindBySessionId(id);
            if (options == null) return;
            var now = DateTime.UtcNow;
            var schedule = (options.DeviceInventoryMinutes, options.DeviceHealthMinutes);
            if (panel.DeviceSchedule != schedule)
            {
                panel.DeviceSchedule = schedule;
                log.LogInformation("Device schedule for {Session}: periodic inventory {Inventory}, health {Health}",
                    id, PollInterval.Format(schedule.DeviceInventoryMinutes), PollInterval.Format(schedule.DeviceHealthMinutes));
            }
            bool Due(int minutes, DateTime? attempt) => minutes > 0 &&
                (!attempt.HasValue || now - attempt.Value >= TimeSpan.FromMinutes(minutes));
            bool inventoryDue = !string.IsNullOrWhiteSpace(options.InstallerCode) &&
                (panel.Inventory.Deferred || Due(schedule.DeviceInventoryMinutes, panel.Inventory.Attempt));
            bool healthDue = Due(schedule.DeviceHealthMinutes, panel.Health.Current.Attempt);
            bool Idle() => panel.IsInitialized && panel.ConnectionPhase == ConnectionPhase.Connected
                && !panel.IsInProgrammingMode && !panel.Inventory.Reading
                && panel.Partitions.Values.Any(p => p.Status == PartitionStatus.Disarmed)
                && !panel.Partitions.Values.Any(p => p.ExitDelayActive ||
                    p.Status is not (PartitionStatus.Disarmed or PartitionStatus.Unknown));
            if ((!inventoryDue && !healthDue) || !Idle() || !panel.ConfigLock.Wait(0)) return;
            try
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop, panel.Disconnected.Token);
                lifetime.CancelAfter(TimeSpan.FromSeconds(35));
                if (panels.GetSession(id) != panel || panel.IsInProgrammingMode) return;
                if (healthDue)
                {
                    log.LogInformation("Scheduled health refresh for {Session}", id);
                    await panel.Health.ReadAsync(panel, mediator, log, lifetime.Token);
                }
                if (!inventoryDue || panels.GetSession(id) != panel || !Idle()) return;
                if (!await DeviceInventory.CanScanAsync(panel, mediator, lifetime.Token) ||
                    !Idle() || panels.GetSession(id) != panel) return;
                inventoryStarted = true;
                log.LogInformation("{Reason} inventory refresh for {Session}",
                    panel.Inventory.Deferred ? "Deferred startup" : "Scheduled", id);
                var deferredStartup = panel.Inventory.Deferred && panel.Configuration == null;
                if (deferredStartup) lifetime.CancelAfter(TimeSpan.FromMinutes(3));
                var result = await config.ExecuteInConfigModeAsync(id, options.InstallerCode!, false, async () =>
                {
                    async Task<SectionReadResponse?> Send(SectionRead request, CancellationToken token)
                    {
                        var reply = await mediator.Send(new SessionCommand { SessionID = id, MessageData = request }, token);
                        return reply.Success ? reply.MessageData as SectionReadResponse : null;
                    }
                    if (deferredStartup)
                        await config.ReadSectionsAsync(id, Send, lifetime.Token, allowCache: true);
                    else
                        await DeviceInventory.ReadAsync(panel, Send, log, lifetime.Token);
                    return new SectionResult(true);
                }, lifetime.Token);
                if (!result.Success) Failed();
            }
            finally { panel.ConfigLock.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested || panel.Disconnected.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (inventoryStarted) Failed();
            log.LogWarning(ex, "Device poll failed for {Session}", panel.SessionId);
        }

        void Failed() => panel.Inventory = panel.Inventory with { Deferred = false, Attempt = DateTime.UtcNow,
            Issues = ["Could not refresh inventory. Check installer access and panel diagnostics."] };
    }
}
