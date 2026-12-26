using System.Text;
using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services.Models;

// One shared monitor per live session. No screen history or persistence.
internal sealed record KeypadFrame
{
    public object Activation { get; } = new();
    public bool CanType => Selected && Mode == 2 && !Pending && Error == null && Screens > 0;
    public int Partition { get; init; }
    public int Number { get; init; }
    public byte Mode { get; init; } = 2;
    public string Text { get; init; } = new(' ', 32);
    public uint Blink { get; init; }
    public int Cursor { get; init; } = -1;
    public bool Block { get; init; }
    public byte?[] Indicators { get; init; } = new byte?[11];
    public DateTime? LastUpdate { get; init; }
    public int Screens { get; init; }
    public int Rejected { get; init; }
    public string? Error { get; init; }
    public bool Pending { get; init; }
    public bool Selected => Number > 0;
}

internal sealed class KeypadDisplay
{
    private readonly object gate = new();
    private KeypadFrame frame = new();
    public KeypadFrame Snapshot { get { lock (gate) return frame; } }

    public event Action<KeypadDisplay, PartitionBuzzerNotification>? Buzzer;
    public void NotifyBuzzer(PartitionBuzzerNotification message) => Buzzer?.Invoke(this, message);

    public bool Begin(int partition, int number, bool start, byte mode = 2)
    {
        lock (gate)
        {
            if (frame.Pending || start == frame.Selected || partition < 1 || number < 1 || mode is not (1 or 2) ||
                (!start && (frame.Partition != partition || frame.Number != number))) return false;
            frame = start ? new() { Partition = partition, Number = number, Mode = mode, Pending = true }
                : frame with { Pending = true, Error = null };
            return true;
        }
    }

    public void Finish(bool start, string? error, bool uncertain)
    {
        lock (gate)
        {
            // A lost acknowledgement can still leave the keypad active. Keep Stop available.
            if ((!start && error == null) || (start && error != null && !uncertain && frame.LastUpdate == null))
                frame = new() { Error = error };
            else frame = frame with { Pending = false, Error = error };
        }
    }

    public void Receive(KeypadUpdate update, DateTime received)
    {
        lock (gate)
        {
            if (!frame.Selected || update.Partition != frame.Partition || update.Keypad != frame.Number) return;
            var d = update.Data;
            KeypadFrame? next = null;
            if (update is KeypadLcd) next = ApplyText(d);
            if (update is KeypadCursor && d.Length == 3 && d[0] <= 2 &&
                (d[0] == 0 || (d[1] < 2 && d[2] < 16)))
                next = frame with { Cursor = d[0] == 0 ? -1 : d[1] * 16 + d[2], Block = d[0] == 2 };
            if (update is KeypadLed && d.Length == 2 && d[0] is >= 1 and <= 11 && d[1] <= 17)
            {
                var indicators = (byte?[])frame.Indicators.Clone();
                indicators[d[0] - 1] = d[1];
                next = frame with { Indicators = indicators };
            }
            frame = next == null ? frame with { Rejected = frame.Rejected + 1 }
                : next with { LastUpdate = received };
        }
    }

    // The payload contains an attribute bitmap for the whole LCD, then row, column,
    // byte length, string format and a positioned text patch.
    private KeypadFrame? ApplyText(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5 || data[0] > 4 || data.Length < data[0] + 5) return null;
        var fields = data[(1 + data[0])..];
        if (fields[0] >= 2 || fields[1] >= 16 || fields.Length != fields[2] + 4) return null;
        var bytes = fields[4..];
        string? patch;
        try
        {
            patch = fields[3] switch
            {
                0 or 1 when !bytes.ContainsAnyInRange((byte)128, byte.MaxValue) => Encoding.ASCII.GetString(bytes),
                2 => new UTF8Encoding(false, true).GetString(bytes),
                3 => new UnicodeEncoding(true, false, true).GetString(bytes),
                4 => Windows1252.GetString(bytes),
                _ => null
            };
        }
        catch (DecoderFallbackException) { return null; }
        int offset = fields[0] * 16 + fields[1];
        if (patch == null || patch.Length > 32 - offset || patch.Any(char.IsSurrogate)) return null;
        var cells = frame.Text.ToCharArray();
        for (int i = 0; i < patch.Length; i++)
            cells[offset + i] = char.IsControl(patch[i]) ? ' ' : patch[i];
        uint blink = 0;
        for (int i = 0; i < data[0]; i++) blink |= (uint)data[i + 1] << (i * 8);
        return frame with { Text = new(cells), Blink = blink, Screens = frame.Screens + 1 };
    }

    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
}
