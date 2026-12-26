using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

public class DeviceTroubleTests
{
    [Fact]
    public void SummaryRequestIncludesSystemSelectorInsideStatusEnvelope()
    {
        var request = new CommandRequestMessage { CommandSequence = 59, Request = SystemTroubleSummary.Request() };
        Assert.Equal(new byte[] { 8, 0, 59, 8, 0x22, 1, 0, 1, 1, 0 }, MessageFactory.SerializeMessage(request));
    }

    [Fact]
    public async Task EnvelopeRejectionCompletesOnlyTheMatchingStatusRequest()
    {
        using var receiver = new CommandRequestReceiver(232, 59, ITv2Command.ModuleStatus_System_Trouble_Status_New,
            typeof(SystemTroubleSummary), _ => { });
        var error = new CommandError { NackCommand = ITv2Command.ModuleStatus_Command_Request,
            NackCode = ITv2NackCode.InvalidCommandLength };
        Assert.False(receiver.TryReceive(new ITv2Packet(18, 231, error)));
        Assert.False(receiver.IsCompleted);
        Assert.True(receiver.TryReceive(new ITv2Packet(19, 232, error)));
        Assert.True(receiver.IsCompleted);
        Assert.Same(error, await receiver.Result(default));
    }

    [Fact]
    public void SummaryUsesCountedGroupsAndDeduplicatesCategories()
    {
        var summary = Assert.IsType<SystemTroubleSummary>(MessageFactory.DeserializeMessage(
            new byte[] { 8, 0x22, 1, 1, 3, 1, 3, 1, 3, 1, 4, 1, 24, 1, 1, 128 }));
        Assert.Equal(new[] { new TroubleCategory(1,3), new TroubleCategory(1,4),
            new TroubleCategory(24,128) }, summary.Decode());
        Assert.Empty(new SystemTroubleSummary { Data = [1,0,1,1,0] }.Decode());
        Assert.Throws<InvalidDataException>(() => new SystemTroubleSummary { Data = [1,1,2,1,3] }.Decode());
    }

    [Fact]
    public void DetailSelectorIsTwoBytesAndBitmapStartsAtSlotOne()
    {
        var request = new DeviceTroubleDetail { Device = 24, Trouble = 128 };
        Assert.Equal(new byte[] { 8, 0x17, 24, 128 }, MessageFactory.SerializeMessage(request));
        var detail = request with { Bitmap = [0x81, 2] };
        Assert.Equal(new[] { 1, 8, 10 }, detail.Decode(new(24,128)).Select(e => e.Slot));
        Assert.Throws<InvalidDataException>(() => detail.Decode(new(24,129)).ToArray());
    }

    [Fact]
    public void LiveReportsKeepMemoryDistinctAndRejectTruncatedRecords()
    {
        var report = new DeviceTroubleChanges { Data = [1,1,1,3,2,1,1,1, 1,24,1,128,1,1,2] };
        var changes = report.Decode();
        Assert.Equal(new TroubleEntry(new(1,3),257,TroubleCondition.Active), changes[0]);
        Assert.Equal(new TroubleEntry(new(24,128),1,TroubleCondition.Memory), changes[1]);
        Assert.Throws<InvalidDataException>(() => (report with { Data = report.Data[..^1] }).Decode());
    }
}
