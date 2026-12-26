using DSC.TLink.DLSProNet;

namespace NeoHub.Services.Models;

// Keep labels only. A direct DLS download can disconnect the ITv2 session.
internal sealed class NeoEventLabels
{
    private readonly Dictionary<(string Group,int Index),string> names = [];

    public static NeoEventLabels Capture(SessionState? panel)
    {
        var labels = new NeoEventLabels();
        if (panel == null) return labels;
        void Add(string group, int index, string? name)
        {
            name = name?.Trim();
            if (!string.IsNullOrEmpty(name) && !name.Equals($"{group} {index}", StringComparison.OrdinalIgnoreCase))
                labels.names[(group,index)] = name;
        }
        var config = panel.Configuration;
        for (int n = 1; n <= panel.MaxZones; n++)
        {
            if (n <= byte.MaxValue) Add("Zone",n,panel.Zones.GetValueOrDefault((byte)n)?.DisplayName);
            if (config != null && n <= config.ZoneLabels.Values.Count)
                Add("Zone",n,config.ZoneLabels.Values[n-1]);
        }
        for (int n = 1; n <= panel.MaxPartitions; n++)
        {
            if (n <= byte.MaxValue) Add("Partition",n,panel.Partitions.GetValueOrDefault((byte)n)?.Name);
            if (config != null && n <= config.PartitionLabels.Values.Count)
                Add("Partition",n,config.PartitionLabels.Values[n-1]);
        }
        foreach (var (index,user) in panel.UserList.Users) Add("User",index,user.UserLabel);
        return labels;
    }

    public string Area(uint number) => number == 0 ? "System" :
        names.TryGetValue(("Partition",(int)number),out var name) ? $"Partition {number} · {name}" : $"Partition {number}";

    public string Describe(uint code)
    {
        var item = NeoEventCatalog.Resolve(code);
        return item.Index is int index && names.TryGetValue((item.Group,index),out var name)
            ? $"{item.Description} · {name}" : item.Description;
    }
}
