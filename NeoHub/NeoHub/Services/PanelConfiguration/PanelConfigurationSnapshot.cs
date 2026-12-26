using System.Text.Json;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services.PanelConfiguration.Sections;

namespace NeoHub.Services.PanelConfiguration;

// Cache only successful reads of the three high-volume installer sections.
internal sealed class PanelConfigurationSnapshot(string path, ILogger logger)
{
    private sealed record Snapshot(DateTime Created, Dictionary<string,byte[]> Entries);
    private Snapshot data = new(DateTime.UtcNow, new());
    public DateTime? ReusedAt { get; private set; }
    public static string FileName(string root,string id,int zones,int partitions) =>
        Path.Combine(root,"panel-cache", $"v1-{Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(id))}-{zones}-{partitions}.json");

    public void Load()
    {
        try
        {
            if (!File.Exists(path)) return;
            var saved = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(path));
            var now = DateTime.UtcNow;
            if (saved?.Entries != null && saved.Created <= now && saved.Created > now.AddHours(-12))
                data = saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { logger.LogWarning("Ignoring unreadable panel configuration snapshot"); }
    }

    public void Invalidate()
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { logger.LogWarning("Unable to invalidate panel configuration snapshot"); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(data));
            File.Move(path+".tmp",path,true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { logger.LogWarning("Unable to update panel configuration snapshot"); }
    }

    public SendSectionRead Wrap(IConfigSection section, SendSectionRead send)
    {
        if (section is not (ZoneAssignmentSection or ZoneLabelSection or PartitionLabelSection)) return send;
        return async (request,ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var key = $"{section.GetType().Name}/{string.Join(".",request.SectionAddress)}/{request.Count}";
            bool Valid(byte[]? bytes) => section is ZoneAssignmentSection ? bytes?.Length == 1 :
                bytes is { Length: > 0 } && request.Count > 0 && bytes.Length % (2*request.Count) == 0;
            if (data.Entries.TryGetValue(key,out var bytes) && Valid(bytes))
            {
                ReusedAt = data.Created;
                return new SectionReadResponse { SectionAddress=request.SectionAddress, Count=request.Count, SectionData=bytes };
            }
            var response = await send(request,ct);
            if (response is { Module: null, Index: 0 } && response.Count == request.Count &&
                response.SectionAddress.SequenceEqual(request.SectionAddress) && Valid(response.SectionData))
                data.Entries[key] = response.SectionData;
            return response;
        };
    }
}
