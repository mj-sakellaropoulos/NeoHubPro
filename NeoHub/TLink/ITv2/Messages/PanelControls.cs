using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

[Flags]
public enum VirtualZoneFlags : byte
{
    Normal = 0, Open = 1, Tamper = 2, Fault = 4, LowBattery = 8, AcTrouble = 16, Masked = 32
}

// 0x0915 supports a list. Send one complete status per explicit operator action.
[ITv2Command(ITv2Command.ModuleControl_Virtual_Zone_Control)]
public record VirtualZoneWrite : CommandMessageBase
{
    public byte[] Data { get; init; } = [];
    public static VirtualZoneWrite Create(int slot, VirtualZoneFlags flags)
    {
        if (slot is < 1 or > 255) throw new ArgumentOutOfRangeException(nameof(slot));
        if ((byte)flags > 63) throw new ArgumentOutOfRangeException(nameof(flags));
        return new() { Data = [1, 1, 1, (byte)slot, 1, (byte)flags] };
    }
}

[ITv2Command(ITv2Command.Configuration_Notification_Virtual_Zone_to_Zone_Assignment)]
public record VirtualZoneAssignments : IMessageData
{
    public byte[] Data { get; init; } = [];

    public Dictionary<int,int> Decode()
    {
        int offset = 0;
        int Read()
        {
            if (offset >= Data.Length || Data[offset] is < 1 or > 4 ||
                Data.Length - offset <= Data[offset]) throw new InvalidDataException("Invalid assignment length.");
            return (int)CompactIntegerSerializer.Read(Data, ref offset, typeof(int));
        }
        int count = Read();
        if (count is < 0 or > 255) throw new InvalidDataException("Invalid assignment count.");
        var result = new Dictionary<int,int>();
        for (int i = 0; i < count; i++)
        {
            int slot = Read(), zone = Read();
            if (slot is < 1 or > 255 || zone is < 0 or > 255 || !result.TryAdd(slot, zone))
                throw new InvalidDataException("Invalid virtual zone assignment.");
        }
        if (offset != Data.Length) throw new InvalidDataException("Unexpected assignment data.");
        return result;
    }
}

internal static class KeypadWire
{
    // The target array uses a one-byte length. Target numbers are one-based.
    internal static byte[] Target(int number)
    {
        if (number is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(number));
        var mask = new byte[2 + (number - 1) / 8];
        mask[0] = (byte)(mask.Length - 1);
        mask[^1] = (byte)(1 << ((number - 1) % 8));
        return mask;
    }
    internal static byte[] Compact(int value)
    {
        if (value is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(value));
        var bytes = new List<byte>();
        CompactIntegerSerializer.Write(bytes, typeof(int), value);
        return bytes.ToArray();
    }
}

public enum BannerRoute { Both, PartitionOnly, KeypadOnly }

[ITv2Command(ITv2Command.ModuleControl_Partition_Banner_Display)]
public record KeypadBanner : CommandMessageBase
{
    // HS3128 accepts format 2 but reads partition text as little-endian
    // character pairs for the emulator. Physical keypads need a separate send.
    public static KeypadBanner ForEmulator(int partition, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 16 || text.Any(c => c < ' ' || c > '~'))
            throw new ArgumentException("Use one line of up to 16 printable ASCII characters.");
        return Create(partition, 0, 0, 0, 5, 2, 0x04,
            System.Text.Encoding.Unicode.GetBytes(text), BannerRoute.PartitionOnly);
    }

    public byte[] Data { get; init; } = [];
    public static KeypadBanner FromLines(int partition, int keypad, BannerRoute route,
        string line1, string line2, int duration = 5)
    {
        if (duration is < 1 or > 255 || line1.Length > 16 || line2.Length > 16 ||
            string.IsNullOrWhiteSpace(line1 + line2) ||
            (line1 + line2).Any(c => char.IsControl(c) || char.IsSurrogate(c)))
            throw new ArgumentException("Use 1–16 printable LCD characters per nonempty line and duration 1–255.");
        var bytes = System.Text.Encoding.UTF8.GetBytes((line1.PadRight(16) + line2).TrimEnd(' '));
        return Create(partition, keypad, 0, 0, duration, 2, 0x04, bytes, route);
    }

    public static KeypadBanner Create(int partition, int keypad, int row, int column,
        int duration, byte format, byte control, byte[] text, BannerRoute route = BannerRoute.Both)
    {
        if (row is < 0 or > 2 || column is < 0 or > 16 || text.Length is < 1 or > 64)
            throw new ArgumentException("Invalid banner position or length.");
        if (!Enum.IsDefined(route)) throw new ArgumentOutOfRangeException(nameof(route));
        // Omit a selector by encoding an empty length-prefixed array, never an all-ones mask.
        byte[] partitions = route == BannerRoute.KeypadOnly ? [0] : KeypadWire.Target(partition);
        byte[] keypads = route == BannerRoute.PartitionOnly ? [0] : KeypadWire.Target(keypad);
        return new() { Data = [..partitions, ..keypads,
            1, control, (byte)row, (byte)column, ..KeypadWire.Compact(duration),
            format, (byte)text.Length, ..text] };
    }
}

[ITv2Command(ITv2Command.ModuleControl_Partition_Buzzer_Control)]
public record KeypadBuzzer : CommandMessageBase
{
    public byte[] Data { get; init; } = [];
    public static KeypadBuzzer Create(int partition, int keypad, int type, int duration)
    {
        if (type is < 0 or > 36) throw new ArgumentOutOfRangeException(nameof(type));
        return new() { Data = [..KeypadWire.Target(partition), ..KeypadWire.Target(keypad),
            ..KeypadWire.Compact(type), ..KeypadWire.Compact(duration)] };
    }
}

[ITv2Command(ITv2Command.Notification_Partition_Banner_Notification)]
public record PartitionBannerNotification : IMessageData
{
    public byte[] Data { get; init; } = [];
}
