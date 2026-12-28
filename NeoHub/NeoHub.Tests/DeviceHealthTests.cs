using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class DeviceHealthTests
{
    [Theory]
    [InlineData("65002A8014060101", "101-0042", "0614802A", "PG9945")]
    [InlineData("9600016057050201", "150-0001", "05576001", null)]
    [InlineData("3201FF9FB1010301", "306-8191", "01B19FFF", null)]
    [InlineData("65002A8015060101", "101-0042", "0615802A", null)]
    public void PowerGInformationIsSeparateFromIdentity(string record, string id, string code, string? model)
    {
        var item = new EnrolledDevice(804, 1, "Wireless zone", 1, record);
        var panel = new SessionState { SessionId = "fixture" };
        panel.Inventory = new() { Completed = DateTime.UtcNow, Devices = [item] };
        var channel = Assert.Single(DeviceChannel.Snapshot(panel));
        Assert.Equal(item.Id, channel.DeviceId);
        Assert.Equal(id, channel.PowerGId);
        Assert.Equal(code, channel.PowerGLabelCode);
        Assert.Equal(model, channel.DeviceModel);
        Assert.Null((item with { Section = 903 }).PowerG);
        Assert.Null((item with { Record = "1122" }).PowerG);
    }

    [Fact]
    public void IdentityFollowsRecordAndRejectsAmbiguity()
    {
        var first = EnrolledDevice.Decode(903, 1, "Keypad", 1, [1, 2, 3, 4])!;
        var moved = EnrolledDevice.Decode(903, 2, "Keypad", 2, [1, 2, 3, 4])!;
        Assert.Equal(first.Id, moved.Id);
        Assert.NotEqual(first.Id, EnrolledDevice.Decode(903, 1, "Keypad", 1, [1, 2, 3, 5])!.Id);
        Assert.Null(EnrolledDevice.Decode(804, 1, "Wireless zone", 1, new byte[8]));
        Assert.Null(EnrolledDevice.Decode(903, 1, "Keypad", 1, [255, 255, 255, 255]));
        var panel = new SessionState { SessionId = "fixture" };
        panel.Inventory = new() { Completed = DateTime.UtcNow, Devices = [first, moved] };
        Assert.Empty(DeviceChannel.Snapshot(panel));
    }

    [Fact]
    public void IntegratedHostFollowsEnrollmentAndKeepsItsOwnTroubleSlot()
    {
        var keypad = new EnrolledDevice(903, 2, "Keypad", 2, "11223344");
        var host = new EnrolledDevice(903, 461, "HSM2HOST", 1, keypad.Record);
        var sensor = new EnrolledDevice(804, 10, "Wireless zone", 10, "1122334455667788");
        List<EnrolledDevice> rows = [host, sensor, keypad];
        DeviceInventory.CombineHost(rows);
        var panel = new SessionState { SessionId = "fixture" };
        panel.Inventory = new() { Completed = DateTime.UtcNow, Devices = rows.ToArray() };
        panel.Health.Apply([new(new(19, 129), 1, TroubleCondition.Active)], DateTime.UtcNow);
        var devices = DeviceChannel.Snapshot(panel);
        Assert.Equal(2, devices.Length);
        var physical = devices.Single(d => d.DeviceId == keypad.Id);
        Assert.Equal(461, physical.IntegratedHostAddress);
        Assert.True(physical.Tamper);
        Assert.Equal(keypad.Id, devices.Single(d => d.DeviceId == sensor.Id).ParentDeviceId);

        rows = [host, keypad, keypad with { Slot = 3, Address = 3 }];
        DeviceInventory.CombineHost(rows);
        Assert.Equal(3, rows.Count);
        rows = [host, keypad with { Record = "01234567" }];
        DeviceInventory.CombineHost(rows);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void ConfirmedTroubleAndIncompleteReadsStayDistinct()
    {
        var panel = new SessionState { SessionId = "fixture" };
        panel.Inventory = new() { Completed = DateTime.UtcNow, Devices = [new(903, 1, "Keypad", 1, "11223344")] };
        Assert.Null(Assert.Single(DeviceChannel.Snapshot(panel)).Trouble);
        panel.Health.Apply([new(new(24, 129), 1, TroubleCondition.Active)], DateTime.UtcNow);
        var device = Assert.Single(DeviceChannel.Snapshot(panel));
        Assert.True(device.Tamper);
        Assert.True(device.Trouble);
        Assert.Null(device.SupervisionLoss);
        panel.Health.Apply([new(new(24, 129), 1, TroubleCondition.Restored)], DateTime.UtcNow);
        Assert.Empty(Assert.Single(DeviceChannel.Snapshot(panel)).ActiveTroubles);
    }

    [Fact]
    public void GenericKeypadDoesNotChooseBetweenTwoBuses()
    {
        var wired = new EnrolledDevice(903,1,"Keypad",1,"");
        var wireless = new EnrolledDevice(804,701,"Wireless keypad",1,"");
        var snapshot = new InventorySnapshot { Completed = DateTime.UtcNow, Devices = [wired,wireless] };
        var entry = new TroubleEntry(new(2,1),1,TroubleCondition.Active);
        Assert.Null(DeviceTroubleLabels.Resolve(snapshot, entry));
        Assert.Equal(wired, DeviceTroubleLabels.Resolve(snapshot, entry with { Category = new(24,129) }));
        Assert.Equal(wireless, DeviceTroubleLabels.Resolve(snapshot, entry with { Category = new(32,3) }));
    }

    [Fact]
    public async Task RestoreDuringReadWinsAndRejectedDetailsRemainUnresolved()
    {
        var panel = new SessionState { SessionId = "fixture" };
        var mediator = OfflineProxy.For<IMediator>((_, args) =>
        {
            var request = (CommandRequestMessage)((SessionCommand)args[0]!).MessageData;
            if (request.Request is SystemTroubleSummary)
                return Task.FromResult(new SessionResponse { Success = true,
                    MessageData = new SystemTroubleSummary { Data = [1,1,2,1,3,1,4] } });
            var detail = (DeviceTroubleDetail)request.Request;
            if (detail.Trouble == 4) return Task.FromResult(new SessionResponse { Success = false });
            panel.Health.Apply([new(new(1,3),1,TroubleCondition.Restored)], DateTime.UtcNow);
            return Task.FromResult(new SessionResponse { Success = true, MessageData = detail with { Bitmap = [3] } });
        });
        await panel.Health.ReadAsync(panel, mediator, NullLogger.Instance, default);
        var health = panel.Health.Current;
        Assert.True(health.Incomplete);
        Assert.Equal(new TroubleCategory(1,4), Assert.Single(health.Missing));
        Assert.Equal(TroubleCondition.Restored, health.Observations.Single(o => o.Entry.Slot == 1).Entry.Condition);
        Assert.Equal(TroubleCondition.Active, health.Observations.Single(o => o.Entry.Slot == 2).Entry.Condition);
    }
}
