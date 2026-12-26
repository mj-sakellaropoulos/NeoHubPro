using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

public class LiveEventTests
{
    [Fact]
    public void Itv2RequestSelectorsAndPackedTime()
    {
        void Check(IMessageData message,string hex) =>
            Assert.Equal(Convert.FromHexString(hex),MessageFactory.SerializeMessage(message).ToArray());
        Check(new EventBufferInfoRequest {CommandSequence=9,BufferId=2},"01000902");
        Check(new SingleEventRequest {CommandSequence=9,EventIndex=42},"0102092A");
        Check(new EventsByNumber {CommandSequence=9,BufferId=1,EventNumber=513,Count=50},"0101090102010032");
        Check(new EventsByTime {CommandSequence=9,BufferId=1,PanelTime=new(2026,12,9,15,56,33),Count=10},"010609017F10B589000A");
    }

    [Fact]
    public void NotificationSeparatesTypeModifierAndObject()
    {
        var live=new EventBufferNotification {Data=[1,8,3,0x25,0xA1,0x23]}.Decode();
        Assert.NotNull(live);
        Assert.Equal(8u,live.Partition);
        Assert.Equal(0x25u,live.Type);
        Assert.Equal(10u,live.Modifier);
        Assert.Equal(0x123u,live.ObjectIndex);
        Assert.Equal(0xA123,live.EventCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("000101")]
    [InlineData("010103FF")]
    [InlineData("0101010100")]
    [InlineData("0101050000000000")]
    public void MalformedNotification(string raw) =>
        Assert.Null(new EventBufferNotification {Data=Convert.FromHexString(raw)}.Decode());

    [Fact]
    public void SingleAndSummaryRejectShortOrAmbiguousFields()
    {
        Assert.Equal(new BufferSummary(1,511,2,90,3),new EventBufferInfoResponse {Data=[1,1,255,0,2,90,3]}.Decode());
        Assert.Null(new EventBufferInfoResponse {Data=[1,1,255,0,2,101,3]}.Decode());
        var raw=Convert.FromHexString("017F10B5890325526202021E0102AB");
        var row=new SingleEventResponse {Data=raw}.Decode();
        Assert.NotNull(row);
        Assert.Equal(0x255262u,row.Code);
        Assert.Equal(542u,row.Number);
        Assert.Equal(2u,row.Partition);
        Assert.Equal(new byte[]{171},row.Extra);
        Assert.Null(new SingleEventResponse {Data=raw[..^2]}.Decode());
    }

    [Fact]
    public void RangeRequiresEntireRecordAndNoTrailingBytes()
    {
        var raw=Convert.FromHexString("01020180017F10B589AA00010002012A000302ABCD01EF");
        var page=EventRangeResponse.Decode(raw)!;
        Assert.True(page.Last && page.Complete);
        Assert.Equal(513,page.FirstNumber);
        var row=Assert.Single(page.Records);
        Assert.Equal(new DateTime(2026,12,9,15,56,33),row.PanelTime);
        Assert.Equal(42u,row.Value);
        Assert.Equal(new byte[]{171,205},row.Detail);
        Assert.Equal(new byte[]{239},row.Extension);
        for(int i=0;i<raw.Length;i++) Assert.False(EventRangeResponse.Decode(raw[..i])?.Complete==true);
        Assert.False(EventRangeResponse.Decode([..raw,0])!.Complete);
        Assert.False(EventRangeResponse.Decode([1,0,1,0,0])!.Last);
    }
}
