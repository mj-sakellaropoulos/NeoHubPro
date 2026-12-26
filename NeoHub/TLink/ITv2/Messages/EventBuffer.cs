using System.Buffers.Binary;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

// The 0x0102 selector is a single index, not the 0101 event number.
[ITv2Command(ITv2Command.Logging_Get_Event_Buffer_information)]
public record EventBufferInfoRequest : CommandMessageBase
{
    public byte BufferId { get; init; }
}

[ITv2Command(ITv2Command.Logging_Single_Event_Buffer_Read)]
public record SingleEventRequest : CommandMessageBase
{
    public byte EventIndex { get; init; }
}

public sealed record BufferSummary(byte BufferId, ushort Oldest, ushort Latest, byte PercentFull, byte ExtendedLength);
public sealed record BufferedEvent(byte BufferId, DateTime? PanelTime, uint Code, uint Number, uint Partition, byte[] Extra);

// Keep the original payload intact even if a panel revision uses another layout.
[ITv2Command(ITv2Command.Response_Get_Event_Buffer_Information)]
public record EventBufferInfoResponse : IMessageData
{
    public byte[] Data { get; init; } = [];

    public BufferSummary? Decode()
    {
        if (Data.Length != 7 || Data[5] > 100) return null;
        return new(Data[0], BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(1)),
            BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(3)), Data[5], Data[6]);
    }
}

[ITv2Command(ITv2Command.Response_Single_Event_Buffer_Read)]
public record SingleEventResponse : IMessageData
{
    public byte[] Data { get; init; } = [];

    public BufferedEvent? Decode()
    {
        if (Data.Length < 5) return null;
        int offset = 1;
        DateTime? stamp;
        try { stamp = (DateTime)DateTimeSerializer.Read(Data, ref offset, DateTimeFormatType.DateTime); }
        catch (InvalidOperationException) { stamp = null; }
        offset = 5;
        bool Next(out uint value)
        {
            value = 0;
            if (offset >= Data.Length || Data[offset] is < 1 or > 4 ||
                Data.Length - offset <= Data[offset]) return false;
            value = (uint)CompactIntegerSerializer.Read(Data, ref offset, typeof(uint));
            return true;
        }
        if (!Next(out var code) || !Next(out var number) || !Next(out var partition)) return null;
        return new(Data[0], stamp, code, number, partition, Data[offset..]);
    }
}
