using System.Buffers.Binary;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

[ITv2Command(ITv2Command.Logging_Event_Buffer_Read_by_Event_Number)]
public record EventsByNumber : CommandMessageBase
{
    public byte BufferId { get; init; }
    public ushort EventNumber { get; init; }
    public ushort Count { get; init; }
}

[ITv2Command(ITv2Command.Logging_Event_Buffer_Read_by_Date_Time_Stamp)]
public record EventsByTime : CommandMessageBase
{
    public byte BufferId { get; init; }
    public DateTime PanelTime { get; init; }
    public ushort Count { get; init; }
}

public sealed record LivePanelEvent(uint Partition, uint Code)
{
    public ushort EventCode => (ushort)(Code & 0xffff);
    public uint Type => (Code >> 16) & 255;
    public uint Modifier => (Code >> 12) & 15;
    public uint ObjectIndex => Code & 4095;
}

[ITv2Command(ITv2Command.Logging_Panel_Event_Buffer_Notification)]
public record EventBufferNotification : IMessageData
{
    public byte[] Data { get; init; } = [];

    public LivePanelEvent? Decode()
    {
        var reader = new EventReader(Data);
        try
        {
            var result = new LivePanelEvent(reader.Compact(), reader.Compact());
            return reader.End ? result : null;
        }
        catch (InvalidDataException) { return null; }
    }
}

// Field names for the unconfirmed fixed words are deliberately neutral until
// a real panel record can be matched to the corresponding DLS entry.
public sealed record HistoryRecord(DateTime? PanelTime, byte Tag, ushort Word1, ushort Word2,
    uint Value, ushort Word3, byte[] Detail, byte[] Extension);

public sealed record HistoryPage(byte BufferId, ushort FirstNumber, int Count, bool Last,
    IReadOnlyList<HistoryRecord> Records, bool Complete);

[ITv2Command(ITv2Command.Response_Event_Buffer_Read_By_Event_Number)]
public record EventRangeResponse : IMessageData
{
    public byte[] Data { get; init; } = [];
    [IgnoreProperty] public List<byte[]> Continuations { get; } = [];

    public static HistoryPage? Decode(byte[] data)
    {
        if (data.Length < 5) return null;
        var reader = new EventReader(data);
        var buffer = reader.Byte();
        var first = reader.Word();
        var flags = reader.Word();
        var count = flags & 0x7fff;
        var records = new List<HistoryRecord>();
        try
        {
            while (!reader.End && records.Count < count)
            {
                var time = reader.Timestamp();
                var tag = reader.Byte();
                var a = reader.Word();
                var b = reader.Word();
                var value = reader.Compact();
                var c = reader.Word();
                var detail = reader.Take(reader.Byte());
                var extra = buffer is 1 or 2 ? reader.Take(reader.Byte()) : Array.Empty<byte>();
                records.Add(new(time, tag, a, b, value, c, detail, extra));
            }
        }
        catch (InvalidDataException)
        {
            return new(buffer, first, count, (flags & 0x8000) != 0, records, false);
        }
        return new(buffer, first, count, (flags & 0x8000) != 0, records, reader.End && records.Count == count);
    }
}

internal sealed class EventReader(byte[] data)
{
    private int offset;
    public bool End => offset == data.Length;
    private void Require(int length)
    {
        if (length < 0 || length > data.Length - offset) throw new InvalidDataException("Truncated event data.");
    }
    public byte Byte() { Require(1); return data[offset++]; }
    public ushort Word()
    {
        Require(2);
        var word = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
        offset += 2;
        return word;
    }
    public uint Compact()
    {
        Require(1);
        if (data[offset] is < 1 or > 4) throw new InvalidDataException("Invalid event field size.");
        Require(1 + data[offset]);
        return (uint)CompactIntegerSerializer.Read(data, ref offset, typeof(uint));
    }
    public DateTime? Timestamp()
    {
        Require(4);
        int start = offset;
        offset += 4;
        try { return (DateTime)DateTimeSerializer.Read(data, ref start, DateTimeFormatType.DateTime); }
        catch (InvalidOperationException) { return null; }
    }
    public byte[] Take(int length)
    {
        Require(length);
        offset += length;
        return data[(offset-length)..offset];
    }
}
