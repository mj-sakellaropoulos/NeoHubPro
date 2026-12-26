using NeoHub.Services.PanelConfiguration;
using DSC.TLink.ITv2.Messages;
using NeoHub.Components.Pages;
using NeoHub.Services;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class PanelControlsTests
{
    [Fact]
    public void ChangingAssignmentsInvalidatesSentStatus()
    {
        var state = new VirtualZoneState();
        state.Assign(1, 42);
        state.Record(1, 42, VirtualZoneFlags.Open);
        Assert.Equal(VirtualZoneFlags.Open, state.LastSent(1));
        state.Assign(1, 43);
        state.Record(1, 42, VirtualZoneFlags.Tamper);
        Assert.Null(state.LastSent(1));
        Assert.Equal(43, state.Mapping(1));
        Assert.Null(state.Mapping(2));
    }

    [Fact]
    public void RejectUnexpectedSectionData()
    {
        var r = new SectionReadResponse { SectionAddress = [560, 2], SectionData = [128] };
        Assert.Equal(128, PanelControlsService.DecodeMapping(r, 2, 128));
        Assert.Throws<InvalidDataException>(() => PanelControlsService.DecodeMapping(r, 3, 128));
        Assert.Throws<InvalidDataException>(() => PanelControlsService.DecodeMapping(r, 2, 64));
        r.SectionData = [0, 10];
        Assert.Equal(10, PanelControlsService.DecodeMapping(r, 2, 128));
        Assert.Equal(new byte[] { 0, 10 }, PanelControlsService.EncodeMapping(10, 2));
        Assert.Equal(new byte[] { 10 }, PanelControlsService.EncodeMapping(10, 1));
        r.SectionData = [0, 0];
        Assert.Equal(0, PanelControlsService.DecodeMapping(r, 2, 128));
        r.SectionData = [1, 0];
        Assert.Throws<InvalidDataException>(() => PanelControlsService.DecodeMapping(r, 2, 128));
        r.SectionData = [0, 0, 1];
        Assert.Throws<InvalidDataException>(() => PanelControlsService.DecodeMapping(r, 2, 128));
    }

    [Fact]
    public void BannerUsesUtf8AndFixedControl()
    {
        var data = KeypadOutputs.Compose(1,1,BannerRoute.Both,"Café","Second").Data;
        Assert.Equal(new byte[]{1,1,1,1,1,4,0,0,1,5,2,23},data[..12]);
        Assert.Equal("Café".PadRight(16)+"Second",System.Text.Encoding.UTF8.GetString(data[12..]));
        Assert.Equal(0,KeypadOutputs.Compose(1,1,BannerRoute.PartitionOnly,"A","").Data[2]);
        Assert.Throws<ArgumentException>(() => KeypadOutputs.Compose(1,1,BannerRoute.Both,"",""));
        Assert.Throws<ArgumentException>(() => KeypadOutputs.Compose(1,1,BannerRoute.Both,new string('a',17),""));
    }

    [Fact]
    public void ReportedStatusOverridesSentFlagsOnlyForReportedFields()
    {
        var zone = new ZoneState { IsLowBattery = true, IsTampered = true };
        var sent = VirtualZoneFlags.Masked | VirtualZoneFlags.AcTrouble | VirtualZoneFlags.Open;
        Assert.Equal(VirtualZoneFlags.Masked | VirtualZoneFlags.AcTrouble | VirtualZoneFlags.LowBattery |
            VirtualZoneFlags.Tamper, VirtualZones.Values(zone,sent));
    }
}
