using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages;

// Mode values below are the 0x0F00 wire values.
[ITv2Command(ITv2Command.VirtualKeypad_Control)]
public record KeypadMonitorCommand : CommandMessageBase
{
    [CompactInteger] public int Partition { get; init; }
    [CompactInteger] public int Keypad { get; init; }
    private readonly byte _mode;
    public byte Mode
    {
        get => _mode;
        init => _mode = value <= 2 ? value : throw new ArgumentOutOfRangeException(nameof(Mode));
    }

    // Interpret 0x0502 response codes in the context of 0x0F00.
    internal static string Rejection(byte code) => code switch
    {
        1 => "Virtual keypad is not supported.",
        2 => "Invalid keypad number.",
        3 => "Invalid keypad mode.",
        4 => "Virtual keypad is already active on another session.",
        5 => "Maximum number of active virtual keypads reached.",
        _ => $"Keypad request rejected (0x{code:X2})."
    };
}

// 0x0246 is addressed to a partition, without a keypad number.
[ITv2Command(ITv2Command.Notification_Partition_Buzzer_Type_Extended)]
public record PartitionBuzzerNotification : IMessageData
{
    [CompactInteger] public int Partition { get; init; }
    public byte BuzzerType { get; init; }
    [CompactInteger] public int Duration { get; init; }
}

public abstract record KeypadUpdate : IMessageData
{
    [CompactInteger] public int Partition { get; init; }
    [CompactInteger] public int Keypad { get; init; }
    public byte[] Data { get; init; } = [];
}

[ITv2Command(ITv2Command.VirtualKeypad_Notification_LCD_Update)]
public record KeypadLcd : KeypadUpdate;
[ITv2Command(ITv2Command.VirtualKeypad_Notification_LCD_Cursor)]
public record KeypadCursor : KeypadUpdate;
[ITv2Command(ITv2Command.VirtualKeypad_Notification_LED_Status)]
public record KeypadLed : KeypadUpdate;

// 0F01 is a notification. It has no command sequence byte.
[ITv2Command(ITv2Command.VirtualKeypad_Notification_Key_Pressed)]
public record KeypadKeyPress : IMessageData
{
    [CompactInteger] public int Partition { get; init; }
    [CompactInteger] public int Keypad { get; init; }
    public byte Key { get; init; }

    public static KeypadKeyPress Create(int partition, int keypad, int code, bool held)
    {
        if (code is < 0 or > 21 and not 23) throw new ArgumentOutOfRangeException(nameof(code));
        return new() { Partition = partition, Keypad = keypad, Key = (byte)(code | (held ? 128 : 0)) };
    }

    public override string ToString() => nameof(KeypadKeyPress);
}
