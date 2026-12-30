using DSC.TLink.DLSProNet;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;

namespace NeoHub.Services;

public sealed record BufferEntry(uint? Partition, string? Code, DateTime ReceivedAt,
    string Description, string? Group, int? Index, string Payload);

public sealed record ArmDisarmEntry(uint Partition, string Action, DateTime ReceivedAt,
    string? Source, int? UserNumber, string? UserName, string? Mode, string[] Codes);

// Each session owns its window. Never delay the original event, alarm or key action.
internal sealed class OpeningClosing
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(2);
    private readonly Dictionary<uint, Pending> pending = new();
    private sealed class Pending(string action, DateTime received)
    {
        internal readonly string Action = action;
        internal readonly DateTime Start = received;
        internal readonly List<string> Codes = [];
        internal string? Source, Mode;
        internal int? User;
    }

    internal void Add(SessionState panel, LivePanelEvent evt, DateTime received)
    {
        if (evt.Partition == 0) return;
        var code = evt.Code;
        var source = code switch
        {
            0x215205 or 0x225205 => "keyswitch",
            0x215206 or 0x225206 => "wireless_key",
            0x215207 or 0x225207 => "maintenance_code",
            0x215208 or 0x225208 => "downloading",
            0x215209 or 0x225209 => "interactive",
            0x21520A or 0x22520A => "proximity_tag",
            0x21520C or 0x22520C => "administrator_software",
            >= 0x215213 and <= 0x215216 or >= 0x225213 and <= 0x225216 => "schedule",
            0x225217 => "quick_arm",
            _ => null
        };
        var mode = code switch { 0x22520F => "away", 0x225210 => "stay", 0x225211 => "night", _ => null };
        int? user = code is >= 0x0311B9 and <= 0x031D70 or >= 0x0411B9 and <= 0x041D70
            ? NeoEventCatalog.Resolve(code).Index : null;
        if (source == null && mode == null && user == null) return;
        var action = evt.Type is 3 or 0x21 ? "disarm" : "arm";
        var key = evt.Partition;
        var hex = $"0x{code:X6}";
        Pending? previous = null;
        lock (pending)
        {
            if (pending.TryGetValue(key, out var item) &&
                (item.Action != action || (received - item.Start).Duration() >= Window ||
                 source != null && item.Source != null && item.Source != source ||
                 mode != null && item.Mode != null && item.Mode != mode ||
                 user != null && item.User != null && item.User != user))
            {
                previous = item;
                item = null;
            }
            if (item == null)
            {
                pending[key] = item = new(action, received);
                _ = FlushLater(panel, key, item);
            }
            item.Source ??= source;
            item.Mode ??= mode;
            item.User ??= user;
            if (!item.Codes.Contains(hex)) item.Codes.Add(hex);
        }
        if (previous != null) Publish(panel, key, previous);
    }

    private async Task FlushLater(SessionState panel, uint key, Pending item)
    {
        await Task.Delay(Window).ConfigureAwait(false);
        lock (pending)
        {
            if (pending.GetValueOrDefault(key) != item) return;
            pending.Remove(key);
        }
        Publish(panel, key, item);
    }

    private static void Publish(SessionState panel, uint key, Pending item)
    {
        var name = item.User is int number ? panel.UserList.Label(number) : null;
        panel.PublishActivity(new PanelActivity(key, item.Codes[0], item.Start, null, null, null)
        {
            ArmDisarm = new(key, item.Action, item.Start, item.Source, item.User,
                string.IsNullOrEmpty(name) ? null : name, item.Mode, item.Codes.ToArray())
        });
    }
}
