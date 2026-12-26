using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

public class DlsEventTests
{
    [Fact]
    public void BenchCountersAndAlternateMetadataHaveDistinctLayouts()
    {
        Assert.Equal(new DlsBufferInfo(1,543,542,255,0,0,534,null,0),
            DlsEvents.ParseInfo(1, Convert.FromHexString("FF021F00021E000216"), DlsMode.HS3128));
        Assert.Equal(new DlsBufferInfo(2,65535,2,null,null,null,null,95,3),
            DlsEvents.ParseInfo(2,[255,255,0,2,95,3],DlsMode.ProNet));
        Assert.Throws<InvalidDataException>(() => DlsEvents.ParseInfo(1,new byte[8],DlsMode.HS3128));
        Assert.Throws<InvalidDataException>(() => DlsEvents.ParseInfo(1,[0,1,0,2,101,0],DlsMode.ProNet));
    }

    // Fixed HS3128 export samples. Panel-local wall time must survive host timezone changes.
    [Theory]
    [InlineData("006B2D8FA7255262",542,0,"2026-12-24T21:33:27","Downloading Lead In")]
    [InlineData("016B2D819B225133",529,1,"2026-12-24T20:33:31","Integration Lead Out")]
    [InlineData("015A49927B2134E1",294,1,"2018-01-01T01:44:27","[*6] Menu Accessed By User 1")]
    public void BenchRecord(string raw,int index,int partition,string stamp,string description)
    {
        List<DlsEvent> events = [];
        DlsEvents.ParseNeo(Convert.FromHexString(raw),0,index,1,events);
        Assert.Equal(new DlsEvent((ushort)index,0,DateTime.Parse(stamp,System.Globalization.CultureInfo.InvariantCulture),
            (ushort)partition,raw[10..],description,raw),Assert.Single(events));
    }

    [Theory]
    [InlineData(0x010001,1,"Alarm Zone 1")]
    [InlineData(0x010200,512,"Alarm Zone 512")]
    [InlineData(0x010301,null,"Fire Alarm by Interactive")]
    [InlineData(0x010201,null,"Event 0x010201")]
    public void CatalogBoundaries(int code,int? index,string description)
    {
        var entry = NeoEventCatalog.Resolve((uint)code);
        Assert.Equal(index,entry.Index);
        Assert.Equal(description,entry.Description);
    }

    [Fact]
    public void UnknownCodesAreLosslessAndTruncatedRowsFail()
    {
        List<DlsEvent> events = [];
        const string raw = "016B2D819BFFFFFF";
        DlsEvents.ParseNeo(Convert.FromHexString(raw),255,1,1,events);
        Assert.Equal(raw,Assert.Single(events).Raw);
        Assert.Equal("FFFFFF",events[0].Code);
        Assert.Equal("Event 0xFFFFFF",events[0].Description);
        Assert.Throws<InvalidDataException>(()=>DlsEvents.ParseNeo(new byte[7],0,0,1,events));
    }

    [Fact]
    public void AlternateRecordsRespectFlagsExtensionsAndBoundaries()
    {
        List<DlsEvent> events = [];
        var raw = Convert.FromHexString("00000000311234002A0102ABCD");
        DlsEvents.ParseProNet(raw,12,1,2,events);
        var row = Assert.Single(events);
        Assert.Equal(258,row.Partition);
        Assert.Equal("1234",row.Code);
        Assert.Contains("index 42",row.Description);
        Assert.Equal(Convert.ToHexString(raw),row.Raw);
        Assert.Throws<InvalidDataException>(()=>DlsEvents.ParseProNet(raw[..^1],12,1,2,[]));
        Assert.Throws<InvalidDataException>(()=>DlsEvents.ParseProNet(raw,12,1,1,[]));
        raw[4]=24;
        Assert.Throws<InvalidDataException>(()=>DlsEvents.ParseProNet(raw,12,1,2,[]));
    }
}
