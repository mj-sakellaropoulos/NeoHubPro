using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

// Keep the original bytes even when a panel uses a different response layout.
public abstract record DiagnosticReport : IMessageData
{
    public byte[] Data { get; init; } = [];

    public ushort Code() => (ushort)((IMessageData)this).Command;

    protected uint Number(ref int offset)
    {
        if (offset >= Data.Length || Data[offset] is 0 or > 4 || Data[offset] >= Data.Length - offset)
            throw new InvalidDataException($"Invalid compact number at byte {offset}.");
        return (uint)CompactIntegerSerializer.Read(Data, ref offset, typeof(uint));
    }

    protected void End(int offset)
    {
        if (offset != Data.Length)
            throw new InvalidDataException($"Expected {offset} bytes, received {Data.Length}.");
    }
}

[ITv2Command(ITv2Command.ModuleStatus_Bus_Status)]
public record BusStatusReport : DiagnosticReport
{
    public (byte Bus, byte State) Decode()
    {
        End(2);
        return (Data[0], Data[1]);
    }
}

[ITv2Command(ITv2Command.Notification_Signal_Strength)]
public record SignalStrengthReport : DiagnosticReport
{
    public (byte Type, byte Status, byte Format, uint Strength) Decode()
    {
        int offset = 3;
        uint value = Number(ref offset);
        End(offset);
        return (Data[0], Data[1], Data[2], value);
    }
}

public record DiagnosticMeasurement(uint First, uint Second);
public record DiagnosticValues(uint Device, uint Measurement, byte Factor, DiagnosticMeasurement[] Pairs);

[ITv2Command(ITv2Command.ModuleStatus_Diagnostic_Status)]
public record DiagnosticStatusReport : DiagnosticReport
{
    public static DiagnosticStatusReport Request(uint device, uint measurement, bool selectorsOnly,
        uint? slot = null)
    {
        var data = new List<byte>();
        void Add(uint number) => CompactIntegerSerializer.Write(data, typeof(uint), number);
        Add(device);
        Add(measurement);
        if (!selectorsOnly)
        {
            data.Add(0);
            Add(slot.HasValue ? 1u : 0u);
            if (slot.HasValue)
            {
                Add(slot.Value);
                Add(0);
            }
        }
        return new() { Data = data.ToArray() };
    }

    public DiagnosticValues Decode()
    {
        int offset = 0;
        uint device = Number(ref offset);
        uint measurement = Number(ref offset);
        if (offset == Data.Length) throw new InvalidDataException("Missing measurement factor.");
        byte factor = Data[offset++];
        uint count = Number(ref offset);
        if (count > (Data.Length - offset) / 4)
            throw new InvalidDataException($"Declared {count} pairs exceed the remaining payload.");
        var pairs = new DiagnosticMeasurement[count];
        for (int i = 0; i < pairs.Length; i++)
            pairs[i] = new(Number(ref offset), Number(ref offset));
        End(offset);
        return new(device, measurement, factor, pairs);
    }
}
