using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;

namespace NeoHub.Services;

public record DeviceChannel(string DeviceId, int Section, int Address, string Bus, string DeviceType, int Slot, int? ZoneNumber, string? ZoneName,
    DateTime? InventoryAt, DateTime? SummaryAt, bool Complete, bool? Trouble, bool? Tamper,
    bool? LowBattery, bool? SupervisionLoss, string[] ActiveTroubles)
{
    internal static DeviceChannel[] Snapshot(SessionState? panel)
    {
        if (panel == null) return [];
        var inventory = panel.Inventory;
        var health = panel.Health.Current;
        var enrolled = inventory.Completed.HasValue && inventory.Issues.Length == 0;
        var ambiguousKeypads = health.Observations
            .Where(o => o.Entry.Condition == TroubleCondition.Active && o.Entry.Category.Device == 2 &&
                DeviceTroubleLabels.Resolve(inventory, o.Entry) == null)
            .Select(o => o.Entry.Slot).ToHashSet();
        var active = health.Observations.Where(o => o.Entry.Condition == TroubleCondition.Active)
            .ToLookup(o => DeviceTroubleLabels.Resolve(inventory, o.Entry));

        return inventory.Devices.GroupBy(d => d.Id).Where(g => g.Count() == 1).Select(g => g.Single()).Select(device =>
        {
            var complete = enrolled && !health.Incomplete &&
                !(device.Type is "Keypad" or "Wireless keypad" && ambiguousKeypads.Contains(device.Slot));
            var codes = active[device].Where(o => !health.IsUnconfirmed(o))
                .Select(o => o.Entry.Category.Trouble).Distinct().Order().ToArray();
            bool? Flag(bool present) => present ? true : complete ? false : null;
            return new DeviceChannel(device.Id, device.Section, device.Address, device.Bus,
                device.Type, device.Slot, device.ZoneNumber, device.ZoneLabel(panel), inventory.Completed, health.SummaryAt, complete,
                Flag(codes.Length > 0), Flag(codes.Any(c => c is 1 or 129)),
                Flag(codes.Any(c => c is 3 or 134 or 156)), Flag(codes.Contains(128)),
                codes.Select(DeviceTroubleLabels.Reason).Distinct().ToArray());
        }).ToArray();
    }
}
