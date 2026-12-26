using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;
using NeoHub.Services.Settings;
using NeoHub.Services.PanelConfiguration;

namespace NeoHub.Services;

internal sealed partial class PanelControlsService
{
    public async Task<PanelCommandResult> SetPgmAsync(SessionState panel, int partition, int output, int[] slots, bool on)
    {
        bool success = false;
        var error = await Run(panel, async ct =>
        {
            var channel = panel.Pgms.Channels(panel.MaxPartitions)
                .SingleOrDefault(c => c.PartitionNumber == partition && c.Output == output);
            if (channel == null || slots == null || !channel.Slots.SequenceEqual(slots))
                return "PGM assignment changed. Refresh before sending.";
            var code = connectionOptions?.CurrentValue.FindBySessionId(panel.SessionId)?.DefaultAccessCode ?? "";
            if (code.Length > 0 && !codes.IsValidFormat(code)) return "Check the default access code in Connections.";
            var result = await mediator.Send(new SessionCommand
            {
                SessionID = panel.SessionId,
                MessageData = new CommandOutput { Partition = partition, Output = output,
                    Activation = on ? (byte)1 : (byte)2, AccessCode = code }
            }, ct);
            success = result.Success;
            return result.ErrorMessage ?? "Output command rejected.";
        });
        return success ? PanelCommandResult.Ok() : PanelCommandResult.Error(error);
    }

    public Task<string> ConfigurePgm(SessionState panel, string? installer, int number,
        PgmSlot? expected, int section, int value, Action<PgmSlot, byte?> loaded, byte? priorFlags = null) =>
        Run(panel, async ct =>
        {
            if (number is < 1 or > 356 || section is not (0 or 7 or 9 or 10)) return "Invalid PGM selection.";
            var id = panel.SessionId;
            if (string.IsNullOrEmpty(installer)) installer = codes.GetConnectionCode(id, PanelAccessCodeKind.Installer);
            if (!codes.IsValidFormat(installer)) return "Provide an installer code in Panel Config or Connections.";
            async Task<SectionReadResponse?> Send(SectionRead read, CancellationToken token)
            {
                if (!Connected(panel)) throw new InvalidOperationException();
                var result = await mediator.Send(new SessionCommand { SessionID = id, MessageData = read }, token);
                return result.Success ? result.MessageData as SectionReadResponse : null;
            }
            var outcome = await config.ExecuteInConfigModeAsync(id, installer!, section != 0, async () =>
            {
                try
                {
                    var current = (await PgmState.Load(number, 1, Send, ct))[0];
                    panel.Pgms.Replace(number, 1, [current]);
                    if (section != 0)
                    {
                        if (expected != current) return new(false, "Configuration changed. Read the PGM again.");
                        byte[] data;
                        if (section == 9 && value is >= 0 and <= 255) data = [(byte)value];
                        else if (section == 7 && current.Output != 0)
                        {
                            uint valid = uint.MaxValue >> (32 - Math.Clamp(panel.MaxPartitions, 1, 32));
                            if (((uint)value & ~valid) != (current.Mask & ~valid)) return new(false, "Invalid partition mask.");
                            data = Enumerable.Range(0, current.Width).Select(i => (byte)((uint)value >> (8 * i))).ToArray();
                        }
                        else if (section == 10 && current.Output != 0 && value is >= 0 and <= 7)
                        {
                            data = await PgmState.Read(10, number, 1, Send, ct);
                            if (data[0] != priorFlags) return new(false, "Attributes changed. Read the PGM again.");
                            data[0] = (byte)((data[0] & ~7) | value);
                        }
                        else return new(false, "Invalid PGM settings.");
                        if (!Connected(panel)) return new(false, "Panel disconnected.");
                        SectionResult write;
                        try
                        {
                            write = await config.CreateWriteDelegate(id)(new SectionWrite {
                                SectionAddress = [(ushort)section, (ushort)number], SectionData = data }, ct);
                            current = (await PgmState.Load(number, 1, Send, ct))[0];
                        }
                        catch
                        {
                            panel.Pgms.Replace(number, 1, []);
                            throw;
                        }
                        panel.Pgms.Replace(number, 1, [current]);
                        if (!write.Success) return write;
                        if (!(await PgmState.Read(section, number, 1, Send, ct)).SequenceEqual(data))
                            return new(false, "Readback differs. Read the PGM again.");
                    }
                    byte? flags = null;
                    if (current.Output != 0)
                    {
                        try { flags = (await PgmState.Read(10, number, 1, Send, ct))[0]; }
                        catch (InvalidDataException) { /* Keep type and partition controls available. */ }
                    }
                    loaded(current, flags);
                    return new(true);
                }
                catch (InvalidDataException ex) { return new(false, ex.Message); }
            }, ct);
            return outcome.Success ? section == 0 ? "PGM read." : "Setting verified by readback."
                : outcome.ErrorMessage ?? "PGM operation failed.";
        });
}
