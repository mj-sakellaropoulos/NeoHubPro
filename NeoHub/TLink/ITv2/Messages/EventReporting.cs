using DSC.TLink.ITv2.Enumerations;

namespace DSC.TLink.ITv2.Messages;

[ITv2Command(ITv2Command.Configuration_Read_Event_Reporting_Configuration)]
public record EventReportingRead : CommandMessageBase
{
    public byte ReportingType { get; init; } = 1;
    public byte EventType { get; init; } = 2;
}

[ITv2Command(ITv2Command.Response_Event_Reporting_Configuration_Read)]
public record EventReportingResponse : IMessageData
{
    public byte[] Data { get; init; } = [];

    public byte[] Decode()
    {
        if (Data.Length < 4 || Data[0] != 1 || Data[1] != 2 || Data[2] != Data.Length - 3)
            throw new InvalidDataException($"Unexpected 0x4761 payload · {Convert.ToHexString(Data)}");
        return Data[3..];
    }
}

[ITv2Command(ITv2Command.Configuration_Write_Event_Reporting_Configuration)]
public record EventReportingWrite : CommandMessageBase
{
    public byte[] Data { get; init; } = [];

    // Settings 2, 3, 39 and 40 are reserved. Preserve any firmware extensions too.
    public static bool CanEdit(int index) => index is >= 0 and < 43 and not (1 or 2 or 38 or 39);

    public static EventReportingWrite Create(byte[] current, byte[] draft)
    {
        if (current.Length == 0 || current.Length != draft.Length)
            throw new ArgumentException("Invalid reporting bitmap size.");
        var data = new byte[] { 1, 2, checked((byte)current.Length) }.Concat(current).ToArray();
        for (int i = 0; i < current.Length * 8; i++)
        {
            if (!CanEdit(i)) continue;
            var mask = 1 << (i % 8);
            var offset = i / 8;
            data[3 + offset] = (byte)((data[3 + offset] & ~mask) | (draft[offset] & mask));
        }
        return new() { Data = data };
    }
}
