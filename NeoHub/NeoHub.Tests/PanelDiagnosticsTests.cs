using DSC.TLink.ITv2.Messages;
using NeoHub.Services;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class PanelDiagnosticsTests
{
    [Fact]
    public void LabelOnlyNotificationsDoNotCreateEditableUsers()
    {
        var list = new PanelUserListState();
        Assert.Null(list.Label(1));
        list.SetLabel(1, "  Example  ");
        Assert.Equal("Example", list.Label(1));
        Assert.Empty(list.Users);
        Assert.Null(list.Label(2));
        list.SetLabel(1, " ");
        Assert.Equal("", list.Label(1));
    }

    [Theory]
    [InlineData(0x215206, "disarm", false)]
    [InlineData(0x225206, "arm", false)]
    [InlineData(0x010304, "fire", true)]
    [InlineData(0x010305, "medical", true)]
    [InlineData(0x010306, "panic", true)]
    [InlineData(0x020306, "panic_restore", false)]
    public void KeyActionsAreExplicitAndRestoresAreNotAlarms(int code, string action, bool alarm)
    {
        var result = PanelActivity.Decode(new(2, (uint)code), DateTime.UtcNow)!;
        Assert.Equal(action, result.WirelessKeyAction);
        Assert.Equal(2u, result.Partition);
        Assert.Equal(alarm, result.AlarmSource != null);
        Assert.Null(result.ZoneNumber);
    }

    [Fact]
    public void AlarmSourceIsRetainedOnlyWithinItsSession()
    {
        var panel = new SessionState { SessionId = "fixture" };
        var now = DateTime.UtcNow;
        var alarm = PanelActivity.Decode(new(1, 0x01000A), now)!;
        Assert.Equal(10, alarm.ZoneNumber);
        Assert.Null(alarm.WirelessKeyAction);
        panel.PublishActivity(alarm);
        panel.PublishActivity(PanelActivity.Decode(new(1, 0x215206), now)!);
        Assert.Equal(alarm, PanelDiagnostics.Snapshot(panel)!.LastAlarm);
        Assert.Null(PanelActivity.Decode(new(1, 0x02000A), now));
        Assert.Null(PanelActivity.Decode(new(1, 0x0103FB), now));
        Assert.Null(PanelDiagnostics.Snapshot(new SessionState { SessionId = "fixture" })!.LastAlarm);
    }

    [Fact]
    public void DiagnosticsExcludeMemoryRestoresAndStaleActivity()
    {
        var panel = new SessionState { SessionId = "fixture" };
        var now = DateTime.UtcNow;
        panel.Health.Apply([new(new(0, 9), 0, TroubleCondition.Active),
            new(new(0, 48), 0, TroubleCondition.Memory)], now);
        var data = PanelDiagnostics.Snapshot(panel)!;
        Assert.False(data.HealthComplete);
        Assert.Equal(9, Assert.Single(data.ActiveTroubles).Code);
        panel.Health.Current = panel.Health.Current with { Error = "timeout", Attempt = now.AddSeconds(1) };
        Assert.Empty(PanelDiagnostics.Snapshot(panel)!.ActiveTroubles);
        panel.Health.Apply([new(new(0, 9), 0, TroubleCondition.Restored)], now.AddSeconds(2));
        Assert.Empty(PanelDiagnostics.Snapshot(panel)!.ActiveTroubles);
    }
}
