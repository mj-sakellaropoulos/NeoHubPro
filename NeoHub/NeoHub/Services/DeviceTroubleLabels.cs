using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services;

internal static class DeviceTroubleLabels
{
    // Addresses in [804][000] and [903][000] use different slot ranges.
    // Resolve generic keypad reports only if the inventory has a unique match.
    public static EnrolledDevice? Resolve(InventorySnapshot inventory, TroubleEntry entry)
    {
        if (entry.Slot == 0) return null;
        var device = entry.Category.Device;
        if (device == 2 && !inventory.Complete) return null;
        var matches = inventory.Devices.Where(d =>
            (d.Slot == entry.Slot && Matches(d, device)) ||
            (d.IntegratedHost is { } host && host.Slot == entry.Slot && Matches(host, device)))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool Matches(EnrolledDevice d, int device) =>
        (d.Section, d.Address - d.Slot + 1) switch
        {
            (804, 1) => device == 1,
            (804, 521) => device == 6,
            (804, 551) => device is 3 or 35 or 36 or 40,
            (804, 601) => device is 4 or 37,
            (804, 701) => device is 2 or 32 or 33,
            (903, 1) => device is 2 or 24 or 39,
            (903, 101) => device == 18,
            (903, 201) => device == 22,
            (903, 301) => device == 17,
            (903, 461) => device == 19,
            (903, 501) => device == 20,
            (903, 521) => device == 21,
            (903, 551) => device == 30,
            (903, 601) => device == 29,
            _ => false
        };

    public static string Device(int device) => device switch
    {
        0 => "System", 1 => "Zone", 2 => "Keypad", 3 or 35 or 36 or 40 => "Siren",
        4 or 37 => "Wireless key", 5 or 38 => "Proximity tag", 6 => "Wireless repeater",
        7 => "Audio station", 16 => "AML module", 17 => "I/O expander", 18 => "Zone expander",
        19 => "Wireless transceiver", 20 => "Power supply", 21 => "High-current output",
        22 => "Output expander", 23 => "Printer", 24 or 39 => "Wired keypad",
        25 => "Audio verification", 28 => "Communicator", 29 => "Corbus repeater",
        30 => "3 A power supply", 32 or 33 => "Wireless keypad", 34 => "Wireless PGM",
        _ => $"Device 0x{device:X2}"
    };

    public static string Reason(int code) => code switch
    {
        0 => "No trouble", 1 or 129 => "Tamper", 2 => "Fault", 3 or 134 => "Low battery",
        4 => "Delinquency", 5 => "Communication failure", 6 => "Receiver trouble",
        7 => "Receivers unavailable", 8 => "Receiver supervision", 9 or 132 => "AC trouble",
        10 => "Low sensitivity", 11 => "Internal fault", 12 => "RF device not networked",
        13 => "Masked", 14 => "Power unit failure", 15 => "Overcurrent",
        32 => "System trouble", 33 => "Service required", 34 => "Communication trouble",
        48 => "Bell trouble", 53 => "RF interference", 55 => "Fire trouble", 56 => "CO trouble",
        57 => "Ground fault", 58 => "Output fault", 59 => "Telephone line trouble",
        60 => "Printer offline", 63 => "Time and date", 64 => "Configuration trouble",
        65 => "Warm start", 66 => "USB / Wi-Fi trouble", 67 => "Critical shutdown",
        80 => "SIM locked", 85 => "Cellular trouble", 96 => "Ethernet trouble",
        128 => "Supervision loss", 135 => "Battery missing", 136 => "Charger fault",
        138 => "Low bus voltage", 139 => "Bus fault", 140 => "Auxiliary power",
        141 => "Firmware upgrade fault", 142 => "Default code", 143 => "Duplicate code",
        144 => "Gas trouble", 145 => "Heat trouble", 146 => "Freeze trouble",
        147 => "Probe trouble", 148 => "Smoke trouble", 149 => "SIM failure",
        150 => "Battery disconnected", 151 => "Low radio signal", 152 => "Cellular network",
        153 => "Remote server", 154 => "Low input voltage", 155 => "Output low",
        156 => "Battery 2 low voltage", 157 => "Battery 2 missing", 158 => "Auxiliary power 2",
        159 => "Limit exceeded", 160 => "Zone limit exceeded", 161 => "Partition limit exceeded",
        _ => $"Trouble 0x{code:X2}"
    };
}
