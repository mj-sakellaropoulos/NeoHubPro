using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

public class LongPacketTests
{
    private readonly LongPacketReassembler _rx = new();

    private static ITv2Packet Frame(byte sender, byte receiver, byte total, byte remaining, byte[] bytes)
    {
        List<byte> frame = [sender, receiver, 6, 0x22, total, remaining, ..bytes];
        ITv2Framing.AddFraming(frame);
        ReadOnlySpan<byte> body = frame.ToArray();
        ITv2Framing.RemoveFraming(ref body);
        return new(body[0], body[1], MessageFactory.DeserializeMessage(body[2..]));
    }

    [Fact]
    public async Task SurfacePartitionReplyCompletesOriginalReceiver()
    {
        byte[] payload = [0x47, 0x38, 1, 1, 1, 96, 4, ..new byte[384]];
        payload[7] = 1;
        payload[7 + 95 * 4] = 128;
        using var receiver = MessageReceiver.CreateCommandReceiver(102, 1,
            ITv2Command.Configuration_Read_Access_Code_Partition_Assignment);
        Assert.True(receiver.TryReceive(new(110, 102, new SimpleAck())));
        Assert.Null(_rx.Accept(Frame(111, 102, 2, 1, payload[..242]), 0));
        Assert.False(receiver.IsCompleted);
        var packet = _rx.Accept(Frame(112, 102, 2, 0, payload[242..]), 101)!.Value;
        Assert.Equal(102, packet.ReceiverSequence);
        Assert.True(receiver.TryReceive(packet));
        Assert.True(receiver.IsCompleted);
        var response = Assert.IsType<AccessCodePartitionAssignmentReadResponse>(
            await receiver.Result(CancellationToken.None));
        Assert.Equal(96, response.AccessCodeCount);
        Assert.Equal(4, response.DataWidth);
        Assert.Equal(new byte[] {1}, response.PartitionAssignments[0]);
        Assert.Equal(new byte[] {8}, response.PartitionAssignments[95]);
    }

    [Fact]
    public void ZoneAndAttributeResponsesCanInterleaveWithAcksAndDuplicates()
    {
        byte[] zones = [8, 17, 1, 1, 1, 128, 2, ..new byte[256]];
        zones[^2] = 1;
        byte[] attrs = [0x47, 0x37, 1, 1, 1, 250, 1, ..new byte[250]];
        var first = Frame(48, 47, 2, 1, zones[..242]);
        Assert.Null(_rx.Accept(first, 0));
        Assert.Null(_rx.Accept(Frame(73, 70, 2, 1, attrs[..242]), 1));
        Assert.Null(_rx.Accept(first, 2));
        var ack = new ITv2Packet(74, 70, new SimpleAck());
        Assert.Equal(ack, _rx.Accept(ack, 3));
        var a = _rx.Accept(Frame(74, 70, 2, 0, attrs[242..]), 4);
        Assert.Equal(250, Assert.IsType<AccessCodeAttributeReadResponse>(a!.Value.Message).Attributes.Length);
        var z = _rx.Accept(Frame(49, 47, 2, 0, zones[242..]), 5);
        Assert.Equal(ModuleZoneStatus.ZoneStatusEnum.Open,
            Assert.IsType<ModuleZoneStatus>(z!.Value.Message).DecodeZones(128).Last().Flags);
    }

    [Fact]
    public void CountdownSupportsThreeChunksAndSequenceWrap()
    {
        Assert.Null(_rx.Accept(Frame(254, 3, 3, 2, [0x47, 0x38]), 0));
        Assert.Null(_rx.Accept(Frame(255, 3, 3, 1, [1, 1, 1]), 1));
        var result = _rx.Accept(Frame(0, 3, 3, 0, [1, 1, 1]), 2);
        Assert.IsType<AccessCodePartitionAssignmentReadResponse>(result!.Value.Message);
    }

    [Theory]
    [InlineData(3, 0, 1)]
    [InlineData(2, 0, 1)]
    [InlineData(3, 1, 15000)]
    public void RejectsMissingChangedOrExpiredFragments(int total, int remaining, long time)
    {
        Assert.Null(_rx.Accept(Frame(1, 1, 3, 2, [8, 17]), 0));
        Assert.Throws<InvalidDataException>(() =>
            _rx.Accept(Frame(2, 1, (byte)total, (byte)remaining, [1]), time));
        Assert.Throws<InvalidDataException>(() => _rx.Accept(Frame(3, 1, 3, 0, [1]), time));
    }

    [Fact]
    public void RejectsTruncatedMasksAndNestedWrappers()
    {
        foreach (byte[] header in new byte[][] { [0x47, 0x38, 1, 1, 1, 96, 4], [6, 0x22] })
        {
            Assert.Null(_rx.Accept(Frame(1, 1, 2, 1, header), 0));
            Assert.Throws<InvalidDataException>(() => _rx.Accept(Frame(2, 1, 2, 0, [1]), 1));
        }
    }
}
