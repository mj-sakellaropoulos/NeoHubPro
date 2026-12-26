using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;

namespace NeoHub.Services;

internal static class AlarmStatus
{
    public static PartitionStatus Decode(ModulePartitionStatus response)
    {
        var s1 = response.Status1;
        var s2 = response.Status2;
        // Active alarm takes priority over delays and arm mode.
        if (s2.HasFlag(ModulePartitionStatus.PartitionStatus2.PartitionInAlarm))
        {
            return PartitionStatus.Triggered;
        }
        else if (s1.HasFlag(ModulePartitionStatus.PartitionStatus1.EntryDelayInProgress))
        {
            return PartitionStatus.Pending;
        }
        else if (s1.HasFlag(ModulePartitionStatus.PartitionStatus1.StayArmed))
        {
            return PartitionStatus.ArmedHome;
        }
        else if (s1.HasFlag(ModulePartitionStatus.PartitionStatus1.NightArmed))
        {
            return PartitionStatus.ArmedNight;
        }
        else if (s1.HasFlag(ModulePartitionStatus.PartitionStatus1.Armed))
        {
            return PartitionStatus.ArmedAway;
        }
        else
        {
            return PartitionStatus.Disarmed;
        }
    }
}
