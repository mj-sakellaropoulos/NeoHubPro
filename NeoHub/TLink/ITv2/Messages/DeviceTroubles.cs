using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

public readonly record struct TroubleCategory(int Device, int Trouble);
public enum TroubleCondition : byte { Restored, Active, Memory }
public readonly record struct TroubleEntry(TroubleCategory Category, int Slot, TroubleCondition Condition);

internal static class TroubleFields
{
    internal static int Number(byte[] data, ref int offset)
    {
        if (offset >= data.Length || data[offset] is 0 or > 4)
            throw new InvalidDataException("Invalid trouble identifier length.");
        int value = (int)CompactIntegerSerializer.Read(data, ref offset, typeof(int));
        if (value < 0 || value > ushort.MaxValue)
            throw new InvalidDataException("Trouble identifier out of range.");
        return value;
    }
}

// Repeated device class, one-byte count and compact trouble identifiers.
[ITv2Command(ITv2Command.ModuleStatus_System_Trouble_Status_New)]
public record SystemTroubleSummary : IMessageData
{
    public byte[] Data { get; init; } = [];

    // The request must contain one device group (system), count 1 and
    // the summary selector 0. Both identifiers are compact integers.
    public static SystemTroubleSummary Request() => new() { Data = [1, 0, 1, 1, 0] };

    public TroubleCategory[] Decode()
    {
        var categories = new HashSet<TroubleCategory>();
        int offset = 0;
        while (offset < Data.Length)
        {
            int device = TroubleFields.Number(Data, ref offset);
            if (offset == Data.Length) throw new InvalidDataException("Missing trouble count.");
            int count = Data[offset++];
            for (int i = 0; i < count; i++)
            {
                int trouble = TroubleFields.Number(Data, ref offset);
                if (trouble != 0) categories.Add(new(device, trouble));
            }
        }
        return categories.ToArray();
    }
}

[ITv2Command(ITv2Command.ModuleStatus_Trouble_Detail)]
public record DeviceTroubleDetail : IMessageData
{
    public byte Device { get; init; }
    public byte Trouble { get; init; }
    public byte[] Bitmap { get; init; } = [];

    public IEnumerable<TroubleEntry> Decode(TroubleCategory expected)
    {
        if (Device != expected.Device || Trouble != expected.Trouble || Bitmap.Length is 0 or > 512)
            throw new InvalidDataException("Mismatched or invalid trouble bitmap.");
        for (int i = 0; i < Bitmap.Length * 8; i++)
            if ((Bitmap[i / 8] & (1 << (i % 8))) != 0)
                yield return new(expected, i + 1, TroubleCondition.Active);
    }
}

[ITv2Command(ITv2Command.ModuleStatus_Trouble_Detail_Notification)]
public record DeviceTroubleChanges : IMessageData
{
    public byte[] Data { get; init; } = [];

    public TroubleEntry[] Decode()
    {
        var updates = new List<TroubleEntry>();
        int offset = 0;
        while (offset < Data.Length)
        {
            int device = TroubleFields.Number(Data, ref offset);
            int trouble = TroubleFields.Number(Data, ref offset);
            int slot = TroubleFields.Number(Data, ref offset);
            if (offset == Data.Length || Data[offset] > 2 || slot > 4096)
                throw new InvalidDataException("Invalid device trouble update.");
            updates.Add(new(new(device, trouble), slot, (TroubleCondition)Data[offset++]));
        }
        return updates.ToArray();
    }
}
