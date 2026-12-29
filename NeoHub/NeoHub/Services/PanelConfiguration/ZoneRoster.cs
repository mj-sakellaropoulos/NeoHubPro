using System.Text.Json;
using NeoHub.Services.Models;

namespace NeoHub.Services.PanelConfiguration;

// A discovery hint only. Never restore alarm state, suppress live events or
// publish unused_zones from an old roster. A verified read replaces it.
internal static class ZoneRoster
{
    private static string FileName(string root, SessionState panel) =>
        PanelConfigurationSnapshot.FileName(root, panel.SessionId, panel.MaxZones, panel.MaxPartitions)
        + ".roster";

    internal static void Save(string root, SessionState panel, ILogger log)
    {
        try
        {
            var path = FileName(root, panel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Dictionary<byte, byte[]> roster;
            lock (panel.ZoneGate)
                roster = panel.Zones.ToDictionary(z => z.Key, z => z.Value.Partitions.ToArray());
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(roster));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { log.LogWarning("Could not save the verified zone list"); }
    }

    internal static void Restore(string root, SessionState panel, ILogger log)
    {
        try
        {
            var path = FileName(root, panel);
            if (!File.Exists(path)) return;
            var roster = JsonSerializer.Deserialize<Dictionary<byte, byte[]>>(File.ReadAllBytes(path));
            if (roster == null || roster.Any(z => z.Key == 0 || z.Key > panel.MaxZones ||
                z.Value == null || z.Value.Any(p => p == 0 || p > panel.MaxPartitions))) return;
            lock (panel.ZoneGate)
            {
                foreach (var (number, assignments) in roster)
                {
                    if (panel.ZoneLimit > 0 && number > panel.ZoneLimit) continue;
                    panel.Zones.TryAdd(number, new ZoneState { ZoneNumber = number, Partitions = [.. assignments] });
                }
            }
            log.LogInformation("Using last verified zone list during deferred startup ({Count} zones)", roster.Count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { log.LogWarning("Ignoring unreadable zone list"); }
    }
}
