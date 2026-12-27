using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services.Models;
using NeoHub.Services.PanelConfiguration;

namespace NeoHub.Services;

public interface IPanelOutputService
{
    Task<PanelCommandResult> SetPgmAsync(SessionState panel, int partition, int output, int[] slots, bool on);
    Task<PanelCommandResult> UpdateZoneAsync(SessionState panel, int slot, int zone, int mask, int values);
    Task<PanelCommandResult> SendKeypadAsync(SessionState panel, CommandMessageBase message);
}

internal sealed partial class PanelControlsService(IPanelStateService panels, IMediator mediator,
    IPanelConfigurationService config, IPanelAccessCodeService codes, ILogger<PanelControlsService> logger,
    Microsoft.Extensions.Options.IOptionsMonitor<Settings.PanelConnectionsSettings>? connectionOptions = null) : IPanelOutputService
{
    private bool Connected(SessionState panel) => panels.GetSession(panel.SessionId) == panel &&
        panel is { IsInitialized: true, ConnectionPhase: ConnectionPhase.Connected };

    private async Task<string> Run(SessionState panel, Func<CancellationToken,Task<string>> action, int seconds = 20)
    {
        if (!Connected(panel)) return "Panel disconnected. Select the active session.";
        if (!panel.ConfigLock.Wait(0)) return "Panel busy. Wait for the current operation.";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            if (panel.IsInProgrammingMode) return "Exit programming mode first.";
            return await action(timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Panel control interrupted: {Reason}", ex.GetType().Name);
            return "Operation unconfirmed. Check panel state before retrying.";
        }
        finally { panel.ConfigLock.Release(); }
    }

    public async Task<string> Send(SessionState panel, CommandMessageBase message)
    {
        var result = await SendKeypadAsync(panel, message);
        if (!result.Success) return result.ErrorMessage ?? "Command rejected.";
        return message is KeypadBanner ? "Banner acknowledged. Physical display unverified."
            : "Panel accepted the command. Check the target keypad.";
    }

    public Task<string> SendDualBanner(SessionState panel, int partition, int keypad, string text)
    {
        var emulator = KeypadBanner.ForEmulator(partition, text);
        var physical = KeypadBanner.FromLines(partition, keypad, BannerRoute.Both, text, "");
        return Run(panel, async ct =>
        {
            var first = await mediator.Send(new SessionCommand { SessionID = panel.SessionId, MessageData = emulator }, ct);
            if (!first.Success) return first.ErrorMessage ?? "Partition banner rejected.";
            // Allow the panel to publish its emulator LCD before targeting the physical keypad.
            await Task.Delay(900, ct);
            if (!Connected(panel)) return "Partition banner accepted. Panel disconnected before keypad update.";
            var second = await mediator.Send(new SessionCommand { SessionID = panel.SessionId, MessageData = physical }, ct);
            return second.Success ? "Both banner commands acknowledged." :
                $"Partition banner accepted. Physical keypad update failed. {second.ErrorMessage}";
        });
    }

    public async Task<PanelCommandResult> SendKeypadAsync(SessionState panel, CommandMessageBase message)
    {
        var accepted = false;
        var error = await Run(panel, async ct =>
        {
            if (message is not (KeypadBanner or KeypadBuzzer)) throw new ArgumentException(nameof(message));
            var result = await mediator.Send(new SessionCommand { SessionID = panel.SessionId, MessageData = message }, ct);
            accepted = result.Success;
            return result.ErrorMessage ?? "Command rejected.";
        });
        return accepted ? PanelCommandResult.Ok() : PanelCommandResult.Error(error);
    }

    public Task<string> Refresh(SessionState panel) => Run(panel, ct => ReadStatus(panel,ct));

    private async Task<string> ReadStatus(SessionState panel, CancellationToken ct)
    {
        foreach (var request in ModuleZoneStatus.StatusRequests(panel.MaxZones))
        {
            var result = await mediator.Send(new SessionCommand {
                SessionID = panel.SessionId, MessageData = new CommandRequestMessage { Request = request }
            }, ct);
            if (!result.Success || result.MessageData is not ModuleZoneStatus response ||
                response.ZoneStart != request.ZoneStart || response.ZoneCount != request.ZoneCount || !Connected(panel))
                return "Status refresh incomplete.";
            foreach (var (number, status) in response.DecodeZones(panel.MaxZones))
            {
                var zone = panels.GetZone(panel.SessionId,number);
                if (zone == null) continue;
                zone.IsOpen = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Open);
                zone.IsFaulted = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Fault);
                zone.IsTampered = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Tamper);
                zone.InAlarm = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.Alarm);
                zone.AlarmMemory = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.AlarmMemory);
                zone.IsLowBattery = status.HasFlag(ModuleZoneStatus.ZoneStatusEnum.LowBattery);
                zone.LastUpdated = DateTime.UtcNow;
                panels.UpdateZone(panel.SessionId,zone);
            }
        }
        return "Zone status refreshed.";
    }

    public async Task<string> WriteZone(SessionState panel, int slot, int? mapping, VirtualZoneFlags flags) =>
        (await WriteZoneCore(panel, slot, mapping ?? 0, 63, (int)flags)).Message;

    public async Task<PanelCommandResult> UpdateZoneAsync(SessionState panel, int slot, int zone, int mask, int values)
    {
        var result = await WriteZoneCore(panel, slot, zone, mask, values);
        return result.Accepted ? PanelCommandResult.Ok() : PanelCommandResult.Error(result.Message);
    }

    private async Task<(bool Accepted, string Message)> WriteZoneCore(
        SessionState panel, int slot, int zone, int mask, int values)
    {
        bool accepted = false;
        var message = await Run(panel, async ct =>
        {
            if (slot is < 1 or > 32 || zone is < 1 or > 255 || zone != panel.VirtualZones.Mapping(slot))
                return "Assignment changed or unassigned. Check the slot before sending.";
            if (mask is < 1 or > 63 || (values & ~mask) != 0)
                return "Invalid virtual zone flags.";
            // 0x0915 replaces all flags. Merge only after acquiring the shared panel lock.
            var current = panels.GetZone(panel.SessionId, (byte)zone);
            var sent = panel.VirtualZones.LastSent(slot);
            if ((mask & 15) != 15 && VirtualZoneState.Reported(current) == null && sent == null)
                return "Refresh virtual zone status in NeoHub before a partial write.";
            var flags = (VirtualZoneFlags)(((int)VirtualZoneState.Values(current, sent) & ~mask) | values);
            var result = await mediator.Send(new SessionCommand {
                SessionID = panel.SessionId, MessageData = VirtualZoneWrite.Create(slot, flags)
            }, ct);
            if (!result.Success) return result.ErrorMessage ?? "Zone write rejected.";
            accepted = true;
            panel.RequestAlarmCheck();
            panel.VirtualZones.Record(slot, zone, flags);
            return $"Panel accepted virtual zone {slot} · {flags}. " + await ReadStatus(panel,ct);
        });
        return (accepted, message);
    }

    internal static int DecodeMapping(SectionReadResponse reply, int slot, int max)
    {
        var zone = reply.SectionData switch
        {
            [var value] => (int)value,
            [var high, var low] => (high << 8) | low,
            _ => -1
        };
        if (reply.Module != null || reply.Index != 0 || reply.Count != 1 || !reply.SectionAddress.SequenceEqual(new ushort[] {560, (ushort)slot}) ||
            zone < 0 || zone > max)
            throw new InvalidDataException("Unexpected [560] layout. No assignment can be verified.");
        return zone;
    }

    internal static byte[] EncodeMapping(int zone, int width) => width switch
    {
        1 when zone is >= 0 and <= byte.MaxValue => [(byte)zone],
        2 when zone is >= 0 and <= ushort.MaxValue => [(byte)(zone >> 8), (byte)(zone & 0xff)],
        _ => throw new InvalidDataException("Invalid [560] assignment width or zone.")
    };

    public async Task<(string Message, int? VerifiedZone)> Configure(SessionState panel, int slot, int? expected, int? target, string suppliedCode, bool all = false)
    {
        int? verified = null;
        var message = await Run(panel, ConfigureLocked, all ? 90 : 20);
        return (message, verified);

        async Task<string> ConfigureLocked(CancellationToken ct)
        {
            if (slot is < 1 or > 32 || target < 0 || target > panel.MaxZones || target > 255)
                return "Invalid slot or panel zone.";
            if (target.HasValue && !expected.HasValue) return "Read this assignment first.";
            var id = panel.SessionId;
            var code = suppliedCode;
            if (string.IsNullOrEmpty(code)) code = codes.GetConnectionCode(id, PanelAccessCodeKind.Installer);
            if (!codes.IsValidFormat(code)) return "Provide an installer code or configure one in Connections.";
            ushort[] address = [560, (ushort)slot];
            async Task<(int Zone, int Width)> Read(int index)
            {
                if (!Connected(panel)) throw new InvalidOperationException();
                var response = await mediator.Send(new SessionCommand {
                    SessionID = id, MessageData = new SectionRead { SectionAddress = [560, (ushort)index] }
                }, ct);
                if (!response.Success || response.MessageData is not SectionReadResponse reply)
                    throw new InvalidDataException("Panel did not return [560]. Check this slot using installer programming.");
                int zone = DecodeMapping(reply, index, panel.MaxZones);
                panel.VirtualZones.Assign(index, zone);
                return (zone, reply.SectionData.Length);
            }

            var result = await config.ExecuteInConfigModeAsync(id, code!, target.HasValue, async () =>
            {
                try
                {
                    if (all)
                    {
                        for (int i = 1; i <= 32; i++) await Read(i);
                        return new(true);
                    }
                    var (current, width) = await Read(slot);
                    if (!target.HasValue || current == target) return new SectionResult(true);
                    if (expected != current || !Connected(panel)) return new(false, "Mapping changed. Read it again.");
                    var write = await config.CreateWriteDelegate(id)(new SectionWrite {
                        SectionAddress = address, SectionData = EncodeMapping(target.Value, width)
                    }, ct);
                    if (!write.Success) return write;
                    if ((await Read(slot)).Zone != target) return new(false, "Readback differs from the requested zone.");
                    return new(true);
                }
                catch (InvalidDataException ex) { return new(false, ex.Message); }
            }, ct);
            if (all && result.Success) return "Read all 32 assignments.";
            if (result.Success) verified = panel.VirtualZones.Mapping(slot);
            return result.Success ? $"Verified [560][{slot:000}] = {panel.VirtualZones.Mapping(slot):000}."
                : result.ErrorMessage ?? "Could not verify assignment.";
        }
    }
}
