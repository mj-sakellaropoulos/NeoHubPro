using System.Text;
using System.Text.Json;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services;
using NeoHub.Services.Models;
using NeoHub.Services.PanelConfiguration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace NeoHub.Tests;

public class InventoryExportTests
{
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(32, 0, false)]
    [InlineData(64, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, 8, false)]
    public async Task InitialInventoryChecksAllPartitions(int first, int second, bool allowed)
    {
        var session = new SessionState { SessionId = "fixture", MaxPartitions = 3 };
        var mediator = OfflineProxy.For<IMediator>((_, args) =>
        {
            var command = (CommandRequestMessage)((SessionCommand)args[0]!).MessageData;
            var status = (ModulePartitionStatus)command.Request;
            Assert.Contains(status.Partition, new[] { 1, 2, 4 });
            if (status.Partition == 2)
                return Task.FromResult(new SessionResponse { PanelResponseCode = 0x14 });
            return Task.FromResult(new SessionResponse
            {
                Success = true,
                MessageData = status with { PartitionStatus = status.Partition == 4
                    ? new byte[] { (byte)first, (byte)second } : new byte[] { 0, 0 } }
            });
        });
        Assert.Equal(allowed, await DeviceInventory.CanScanAsync(session, mediator, default));
    }

    [Fact]
    public void LastVerifiedRosterRestoresOnlyMembershipForTheSamePanel()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            SessionState New(string id) => new() { SessionId = id, MaxPartitions = 8, MaxZones = 128 };
            var source = New("fixture");
            source.Zones[12] = new ZoneState { ZoneNumber = 12, Partitions = [1, 3], InAlarm = true };
            ZoneRoster.Save(folder.FullName, source, NullLogger.Instance);
            var next = New("fixture");
            ZoneRoster.Restore(folder.FullName, next, NullLogger.Instance);
            var zone = Assert.Single(next.Zones).Value;
            Assert.Equal(new byte[] { 1, 3 }, zone.Partitions);
            Assert.Null(zone.InAlarm);
            Assert.Null(next.UnusedZones);
            var other = New("other");
            ZoneRoster.Restore(folder.FullName, other, NullLogger.Instance);
            Assert.Empty(other.Zones);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void JsonPreservesDataAndCsvQuotesLabels()
    {
        object[] rows = [new { ZoneNumber = 3, Label = "  =1, \"A\"\r\nB", Value = (string?)null }];
        using var json = JsonDocument.Parse(TableExport.Encode(rows, false));
        Assert.Equal(3, json.RootElement[0].GetProperty("zone_number").GetInt32());
        Assert.Equal("  =1, \"A\"\r\nB", json.RootElement[0].GetProperty("label").GetString());
        Assert.Equal("\uFEFFzone_number,label,value\r\n3,\"'  =1, \"\"A\"\"\r\nB\",\r\n",
            Encoding.UTF8.GetString(TableExport.Encode(rows, true)));
    }
}
