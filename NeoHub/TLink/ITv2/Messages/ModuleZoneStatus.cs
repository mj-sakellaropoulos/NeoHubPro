using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;


namespace DSC.TLink.ITv2.Messages
{
    [ITv2Command(ITv2Command.ModuleStatus_Zone_Status)]
    public record ModuleZoneStatus : IMessageData
    {
        [CompactInteger]
        public int ZoneStart { get; init; }
        [CompactInteger]
        public int ZoneCount { get; init; }
        public byte StatusSizeInBytes { get; init; }
        public ZoneStatusEnum[] ZoneStatusBytes { get; init; } = Array.Empty<ZoneStatusEnum>();

        // Pro panels can return two bytes per zone across multiple 0x0622 frames.
        public static IEnumerable<ModuleZoneStatus> StatusRequests(int maxZones)
        {
            if (maxZones > 0)
                yield return new ModuleZoneStatus { ZoneStart = 1, ZoneCount = maxZones };
        }

        public IEnumerable<(byte Number, ZoneStatusEnum Flags)> DecodeZones(int maxZones)
        {
            if (StatusSizeInBytes is not (1 or 2) || ZoneStart < 1 || ZoneCount < 1 ||
                (long)ZoneStart + ZoneCount - 1 > Math.Min(maxZones, byte.MaxValue) ||
                ZoneStatusBytes.Length != (long)ZoneCount * StatusSizeInBytes)
                throw new InvalidDataException("Invalid zone status range, record size or payload length.");

            // The second byte in Pro records has no confirmed interpretation.
            for (int i = 0; i < ZoneCount; i++)
                yield return ((byte)(ZoneStart + i), ZoneStatusBytes[i * StatusSizeInBytes]);
        }

        [Flags]
        public enum ZoneStatusEnum : byte
        {
            Secure = 0x00,
            Open = 0x01,
            Tamper = 0x02,
            Fault = 0x04,
            LowBattery = 0x08,
            Delinquency = 0x10,
            Alarm = 0x20,
            AlarmMemory = 0x40,
            Bypass = 0x80
        }
    }
}
