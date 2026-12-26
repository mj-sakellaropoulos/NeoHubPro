using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services.Models;
using NeoHub.Services.PanelConfiguration;

namespace NeoHub.Services;

internal sealed record PgmSlot(int Number, int Type, uint Mask, int Width)
{
    public int Output => Type is >= 121 and <= 124 ? Type - 120 : 0;
    public bool Includes(int partition) => partition is >= 1 and <= 32 && (Mask & (1u << (partition - 1))) != 0;
}

public record PgmChannel(int PartitionNumber, int Output, int[] Slots, bool? Active);

internal sealed class PgmState
{
    private readonly object gate = new();
    private readonly Dictionary<int, PgmSlot> slots = new();
    private readonly Dictionary<(int Partition, int Output), bool?> reports = new();
    public event Action? Changed;
    public string? DiscoveryWarning { get; private set; }
    public PgmSlot[] Slots { get { lock (gate) return slots.Values.OrderBy(s => s.Number).ToArray(); } }
    public PgmChannel[] Channels(int maxPartitions)
    {
        lock (gate)
        {
            return (from p in Enumerable.Range(1, Math.Clamp(maxPartitions, 0, 32))
                    from s in slots.Values
                    where s.Output != 0 && s.Includes(p)
                    group s.Number by (Partition: p, s.Output) into g
                    select new PgmChannel(g.Key.Partition, g.Key.Output, g.Order().ToArray(),
                        reports.GetValueOrDefault(g.Key))).ToArray();
        }
    }

    public void Replace(int first, int count, IEnumerable<PgmSlot> rows)
    {
        lock (gate)
        {
            for (int i = first; i < first + count; i++) slots.Remove(i);
            foreach (var row in rows) slots[row.Number] = row;
        }
        Changed?.Invoke();
    }

    public void Report(CommandOutputReport message)
    {
        if (message.Output is < 1 or > 4 || message.Partitions.Length is < 1 or > 4) return;
        lock (gate)
        {
            for (int bit = 0; bit < message.Partitions.Length * 8; bit++)
                if ((message.Partitions[bit / 8] & (1 << (bit % 8))) != 0)
                    reports[(bit + 1, message.Output)] = message.Status switch { 0 => false, 1 => true, _ => null };
        }
        Changed?.Invoke();
    }

    public static async Task<byte[]> Read(int section, int first, int count, SendSectionRead send, CancellationToken ct)
    {
        ushort[] address = [(ushort)section, (ushort)first];
        var reply = await send(new SectionRead { SectionAddress = address, Count = (byte)count }, ct);
        ct.ThrowIfCancellationRequested();
        if (reply is not { Module: null, Index: 0 } || !reply.SectionAddress.SequenceEqual(address)
            || reply.Count != count || reply.SectionData.Length % count != 0 ||
            (section switch { 7 => reply.SectionData.Length / count is not (1 or 2 or 4),
                              9 => reply.SectionData.Length != count,
                              10 => reply.SectionData.Length != 2 * count, _ => true }))
            throw new InvalidDataException($"Unexpected or rejected PGM read [{section:000}][{first:000}] × {count} ({reply?.SectionData.Length ?? 0} bytes).");
        return reply.SectionData;
    }

    public static async Task<PgmSlot[]> Load(int first, int count, SendSectionRead send, CancellationToken ct)
    {
        var types = await Read(9, first, count, send, ct);
        var masks = await Read(7, first, count, send, ct);
        int width = masks.Length / count;
        return Enumerable.Range(0, count).Select(i =>
        {
            uint mask = 0;
            for (int b = 0; b < width; b++) mask |= (uint)masks[i * width + b] << (8 * b);
            return new PgmSlot(first + i, types[i], mask, width);
        }).ToArray();
    }

    public static async Task DiscoverAsync(SessionState panel, SendSectionRead send, ILogger logger, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var found = new List<PgmSlot>();
        bool incomplete = false;
        // HS3128 global upload [009] ranges. Read onboard slots first.
        foreach (var (start, count) in new[] { (1,4), (5,16), (37,59), (96,59), (155,10), (293,32) })
        {
            try
            {
                found.AddRange(await Load(start, count, send, limit.Token));
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                incomplete = true;
                logger.LogWarning("PGM discovery at {Start}: {Reason}", start, ex.Message);
                if (start == 1 || limit.IsCancellationRequested) break;
            }
        }
        // Publish once so HA does not create switches for intermediate groupings.
        panel.Pgms.DiscoveryWarning = incomplete
            ? "Some PGM ranges could not be read. Other slots may share a command output. Read missing slots individually."
            : null;
        panel.Pgms.Replace(1, 356, found);
    }
}

internal sealed class PgmHandler(IPanelStateService panels) : INotificationHandler<SessionNotification<CommandOutputReport>>
{
    public Task Handle(SessionNotification<CommandOutputReport> n, CancellationToken ct)
    {
        panels.GetSession(n.SessionId)?.Pgms.Report(n.MessageData);
        return Task.CompletedTask;
    }
}
