using System.Text.Json.Serialization;
using NeoHub.Services.Models;

namespace NeoHub.Api.WebSocket.Models
{
    // Base message for polymorphic deserialization
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(GetFullStateMessage), "get_full_state")]
    [JsonDerivedType(typeof(ArmAwayMessage), "arm_away")]
    [JsonDerivedType(typeof(ArmHomeMessage), "arm_home")]
    [JsonDerivedType(typeof(ArmNightMessage), "arm_night")]
    [JsonDerivedType(typeof(DisarmMessage), "disarm")]
    [JsonDerivedType(typeof(BypassZoneMessage), "bypass_zone")]
    [JsonDerivedType(typeof(SendBannerMessage), "send_banner")]
    [JsonDerivedType(typeof(BuzzerMessage), "buzzer")]
    [JsonDerivedType(typeof(CommandResultMessage), "command_result")]
    [JsonDerivedType(typeof(SetPgmMessage), "set_pgm")]
    [JsonDerivedType(typeof(PanelActivityMessage), "panel_activity")]
    [JsonDerivedType(typeof(DevicesUpdateMessage), "devices_update")]
    [JsonDerivedType(typeof(PgmsUpdateMessage), "pgms_update")]
    [JsonDerivedType(typeof(SetVirtualZoneMessage), "set_virtual_zone")]
    [JsonDerivedType(typeof(VirtualZonesUpdateMessage), "virtual_zones_update")]
    [JsonDerivedType(typeof(FullStateMessage), "full_state")]
    [JsonDerivedType(typeof(PartitionUpdateMessage), "partition_update")]
    [JsonDerivedType(typeof(ZoneUpdateMessage), "zone_update")]
    [JsonDerivedType(typeof(ErrorMessage), "error")]
    public abstract record WebSocketMessage;

    #region Client → Server

    public record GetFullStateMessage : WebSocketMessage;

    public abstract record ArmCommandMessage : WebSocketMessage
    {
        public required string SessionId { get; init; }
        public required byte PartitionNumber { get; init; }
        public string? Code { get; init; }
    }

    public record ArmAwayMessage : ArmCommandMessage;
    public record ArmHomeMessage : ArmCommandMessage;
    public record ArmNightMessage : ArmCommandMessage;
    public record DisarmMessage : ArmCommandMessage;

    public record BypassZoneMessage : WebSocketMessage
    {
        public string? RequestId { get; init; }
        public required string SessionId { get; init; }
        public required byte PartitionNumber { get; init; }
        public required byte ZoneNumber { get; init; }
        /// <summary>true = bypass, false = unbypass</summary>
        public required bool Bypass { get; init; }
        public string? Code { get; init; }
    }

    #endregion

    #region Server → Client Messages

    public abstract record KeypadCommandMessage : WebSocketMessage
    {
        public required string RequestId { get; init; }
        public required string SessionId { get; init; }
        public required int PartitionNumber { get; init; }
        public int Keypad { get; init; } = 1;
        public required int Duration { get; init; }
    }

    public record SendBannerMessage : KeypadCommandMessage
    {
        public string Route { get; init; } = "both";
        public string Line1 { get; init; } = "";
        public string Line2 { get; init; } = "";
    }

    public record BuzzerMessage : KeypadCommandMessage
    {
        public required int Pattern { get; init; }
    }

    public record CommandResultMessage(string RequestId, bool Success, string? Message) : WebSocketMessage;

    public record SetPgmMessage : WebSocketMessage
    {
        public required string RequestId { get; init; }
        public required string SessionId { get; init; }
        public required int PartitionNumber { get; init; }
        public required int Output { get; init; }
        public required int[] Slots { get; init; }
        public required bool On { get; init; }
    }
    public record PanelActivityMessage(string SessionId, NeoHub.Services.PanelActivity Activity) : WebSocketMessage;
    public record DevicesUpdateMessage(string SessionId, NeoHub.Services.DeviceChannel[] Devices,
        NeoHub.Services.PanelDiagnostics? Diagnostics = null) : WebSocketMessage;
    public record PgmsUpdateMessage(string SessionId, NeoHub.Services.PgmChannel[] Pgms) : WebSocketMessage;

    public record SetVirtualZoneMessage : WebSocketMessage
    {
        public required string RequestId { get; init; }
        public required string SessionId { get; init; }
        public required int Slot { get; init; }
        public required int ZoneNumber { get; init; }
        public required int Mask { get; init; }
        public required int Values { get; init; }
    }

    public record VirtualZoneDto(int Slot, int ZoneNumber, string Name, int? Reported, int? LastSent);
    public record VirtualZonesUpdateMessage(string SessionId, VirtualZoneDto[] VirtualZones) : WebSocketMessage;

    public record FullStateMessage : WebSocketMessage
    {
        public string[] Capabilities { get; } = ["bypass_zone", "send_banner", "buzzer", "command_result", "set_virtual_zone", "set_pgm", "devices"];
        public required List<SessionDto> Sessions { get; init; }
    }

    public record PartitionUpdateMessage : WebSocketMessage
    {
        public required string SessionId { get; init; }
        public required byte PartitionNumber { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AlarmMemory { get; init; }
        public required PartitionStatus Status { get; init; }
    }

    public record ZoneUpdateMessage : WebSocketMessage
    {
        public required string SessionId { get; init; }
        public required byte ZoneNumber { get; init; }
        public required bool Open { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? InAlarm { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AlarmMemory { get; init; }
        public required bool Bypassed { get; init; }
    }

    public record ErrorMessage : WebSocketMessage
    {
        public required string Message { get; init; }
    }

    #endregion

    #region DTOs

    public record SessionDto
    {
        public required string SessionId { get; init; }
        public required string Name { get; init; }
        public required List<PartitionDto> Partitions { get; init; }
        public NeoHub.Services.PanelDiagnostics? Diagnostics { get; init; }
        public NeoHub.Services.DeviceChannel[] Devices { get; init; } = [];
        public NeoHub.Services.PgmChannel[] Pgms { get; init; } = [];
        public VirtualZoneDto[] VirtualZones { get; init; } = [];
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]? UnusedZones { get; init; }
        public required List<ZoneDto> Zones { get; init; }
    }

    public record PartitionDto
    {
        public required byte PartitionNumber { get; init; }
        public required string Name { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AlarmMemory { get; init; }
        public required PartitionStatus Status { get; init; }
    }

    public record ZoneDto
    {
        public required byte ZoneNumber { get; init; }
        public required string Name { get; init; }
        public required string DeviceClass { get; init; }
        public required bool Open { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? InAlarm { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AlarmMemory { get; init; }
        public required bool Bypassed { get; init; }
        public required List<byte> Partitions { get; init; }
    }

    #endregion
}