using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

public class PanelControlsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(63)]
    public void WriteSingleSlot(byte flags)
    {
        var m = VirtualZoneWrite.Create(32, (VirtualZoneFlags)flags);
        m.CommandSequence = 7;
        Assert.Equal(new byte[]{9,21,7,1,1,1,32,1,flags}, MessageFactory.SerializeMessage(m));
    }

    [Fact]
    public void AssignmentPairsAreCompactAndMustBeComplete()
    {
        var message = Assert.IsType<VirtualZoneAssignments>(MessageFactory.DeserializeMessage(
            new byte[]{7,0x73,1,2,1,3,1,128,1,4,1,0}));
        Assert.Equal(128,message.Decode()[3]);
        Assert.Equal(0,message.Decode()[4]);
        foreach (var bytes in new byte[][] {[],[1,1,1,2],[1,0,0],[1,2,1,1,1,2,1,1,1,3],[1,1,1,0,1,9]})
            Assert.Throws<InvalidDataException>(() => new VirtualZoneAssignments{Data=bytes}.Decode());
    }

    [Fact]
    public void BannerFieldsFollowNativeStoreOrder()
    {
        var m = KeypadBanner.Create(2,9,0,1,300,2,0,"Hi"u8.ToArray());
        m.CommandSequence = 4;
        Assert.Equal(new byte[]{9,19,4,1,2,2,0,1,1,0,0,1,2,1,44,2,2,72,105},
            MessageFactory.SerializeMessage(m));
    }

    [Fact]
    public void BuzzerUsesCompactTypeAndDuration()
    {
        var m = KeypadBuzzer.Create(1,1,9,1);
        m.CommandSequence = 3;
        Assert.Equal(new byte[]{9,20,3,1,1,1,1,1,9,1,1},MessageFactory.SerializeMessage(m));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeypadBuzzer.Create(1,0,9,1));
        Assert.Throws<ArgumentOutOfRangeException>(() => VirtualZoneWrite.Create(0,0));
        Assert.Throws<ArgumentOutOfRangeException>(() => VirtualZoneWrite.Create(1,(VirtualZoneFlags)64));
    }
    [Fact]
    public void UnknownResponseCodeSurvivesFormatting()
    {
        var code = (DSC.TLink.ITv2.Enumerations.CommandResponseCode)5;
        Assert.Contains("0x05", DSC.TLink.ITv2.Enumerations.CommandResponseCodeExtensions.Description(code));
        Assert.Equal("5", DSC.TLink.Extensions.EnumExtensions.GetMemberDescription(code));
    }

    [Fact]
    public void BannerEchoHasNoCommandSequence()
    {
        var m = KeypadBanner.Create(1,1,0,0,30,2,1,"NEOHUB TEST"u8.ToArray());
        var echo = Assert.IsType<PartitionBannerNotification>(
            MessageFactory.DeserializeMessage(new byte[]{2,0x45}.Concat(m.Data).ToArray()));
        Assert.Equal(m.Data,echo.Data);
    }
    [Fact]
    public void BannerSelectorCanBeOmittedWithoutShiftingFollowingFields()
    {
        var partition = KeypadBanner.Create(1,2,0,0,30,2,1,[65],BannerRoute.PartitionOnly);
        var keypad = KeypadBanner.Create(1,2,0,0,30,2,1,[65],BannerRoute.KeypadOnly);
        Assert.Equal(new byte[]{1,1,0,1,1,0,0,1,30,2,1,65},partition.Data);
        Assert.Equal(new byte[]{0,1,2,1,1,0,0,1,30,2,1,65},keypad.Data);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            KeypadBanner.Create(1,2,0,0,30,2,1,[65],(BannerRoute)99));
    }
}
