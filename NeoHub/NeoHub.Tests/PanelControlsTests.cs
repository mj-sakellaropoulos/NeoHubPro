using NeoHub.Services.PanelConfiguration;
using Microsoft.Extensions.Logging.Abstractions;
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

    [Fact]
    public void ConfigurationCachingIsOptIn()
    {
        Assert.False(new NeoHub.Services.Settings.ApplicationSettings().CachePanelConfiguration);
    }

    [Fact]
    public async Task PanelCacheOnlyReusesSelectedSectionsAndCanBeInvalidated()
    {
        var config = new PanelConfigurationState(new PanelCapabilities {
            MaxZones=8,MaxPartitions=1,MaxUsers=0,MaxFOBs=0,MaxOutputs=0,MaxProxTags=0 });
        var path = Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        var request = new SectionRead { SectionAddress = [201,1] };
        int reads = 0;
        Task<SectionReadResponse?> Read(SectionRead r,CancellationToken ct)
        {
            reads++;
            return Task.FromResult<SectionReadResponse?>(new SectionReadResponse { SectionAddress=r.SectionAddress,SectionData=[1] });
        }
        try
        {
            var first = new PanelConfigurationSnapshot(path,NullLogger.Instance);
            await first.Wrap(config.ZoneAssignments,Read)(request,default);
            first.Save();
            var second = new PanelConfigurationSnapshot(path,NullLogger.Instance);
            second.Load();
            await second.Wrap(config.ZoneAssignments,Read)(request,default);
            Assert.NotNull(second.ReusedAt);
            Assert.Equal(1,reads);
            await second.Wrap(config.ZoneDefinitions,Read)(request,default);
            Assert.Equal(2,reads);
            second.Invalidate();
            Assert.False(File.Exists(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RestartedCacheIsBoundToIntegrationCapabilitiesAndFreshness()
    {
        var root=Directory.CreateTempSubdirectory("neohub-cache-");
        try
        {
            var config=new PanelConfigurationState(new PanelCapabilities {
                MaxZones=128, MaxPartitions=8, MaxUsers=1000, MaxFOBs=0, MaxOutputs=0, MaxProxTags=0 });
            int reads=0;
            Task<SectionReadResponse?> Read(SectionRead request,CancellationToken ct) =>
                Task.FromResult<SectionReadResponse?>(new SectionReadResponse {
                    SectionAddress=request.SectionAddress,SectionData=[(byte)++reads] });
            async Task<byte> Pull(string id,int zones=128,int partitions=8)
            {
                var path=PanelConfigurationSnapshot.FileName(root.FullName,id,zones,partitions);
                var snapshot=new PanelConfigurationSnapshot(path,NullLogger.Instance);
                snapshot.Load();
                var reply=await snapshot.Wrap(config.ZoneAssignments,Read)(
                    new SectionRead {SectionAddress=[201,1]},default);
                snapshot.Save();
                return reply!.SectionData![0];
            }
            Assert.Equal(1,await Pull("A"));
            Assert.Equal(2,await Pull("B"));
            Assert.Equal(3,await Pull("A",64));
            Assert.Equal(4,await Pull("A",128,4));
            Assert.Equal(1,await Pull("A"));
            var file=PanelConfigurationSnapshot.FileName(root.FullName,"A",128,8);
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            json["Created"]=DateTime.UtcNow.AddDays(-1);
            File.WriteAllText(file,json.ToJsonString());
            Assert.Equal(5,await Pull("A"));
            File.WriteAllText(file,"{");
            Assert.Equal(6,await Pull("A"));
            Assert.Equal(2,await Pull("B"));
        }
        finally { root.Delete(true); }
    }
}
