using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;

namespace DSC.TLink.ITv2;

// Owned by one receive pump. HS3128: 06 22, total, remaining, chunk.
// Only the first chunk includes the original two-byte command.
internal sealed class LongPacketReassembler
{
    private const int MaxBytes = 65535;
    private const int MaxStreams = 8;
    private readonly Dictionary<byte, Assembly> _streams = new();

    private sealed class Assembly(byte total, long started)
    {
        internal readonly byte Total = total;
        internal readonly long Started = started;
        internal readonly List<byte> Bytes = new();
        internal byte Expected = (byte)(total - 1);
        internal byte LastSender;
        internal int LastOffset;
    }

    // Physical frames are already validated and individually acknowledged.
    // Never dispatch an incomplete wrapper to a receiver or notification handler.
    internal ITv2Packet? Accept(ITv2Packet packet, long now)
    {
        if (_streams.Count != 0)
            foreach (var entry in _streams)
                if (now - entry.Value.Started >= 15000)
                    _streams.Remove(entry.Key);

        if (packet.Message is not DefaultMessage
            { Command: ITv2Command.Connection_Encapsulated_Command_for_Long_Packets } wrapper)
            return packet;

        var key = packet.ReceiverSequence;
        var data = wrapper.Data;
        if (data.Length < 3 || data[0] < 2 || data[1] >= data[0])
        {
            _streams.Remove(key);
            throw new InvalidDataException("Invalid long packet header.");
        }

        byte total = data[0], remaining = data[1];
        var chunk = data.AsSpan(2);
        if (!_streams.TryGetValue(key, out var state))
        {
            if (remaining != total - 1 || _streams.Count >= MaxStreams)
                throw new InvalidDataException("Orphan long packet fragment or stream limit exceeded.");
            _streams[key] = state = new Assembly(total, now);
        }
        else if (state.Total == total && remaining == state.Expected + 1 &&
                 packet.SenderSequence == state.LastSender &&
                 chunk.SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(state.Bytes)[state.LastOffset..]))
        {
            return null; // Retransmission of the most recent physical frame.
        }

        if (state.Total != total || remaining != state.Expected ||
            chunk.Length > MaxBytes - state.Bytes.Count ||
            (state.Bytes.Count != 0 && packet.SenderSequence == state.LastSender))
        {
            _streams.Remove(key);
            throw new InvalidDataException("Inconsistent, out-of-order or oversized long packet.");
        }
        state.LastSender = packet.SenderSequence;
        state.LastOffset = state.Bytes.Count;
        state.Bytes.AddRange(chunk);
        if (remaining != 0)
        {
            state.Expected--;
            return null;
        }

        _streams.Remove(key);
        var bytes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(state.Bytes);
        if (bytes.Length < 2 || (bytes[0] == 0x06 && bytes[1] == 0x22))
            throw new InvalidDataException("Invalid nested long packet.");
        var message = MessageFactory.DeserializeMessage(bytes);
        if (message is DefaultMessage { DeserializationError: not null })
            throw new InvalidDataException("Unable to decode reassembled message.");
        // Reject truncated records before a user read can interpret missing masks as zero.
        if (message is AccessCodePartitionAssignmentReadResponse p &&
            (p.DataWidth == 0 || p.AccessCodeCount <= 0 ||
             (long)p.AccessCodeCount * p.DataWidth != p.PartitionBitmask.Length))
            throw new InvalidDataException("Invalid partition assignment payload length.");
        return packet with { Message = message };
    }
}
