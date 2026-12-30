using DSC.TLink.DLSProNet;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;

namespace NeoHub.Services;

public sealed record PanelTrouble(int DeviceClass, string DeviceType, int Slot, int Code, string Reason);

public sealed record PanelDiagnostics(DateTime ConnectedAt, bool Initialized,
    DateTime? InventoryAt, bool? InventoryComplete, int? DeviceCount,
    DateTime? HealthAt, bool HealthComplete, PanelTrouble[] ActiveTroubles, PanelActivity? LastAlarm)
{
    internal static PanelDiagnostics? Snapshot(SessionState? session)
    {
        if (session == null) return null;
        var inventory = session.Inventory;
        var health = session.Health.Current;
        var active = health.Observations
            .Where(o => o.Entry.Condition == TroubleCondition.Active && !health.IsUnconfirmed(o))
            .Select(o => o.Entry)
            .Select(e => new PanelTrouble(e.Category.Device, DeviceTroubleLabels.Device(e.Category.Device),
                e.Slot, e.Category.Trouble, DeviceTroubleLabels.Reason(e.Category.Trouble))).ToArray();
        return new(session.ConnectedAt, session.IsInitialized, inventory.Completed,
            inventory.Attempt == null ? null : inventory.Complete,
            inventory.Complete && inventory.Conflicts.Length == 0 ? inventory.Devices.Length : null,
            health.SummaryAt, !health.Incomplete, active, session.LastAlarm);
    }
}

// Only live 0110 notifications may produce automation events. Never infer a fob
// number from a user, a generic function key or the current enrollment list.
public sealed record PanelActivity(uint Partition, string Code, DateTime ReceivedAt,
    string? WirelessKeyAction, string? AlarmSource, int? ZoneNumber)
{
    public BufferEntry? EventBuffer { get; init; }
    public ArmDisarmEntry? ArmDisarm { get; init; }

    internal static PanelActivity? Decode(LivePanelEvent evt, DateTime received)
    {
        var action = evt.Code switch
        {
            0x215206 => "disarm", 0x225206 => "arm",
            0x010304 => "fire", 0x010305 => "medical", 0x010306 => "panic",
            0x020304 => "fire_restore", 0x020305 => "medical_restore", 0x020306 => "panic_restore",
            _ => null
        };
        var alarm = evt.Code is >= 0x010001 and <= 0x010200 or >= 0x010301 and <= 0x010306
            or >= 0x015179 and <= 0x01517D or >= 0x01517F and <= 0x0151DE;
        if (action == null && !alarm) return null;
        var definition = NeoEventCatalog.Resolve(evt.Code);
        return new(evt.Partition, $"0x{evt.Code:X6}", received, action,
            alarm ? definition.Description : null, definition.Group == "Zone" ? definition.Index : null);
    }
}
