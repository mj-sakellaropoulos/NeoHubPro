using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

[ITv2Command(ITv2Command.ModuleControl_Command_Output)]
public record CommandOutput : CommandMessageBase
{
    [CompactInteger] public int Partition { get; init; }
    [CompactInteger] public int Output { get; init; }
    // 0 toggles, 1 activates, 2 deactivates. Never use toggle for set-state.
    public byte Activation { get; init; }
    [BCDString] public string AccessCode { get; init; } = "";
    public override string ToString() => $"CommandOutput P{Partition} output {Output} action {Activation}";
}

[ITv2Command(ITv2Command.Notification_Command_Output_Activation_Extended)]
public record CommandOutputReport : IMessageData
{
    [LeadingLengthArray] public byte[] Partitions { get; init; } = [];
    [CompactInteger] public int Output { get; init; }
    public byte Status { get; init; }
}
