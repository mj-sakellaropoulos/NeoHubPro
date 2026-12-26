using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services.Models;

internal sealed class VirtualZoneState
{
    private readonly object gate = new();
    private readonly Dictionary<int, int> assignments = [];
    private readonly Dictionary<int, VirtualZoneFlags> sent = [];

    public int? Mapping(int slot)
    {
        lock (gate) return assignments.TryGetValue(slot, out int zone) ? zone : null;
    }

    public VirtualZoneFlags? LastSent(int slot)
    {
        lock (gate) return sent.TryGetValue(slot, out var flags) ? flags : null;
    }

    public event Action? MappingChanged;
    public event Action? Changed;

    public (int Slot, int Zone, VirtualZoneFlags? Sent)[] Active()
    {
        lock (gate)
            return assignments.Where(p => p.Key is >= 1 and <= 32 && p.Value is >= 1 and <= 255)
                .OrderBy(p => p.Key).Select(p => (p.Key, p.Value, LastSent(p.Key))).ToArray();
    }

    public static VirtualZoneFlags? Reported(ZoneState? zone) =>
        zone?.IsLowBattery == null ? null :
            (zone.IsOpen ? VirtualZoneFlags.Open : 0) | (zone.IsTampered ? VirtualZoneFlags.Tamper : 0)
            | (zone.IsFaulted ? VirtualZoneFlags.Fault : 0) | (zone.IsLowBattery.Value ? VirtualZoneFlags.LowBattery : 0);

    public static VirtualZoneFlags Values(ZoneState? zone, VirtualZoneFlags? sent) =>
        Reported(zone) is { } report
            ? report | ((sent ?? 0) & (VirtualZoneFlags.AcTrouble | VirtualZoneFlags.Masked))
            : sent ?? 0;


    public void Assign(int slot, int zone)
    {
        bool affectsActive;
        lock (gate)
        {
            if (Mapping(slot) == zone) return;
            affectsActive = zone > 0 || Mapping(slot) is > 0;
            sent.Remove(slot);
            assignments[slot] = zone;
        }
        MappingChanged?.Invoke();
        if (affectsActive) Changed?.Invoke();
    }

    public void Record(int slot, int? expectedZone, VirtualZoneFlags flags)
    {
        lock (gate)
        {
            if (Mapping(slot) != expectedZone) return;
            sent[slot] = flags;
        }
        Changed?.Invoke();
    }
}
