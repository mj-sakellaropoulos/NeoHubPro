using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

public class KeypadTests
{
    [Fact]
    public void EmulatorBannerUsesLittleEndianPairsWithinThePartitionPayload()
    {
        Assert.Equal("010100010400000105020441004200", Convert.ToHexString(KeypadBanner.ForEmulator(1, "AB").Data));
        Assert.Equal(32, KeypadBanner.ForEmulator(1, new string('X', 16)).Data[^33]);
        Assert.Throws<ArgumentException>(() => KeypadBanner.ForEmulator(1, new string('X', 17)));
        Assert.Throws<ArgumentException>(() => KeypadBanner.ForEmulator(1, "A\0B"));
        Assert.Throws<ArgumentException>(() => KeypadBanner.ForEmulator(1, "é"));
    }

    [Theory]
    [InlineData(20, false, true)]
    [InlineData(21, false, true)]
    [InlineData(20, true, false)]
    [InlineData(1, false, false)]
    [InlineData(12, true, false)]
    public void OnlySequencedArrowClicksCanReplaceAck(int key, bool held, bool completes)
    {
        using var receiver = MessageReceiver.CreateNotificationReceiver(42, KeypadKeyPress.Create(1, 1, key, held));
        var click = new PartitionBuzzerNotification { Partition = 1, BuzzerType = 9, Duration = 0 };
        Assert.False(receiver.TryReceive(new ITv2Packet(5, 41, click)));
        Assert.False(receiver.TryReceive(new ITv2Packet(6, 42, click with { Partition = 2 })));
        Assert.False(receiver.TryReceive(new ITv2Packet(7, 42, click with { BuzzerType = 10 })));
        Assert.False(receiver.TryReceive(new ITv2Packet(8, 42, click with { Duration = 1 })));
        Assert.False(receiver.IsCompleted);
        Assert.False(receiver.TryReceive(new ITv2Packet(9, 42, click)));
        Assert.Equal(completes, receiver.IsCompleted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ControlHasSequenceAndCompactIndices(byte mode)
    {
        var command = new KeypadMonitorCommand { CommandSequence = 7, Partition = 2, Keypad = 1, Mode = mode };
        Assert.Equal(new byte[] { 15, 0, 7, 1, 2, 1, 1, mode }, MessageFactory.SerializeMessage(command));
    }

    [Fact]
    public void RejectsUnknownMode() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new KeypadMonitorCommand { Mode = 3 });

    [Theory]
    [InlineData(5, false, 5)]
    [InlineData(10, true, 138)]
    [InlineData(15, true, 143)]
    [InlineData(21, false, 21)]
    public void KeyNotificationUsesCompactIndicesWithoutSequence(int code, bool held, byte expected)
    {
        var press = KeypadKeyPress.Create(2, 1, code, held);
        Assert.Equal(new byte[] {15, 1, 1, 2, 1, 1, expected}, MessageFactory.SerializeMessage(press));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeypadKeyPress.Create(1, 1, 22, false));
    }

    [Theory]
    [InlineData(1, "not supported")]
    [InlineData(2, "Invalid keypad number")]
    [InlineData(3, "Invalid keypad mode")]
    [InlineData(4, "another session")]
    [InlineData(5, "Maximum number")]
    [InlineData(99, "0x63")]
    public void UsesKeypadResponseMeanings(byte code, string expected) =>
        Assert.Contains(expected, KeypadMonitorCommand.Rejection(code));

    [Theory]
    [InlineData(2, typeof(KeypadLcd))]
    [InlineData(3, typeof(KeypadCursor))]
    [InlineData(4, typeof(KeypadLed))]
    public void RouteByCommand(byte id, Type type)
    {
        var m = MessageFactory.DeserializeMessage(new byte[] { 15, id, 1, 3, 1, 1, 2, 0 });
        Assert.IsType(type, m);
        var u = (KeypadUpdate)m;
        Assert.Equal(3, u.Partition);
        Assert.Equal(1, u.Keypad);
        Assert.Equal(new byte[] {2,0}, u.Data);
    }
}
