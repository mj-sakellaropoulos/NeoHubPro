using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

// Treat these as refresh hints. Memory and bell changes alone do not mean active alarm.
[ITv2Command(ITv2Command.Notification_Partition_Alarm_Memory)]
public record AlarmMemoryChanged : IMessageData { public byte[] Data { get; init; } = []; }

[ITv2Command(ITv2Command.Notification_Partition_Audible_Bell)]
public record AlarmBellChanged : IMessageData { public byte[] Data { get; init; } = []; }

[ITv2Command(ITv2Command.Notification_Entry_Delay)]
public record EntryDelayChanged : IMessageData { public byte[] Data { get; init; } = []; }
