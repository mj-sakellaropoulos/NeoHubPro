using System.Buffers.Binary;
using System.Net;
using DSC.TLink.Serialization;

namespace DSC.TLink.DLSProNet;

public enum DlsMode { HS3128, ProNet }

public sealed class DlsConnection
{
    public required IPAddress Address { get; init; }
    public int Port { get; init; } = 3062;
    public required string Account { get; init; }
    public required string AccessCode { get; init; }
    public required string PanelId { get; init; }
    public DlsMode Mode { get; init; }
    internal void Validate()
    {
        if (Port is < 1 or > 65535 || !Enum.IsDefined(Mode)) throw new ArgumentException("Invalid port or protocol.");
        if (PanelId.Length != 12 || !PanelId.All(char.IsAsciiHexDigit)) throw new ArgumentException("Panel ID must be 12 hex digits.");
        if (Account.Length != 4 || !Account.All(char.IsAsciiHexDigit)) throw new ArgumentException("Account must be 4 hex digits.");
        if (AccessCode.Length != 6 || !AccessCode.All(char.IsAsciiHexDigit)) throw new ArgumentException("DLS access code must be 6 hex digits.");
    }
}

public sealed record DlsBufferInfo(byte Buffer, ushort Oldest, ushort Newest, byte? OldestLoop,
    byte? NewestLoop, byte? SavedLoop, ushort? SavedIndex, byte? PercentFull, byte ExtensionLength);

public sealed record DlsEvent(ushort Index, byte? Loop, DateTime? PanelTime, ushort Partition,
    string Code, string Description, string Raw);

public sealed record DlsDownload(DlsBufferInfo Info, IReadOnlyList<DlsEvent> Events, int SlotsRead);

internal static class DlsEvents
{
    internal static DlsBufferInfo ParseInfo(byte id, byte[] data, DlsMode mode)
    {
        ushort Word(int i) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i));
        if (mode == DlsMode.HS3128 && data.Length == 9)
            return new(id, Word(1), Word(4), data[0], data[3], data[6], Word(7), null, 0);
        if (mode == DlsMode.ProNet && data.Length == 6 && data[4] <= 100)
            return new(id, Word(0), Word(2), null, null, null, null, data[4], data[5]);
        throw new InvalidDataException($"Unexpected {mode} buffer metadata ({data.Length} bytes).");
    }

    internal static void ParseNeo(byte[] data, byte loop, int start, int count, List<DlsEvent> events)
    {
        if (data.Length != 8 * count) throw new InvalidDataException($"Expected {count} eight-byte events, got {data.Length} bytes.");
        for (int i = 0; i < count; i++)
        {
            var row = data.AsSpan(8*i,8);
            if (row[0] == 0x3f && row[1..].IndexOfAnyExcept((byte)0xff) < 0) continue;
            // The panel encodes local wall time as seconds from 1970. No client timezone conversion.
            var stamp = new DateTime(1970,1,1).AddSeconds(BinaryPrimitives.ReadUInt32BigEndian(row[1..]));
            int code = (row[5] << 16) | (row[6] << 8) | row[7];
            events.Add(new((ushort)(start+i), loop, stamp, row[0], code.ToString("X6"), NeoEventCatalog.Resolve((uint)code).Description, Convert.ToHexString(row)));
        }
    }

    // The 0x92 record layout uses
    // four packed time bytes, flags, event ID and optional big-endian words.
    internal static void ParseProNet(byte[] data, int start, int count, int extra, List<DlsEvent> events)
    {
        int offset = 0;
        void Need(int n)
        {
            if (n > data.Length-offset) throw new InvalidDataException("Short 0x92 record.");
        }
        ushort Word()
        {
            Need(2);
            var value = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
            offset += 2;
            return value;
        }
        for (int i = 0; i < count; i++)
        {
            int begin = offset;
            Need(7);
            DateTime? time;
            try { time = (DateTime)DateTimeSerializer.Read(data, ref offset, DateTimeFormatType.DateTime); }
            catch (InvalidOperationException) { time = null; }
            byte flags = data[offset++];
            if ((flags & 0xc0) != 0 || (flags & 24) == 24) throw new InvalidDataException("Unknown 0x92 record flags.");
            var code = Word().ToString("X4");
            var fields = new List<string>();
            if ((flags & 1) != 0) fields.Add($"index {Word()}");
            if ((flags & 2) != 0) fields.Add($"ID2 {Word():X4}");
            if ((flags & 4) != 0) fields.Add($"index2 {Word()}");
            ushort partition = 0;
            if ((flags & 8) != 0) { Need(1); partition = data[offset++]; }
            if ((flags & 16) != 0) partition = Word();
            if ((flags & 32) != 0) { Need(extra); offset += extra; }
            events.Add(new((ushort)(start+i), null, time, partition, code, "Event " + code + " " + string.Join(", ", fields),
                Convert.ToHexString(data.AsSpan(begin,offset-begin))));
        }
        if (offset != data.Length) throw new InvalidDataException($"Unexpected {data.Length-offset} extra bytes in 0x92 response.");
    }
}
