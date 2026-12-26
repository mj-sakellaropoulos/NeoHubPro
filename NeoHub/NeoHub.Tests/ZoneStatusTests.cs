using DSC.TLink.ITv2.Messages;
using Xunit;
using Flags = DSC.TLink.ITv2.Messages.ModuleZoneStatus.ZoneStatusEnum;

namespace NeoHub.Tests;

public class ZoneStatusTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(128)]
    [InlineData(248)]
    public void RequestsCoverEveryZoneOnce(int count)
    {
        var requests = ModuleZoneStatus.StatusRequests(count).ToArray();
        Assert.Single(requests);
        Assert.Equal(Enumerable.Range(1, count), requests.SelectMany(request =>
            Enumerable.Range(request.ZoneStart, request.ZoneCount)));
    }

    [Theory]
    [InlineData(1, 128, 2)]
    [InlineData(9, 3, 2)]
    [InlineData(9, 3, 1)]
    public void ReadsOneFlagPerZone(int start, int count, byte size)
    {
        var data = new Flags[count * size];
        if (size == 2) data[1] = Flags.Tamper;
        data[size] = Flags.Open;
        data[(count - 1) * size] = Flags.Bypass;
        var response = new ModuleZoneStatus { ZoneStart = start, ZoneCount = count,
            StatusSizeInBytes = size, ZoneStatusBytes = data };
        var zones = response.DecodeZones(128).ToArray();
        Assert.Equal(count, zones.Length);
        Assert.Equal(Flags.Secure, zones[0].Flags);
        Assert.Equal(((byte)(start + 1), Flags.Open), zones[1]);
        Assert.Equal(((byte)(start + count - 1), Flags.Bypass), zones[^1]);
    }

    [Theory]
    [InlineData(1, 2, 3)]
    [InlineData(1, 2, 5)]
    [InlineData(0, 1, 2)]
    [InlineData(128, 1, 2)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 3, 6)]
    public void RejectsInvalidRecords(int start, byte size, int length)
    {
        var response = new ModuleZoneStatus { ZoneStart = start, ZoneCount = 2,
            StatusSizeInBytes = size, ZoneStatusBytes = new Flags[length] };
        Assert.Throws<InvalidDataException>(() => response.DecodeZones(128).ToArray());
    }
}
