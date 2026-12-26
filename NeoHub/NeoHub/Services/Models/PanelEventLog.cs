using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services.Models;

internal sealed record ReceivedEvent(DateTime Received, LivePanelEvent? Event, string Payload);

internal sealed class PanelEventLog
{
    private readonly Queue<ReceivedEvent> entries = new();
    public event Action? Changed;

    public void Append(ReceivedEvent entry)
    {
        lock (entries)
        {
            if (entries.Count >= 250) entries.Dequeue();
            entries.Enqueue(entry);
        }
        Changed?.Invoke();
    }

    public ReceivedEvent[] Snapshot()
    {
        lock (entries) return entries.Reverse().ToArray();
    }
}
