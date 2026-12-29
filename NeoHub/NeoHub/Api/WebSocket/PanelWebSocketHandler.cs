using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DSC.TLink.ITv2.MediatR;
using NeoHub.Api.WebSocket.Models;
using NeoHub.Services;
using NeoHub.Services.Models;
using DSC.TLink.ITv2.Messages;

namespace NeoHub.Api.WebSocket
{
    /// <summary>
    /// Manages WebSocket connections for Home Assistant integration.
    /// Pushes partition and zone updates in real-time.
    /// </summary>
    public class PanelWebSocketHandler
    {
        private readonly IPanelStateService _panelState;
        private readonly IPanelCommandService _commandService;
        private readonly IPanelOutputService _outputs;
        private readonly Func<IEnumerable<string>> _activeSessions;
        private readonly ISessionMonitor _sessionMonitor;
        private readonly ILogger<PanelWebSocketHandler> _logger;
        private readonly ConcurrentDictionary<System.Net.WebSockets.WebSocket, SemaphoreSlim> _connectedClients = new();

        public PanelWebSocketHandler(
            IPanelStateService panelState,
            IPanelCommandService commandService,
            IITv2SessionManager sessionManager,
            ISessionMonitor sessionMonitor,
            ILogger<PanelWebSocketHandler> logger, IPanelOutputService outputs)
            : this(panelState, commandService, sessionManager.GetActiveSessions, sessionMonitor, logger, outputs) { }

        internal PanelWebSocketHandler(
            IPanelStateService panelState, IPanelCommandService commandService,
            Func<IEnumerable<string>> activeSessions, ISessionMonitor sessionMonitor,
            ILogger<PanelWebSocketHandler> logger, IPanelOutputService outputs)
        {
            _panelState = panelState;
            _commandService = commandService;
            _outputs = outputs;
            _activeSessions = activeSessions;
            _sessionMonitor = sessionMonitor;
            _logger = logger;

            _logger.LogInformation("PanelWebSocketHandler initialized. Subscribed to state change events.");

            _sessionMonitor.SessionsChanged += OnSessionsChanged;
            _panelState.PartitionStateChanged += OnPartitionChanged;
            _panelState.ZoneStateChanged += OnZoneChanged;
            _panelState.ActivityReceived += (id, activity) =>
                _ = BroadcastMessageAsync(new PanelActivityMessage(id, activity));
            _panelState.DevicesChanged += id =>
            {
                var panel = _panelState.GetSession(id);
                _ = BroadcastMessageAsync(new DevicesUpdateMessage(id, DeviceChannel.Snapshot(panel), PanelDiagnostics.Snapshot(panel)));
            };
            _panelState.PgmsChanged += id => _ = BroadcastMessageAsync(new PgmsUpdateMessage(id, Pgms(id)));
            _panelState.VirtualZonesChanged += OnVirtualZonesChanged;
            _panelState.ConfigurationComplete += OnConfigurationComplete;
        }

        public async Task HandleConnectionAsync(HttpContext context)
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                _logger.LogWarning("Rejected non-WebSocket request to /api/ws from {RemoteIp}", 
                    context.Connection.RemoteIpAddress);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var webSocket = await context.WebSockets.AcceptWebSocketAsync();
            var clientId = Guid.NewGuid().ToString("N")[..8];
            _connectedClients.TryAdd(webSocket, new SemaphoreSlim(1, 1));
            
            _logger.LogInformation("WebSocket client {ClientId} connected from {RemoteIp}. Total clients: {Count}",
                clientId, context.Connection.RemoteIpAddress, _connectedClients.Count);

            try
            {
                await ReceiveMessagesAsync(webSocket, clientId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WebSocket client {ClientId} error", clientId);
            }
            finally
            {
                _connectedClients.TryRemove(webSocket, out _);
                _logger.LogInformation("WebSocket client {ClientId} disconnected. Total clients: {Count}",
                    clientId, _connectedClients.Count);
                
                if (webSocket.State == WebSocketState.Open)
                    await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
            }
        }

        private async Task ReceiveMessagesAsync(System.Net.WebSockets.WebSocket webSocket, string clientId)
        {
            var buffer = new byte[4096];
            var segment = new ArraySegment<byte>(buffer);

            try
            {
                while (webSocket.State == WebSocketState.Open)
                {
                    var result = await webSocket.ReceiveAsync(segment, CancellationToken.None);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _logger.LogDebug("Client {ClientId} sent close frame", clientId);
                        await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by client", CancellationToken.None);
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        await ProcessMessageAsync(webSocket, json, clientId);
                    }
                }
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
            {
                // Client disconnected abruptly (network drop, browser close, etc.)
                // This is normal behavior, not an error
                _logger.LogDebug("Client {ClientId} disconnected without close handshake", clientId);
            }
        }

        private async Task ProcessMessageAsync(System.Net.WebSockets.WebSocket webSocket, string json, string clientId)
        {
            try
            {
                var message = JsonSerializer.Deserialize<WebSocketMessage>(json, _jsonOptions);
                
                if (message == null)
                {
                    _logger.LogWarning("Client {ClientId} sent null message", clientId);
                    await SendErrorAsync(webSocket, "Invalid message", clientId);
                    return;
                }

                _logger.LogDebug("Client {ClientId} request: {MessageType}", clientId, message.GetType().Name);

                switch (message)
                {
                    case GetFullStateMessage:
                        await SendFullStateAsync(webSocket, clientId);
                        break;

                    case ArmAwayMessage armAway:
                        await HandleArmCommandAsync(webSocket, armAway, DSC.TLink.ITv2.Enumerations.ArmingMode.AwayArm, clientId);
                        break;

                    case ArmHomeMessage armHome:
                        await HandleArmCommandAsync(webSocket, armHome, DSC.TLink.ITv2.Enumerations.ArmingMode.StayArm, clientId);
                        break;

                    case ArmNightMessage armNight:
                        await HandleArmCommandAsync(webSocket, armNight, DSC.TLink.ITv2.Enumerations.ArmingMode.NightArm, clientId);
                        break;

                    case DisarmMessage disarm:
                        await HandleDisarmCommandAsync(webSocket, disarm, clientId);
                        break;

                    case SetPgmMessage pgm:
                        await ReplyAsync(webSocket, pgm.RequestId, () =>
                            _panelState.GetSession(pgm.SessionId) is { } current
                                ? _outputs.SetPgmAsync(current, pgm.PartitionNumber, pgm.Output, pgm.Slots, pgm.On)
                                : Task.FromResult(PanelCommandResult.Error("Panel unavailable.")), clientId);
                        break;

                    case SetVirtualZoneMessage zone:
                        await ReplyAsync(webSocket, zone.RequestId, () =>
                            _panelState.GetSession(zone.SessionId) is { } panel
                                ? _outputs.UpdateZoneAsync(panel, zone.Slot, zone.ZoneNumber, zone.Mask, zone.Values)
                                : Task.FromResult(PanelCommandResult.Error("Panel unavailable.")), clientId);
                        break;

                    case KeypadCommandMessage keypad:
                        await ReplyAsync(webSocket, keypad.RequestId, () => SendKeypadAsync(keypad), clientId);
                        break;

                    case BypassZoneMessage bypass when bypass.RequestId != null:
                        await ReplyAsync(webSocket, bypass.RequestId, () => BypassAsync(bypass), clientId);
                        break;

                    case BypassZoneMessage bypassZone:
                        await HandleBypassZoneCommandAsync(webSocket, bypassZone, clientId);
                        break;

                    default:
                        _logger.LogWarning("Client {ClientId} sent unknown message type: {MessageType}", clientId, message.GetType().Name);
                        await SendErrorAsync(webSocket, $"Unknown message type: {message.GetType().Name}", clientId);
                        break;
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning("Client {ClientId} sent invalid JSON", clientId);
                await SendErrorAsync(webSocket, $"Invalid JSON: {ex.Message}", clientId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing message from client {ClientId}", clientId);
                await SendErrorAsync(webSocket, $"Processing error: {ex.Message}", clientId);
            }
        }

        private async Task SendFullStateAsync(System.Net.WebSockets.WebSocket webSocket, string clientId)
        {
            var sessions = _activeSessions()
                .Where(sessionId => !string.IsNullOrWhiteSpace(sessionId))
                .Select(sessionId =>
                {
                    var partitions = _panelState.GetPartitions(sessionId);
                    var zones = _panelState.GetZones(sessionId);

                    return new SessionDto
                    {
                        SessionId = sessionId,
                        Name = sessionId,
                        UnusedZones = _panelState.GetSession(sessionId)?.UnusedZones,
                        Diagnostics = PanelDiagnostics.Snapshot(_panelState.GetSession(sessionId)),
                        Devices = DeviceChannel.Snapshot(_panelState.GetSession(sessionId)),
                        Pgms = Pgms(sessionId),
                        VirtualZones = VirtualZones(sessionId),
                        Partitions = partitions
                            .Select(kvp => new PartitionDto
                            {
                                PartitionNumber = kvp.Key,
                                Name = kvp.Value.DisplayName,
                                AlarmMemory = kvp.Value.AlarmMemory,
                                Status = kvp.Value.EffectiveStatus
                            })
                            .ToList(),
                        Zones = zones
                            .Select(kvp => new ZoneDto
                            {
                                ZoneNumber = kvp.Key,
                                Name = kvp.Value.DisplayName,
                                DeviceClass = DetermineDeviceClass(kvp.Value),
                                Open = kvp.Value.IsOpen,
                                InAlarm = kvp.Value.InAlarm,
                                AlarmMemory = kvp.Value.AlarmMemory,
                                Bypassed = kvp.Value.IsBypassed,
                                Partitions = kvp.Value.Partitions
                            })
                            .ToList()
                    };
                })
                .ToList();

            _logger.LogDebug(
                "Client {ClientId} → full_state: {SessionCount} sessions, {PartitionCount} partitions, {ZoneCount} zones",
                clientId,
                sessions.Count,
                sessions.Sum(s => s.Partitions.Count),
                sessions.Sum(s => s.Zones.Count));

            var message = new FullStateMessage { Sessions = sessions };
            await SendMessageAsync(webSocket, message, clientId);
        }

        private async Task HandleArmCommandAsync(
            System.Net.WebSockets.WebSocket webSocket, 
            ArmCommandMessage command, 
            DSC.TLink.ITv2.Enumerations.ArmingMode mode, 
            string clientId)
        {
            _logger.LogInformation("Client {ClientId} → {Command}: Session={SessionId}, Partition={Partition}",
                clientId, command.GetType().Name, command.SessionId, command.PartitionNumber);

            var result = await _commandService.ArmAsync(command.SessionId, command.PartitionNumber, mode, command.Code);

            if (!result.Success)
            {
                await SendErrorAsync(webSocket, result.ErrorMessage ?? "Command failed", clientId);
            }
        }

        private async Task HandleDisarmCommandAsync(
            System.Net.WebSockets.WebSocket webSocket, 
            DisarmMessage command, 
            string clientId)
        {
            _logger.LogInformation("Client {ClientId} → {Command}: Session={SessionId}, Partition={Partition}",
                clientId, command.GetType().Name, command.SessionId, command.PartitionNumber);

            var result = await _commandService.DisarmAsync(command.SessionId, command.PartitionNumber, command.Code);

            if (!result.Success)
            {
                await SendErrorAsync(webSocket, result.ErrorMessage ?? "Command failed", clientId);
            }
        }

        private async Task ReplyAsync(System.Net.WebSockets.WebSocket socket, string id,
            Func<Task<PanelCommandResult>> execute, string clientId)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
            {
                await SendErrorAsync(socket, "Invalid request ID.", clientId);
                return;
            }
            PanelCommandResult result;
            try { result = await execute(); }
            catch (ArgumentException) { result = PanelCommandResult.Error("Invalid command parameters."); }
            catch (Exception ex)
            {
                _logger.LogWarning("Panel command interrupted: {Reason}", ex.GetType().Name);
                result = PanelCommandResult.Error("Command unconfirmed. Check panel state before retrying.");
            }
            await SendMessageAsync(socket, new CommandResultMessage(id, result.Success, result.ErrorMessage), clientId);
        }

        private async Task<PanelCommandResult> BypassAsync(BypassZoneMessage command)
        {
            var panel = _panelState.GetSession(command.SessionId);
            if (panel is not { IsInitialized: true, ConnectionPhase: ConnectionPhase.Connected })
                return PanelCommandResult.Error("Panel is not ready.");
            var zone = _panelState.GetZone(command.SessionId, command.ZoneNumber);
            if (zone == null || !zone.Partitions.Contains(command.PartitionNumber) ||
                _panelState.GetPartition(command.SessionId, command.PartitionNumber) == null)
                return PanelCommandResult.Error("Zone is not assigned to this partition.");
            if (!panel.ConfigLock.Wait(0)) return PanelCommandResult.Error("Panel busy.");
            try
            {
                if (panel.IsInProgrammingMode) return PanelCommandResult.Error("Exit programming mode first.");
                return await _commandService.BypassZoneAsync(command.SessionId, command.PartitionNumber,
                    command.ZoneNumber, command.Bypass, command.Code);
            }
            finally { panel.ConfigLock.Release(); }
        }

        private async Task<PanelCommandResult> SendKeypadAsync(KeypadCommandMessage command)
        {
            var panel = _panelState.GetSession(command.SessionId);
            if (panel == null || command.PartitionNumber is < 1 or > 32 ||
                _panelState.GetPartition(command.SessionId, (byte)command.PartitionNumber) == null)
                return PanelCommandResult.Error("Unknown panel or partition.");
            if (command.Keypad is < 1 or > 32 || command.Duration is < 0 or > 255)
                return PanelCommandResult.Error("Invalid keypad or duration.");
            CommandMessageBase data = command switch
            {
                SendBannerMessage banner => KeypadBanner.FromLines(command.PartitionNumber, command.Keypad,
                    banner.Route switch
                    {
                        "both" => BannerRoute.Both,
                        "partition" => BannerRoute.PartitionOnly,
                        "keypad" => BannerRoute.KeypadOnly,
                        _ => throw new ArgumentException()
                    }, banner.Line1 ?? "", banner.Line2 ?? "", command.Duration),
                BuzzerMessage tone when tone.Pattern == 0 || tone.Duration > 0 =>
                    KeypadBuzzer.Create(command.PartitionNumber, command.Keypad, tone.Pattern,
                        tone.Pattern == 0 ? 0 : tone.Duration),
                _ => throw new ArgumentException()
            };
            return await _outputs.SendKeypadAsync(panel, data);
        }

        private async Task HandleBypassZoneCommandAsync(
            System.Net.WebSockets.WebSocket webSocket,
            BypassZoneMessage command,
            string clientId)
        {
            _logger.LogInformation(
                "Client {ClientId} → bypass_zone: Session={SessionId}, Partition={Partition}, Zone={Zone}, Bypass={Bypass}",
                clientId, command.SessionId, command.PartitionNumber, command.ZoneNumber, command.Bypass);

            var result = await _commandService.BypassZoneAsync(
                command.SessionId, command.PartitionNumber, command.ZoneNumber, command.Bypass, command.Code);

            if (!result.Success)
            {
                await SendErrorAsync(webSocket, result.ErrorMessage ?? "Bypass command failed", clientId);
            }
        }

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
        };

        private async Task SendMessageAsync(System.Net.WebSockets.WebSocket webSocket, WebSocketMessage message, string clientId)
        {
            if (webSocket.State != WebSocketState.Open)
            {
                _logger.LogTrace("Skipping send to client {ClientId} (state: {State})", clientId, webSocket.State);
                return;
            }

            // Serialize as the base type so the [JsonPolymorphic] discriminator is emitted
            var json = JsonSerializer.Serialize<WebSocketMessage>(message, _jsonOptions);

            _logger.LogTrace("Client {ClientId} → {MessageType}: {Json}", clientId, message.GetType().Name, json);

            var maxByteCount = Encoding.UTF8.GetMaxByteCount(json.Length);
            var rentedBuffer = ArrayPool<byte>.Shared.Rent(maxByteCount);
            try
            {
                var byteCount = Encoding.UTF8.GetBytes(json, 0, json.Length, rentedBuffer, 0);
                // A state notification can arrive during a command acknowledgement.
                if (!_connectedClients.TryGetValue(webSocket, out var writer)) return;
                await writer.WaitAsync();
                try
                {
                    if (webSocket.State == WebSocketState.Open)
                        await webSocket.SendAsync(new ArraySegment<byte>(rentedBuffer, 0, byteCount),
                            WebSocketMessageType.Text, true, CancellationToken.None);
                }
                finally { writer.Release(); }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rentedBuffer);
            }
        }

        private async Task SendErrorAsync(System.Net.WebSockets.WebSocket webSocket, string errorMessage, string clientId)
        {
            _logger.LogWarning("Client {ClientId} → error: {Message}", clientId, errorMessage);
            await SendMessageAsync(webSocket, new ErrorMessage { Message = errorMessage }, clientId);
        }

        #region Event Handlers (broadcast to all clients)

        private void OnSessionsChanged()
        {
            _logger.LogDebug("Session list changed, broadcasting full_state to {Count} clients", 
                _connectedClients.Keys.Count(c => c.State == WebSocketState.Open));
            _ = BroadcastFullStateAsync();
        }

        private void OnConfigurationComplete(object? sender, ConfigurationCompleteEventArgs e)
        {
            _logger.LogInformation("Configuration complete for session {SessionId}, broadcasting full_state to {Count} clients",
                e.SessionId, _connectedClients.Keys.Count(c => c.State == WebSocketState.Open));
            _ = BroadcastFullStateAsync();
        }

        private void OnPartitionChanged(object? sender, PartitionStateChangedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.SessionId))
            {
                _logger.LogWarning("Ignoring partition update with empty sessionId");
                return;
            }

            _logger.LogDebug("Broadcasting partition_update: Session={SessionId}, Partition={Partition}, Status={Status}",
                e.SessionId, e.Partition.PartitionNumber, e.Partition.EffectiveStatus);

            var message = new PartitionUpdateMessage
            {
                SessionId = e.SessionId,
                PartitionNumber = e.Partition.PartitionNumber,
                AlarmMemory = e.Partition.AlarmMemory,
                Status = e.Partition.EffectiveStatus
            };

            _ = BroadcastMessageAsync(message);
        }

        private PgmChannel[] Pgms(string id) => _panelState.GetSession(id) is { } panel
            ? panel.Pgms.Channels(panel.MaxPartitions) : [];

        private VirtualZoneDto[] VirtualZones(string id)
        {
            var panel = _panelState.GetSession(id);
            if (panel == null) return [];
            return panel.VirtualZones.Active().Select(mapping =>
            {
                var zone = _panelState.GetZone(id, (byte)mapping.Zone);
                return new VirtualZoneDto(mapping.Slot, mapping.Zone, zone?.DisplayName ?? $"Zone {mapping.Zone}",
                    (int?)VirtualZoneState.Reported(zone), (int?)mapping.Sent);
            }).ToArray();
        }

        private void OnVirtualZonesChanged(string id) =>
            _ = BroadcastMessageAsync(new VirtualZonesUpdateMessage(id, VirtualZones(id)));

        private void OnZoneChanged(object? sender, ZoneStateChangedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.SessionId))
            {
                _logger.LogWarning("Ignoring zone update with empty sessionId");
                return;
            }

            _logger.LogDebug("Broadcasting zone_update: Session={SessionId}, Zone={Zone}, Open={Open}, Bypassed={Bypassed}",
                e.SessionId, e.Zone.ZoneNumber, e.Zone.IsOpen, e.Zone.IsBypassed);

            var message = new ZoneUpdateMessage
            {
                SessionId = e.SessionId,
                ZoneNumber = e.Zone.ZoneNumber,
                Open = e.Zone.IsOpen,
                InAlarm = e.Zone.InAlarm,
                AlarmMemory = e.Zone.AlarmMemory,
                Bypassed = e.Zone.IsBypassed
            };

            _ = BroadcastMessageAsync(message);
            if (_panelState.GetSession(e.SessionId)?.VirtualZones.Active().Any(m => m.Zone == e.Zone.ZoneNumber) == true)
                OnVirtualZonesChanged(e.SessionId);
        }

        private async Task BroadcastFullStateAsync()
        {
            var openClients = _connectedClients.Keys.Where(c => c.State == WebSocketState.Open).ToList();
            _logger.LogTrace("Broadcasting full_state to {Count} clients", openClients.Count);

            foreach (var client in openClients)
            {
                try
                {
                    await SendFullStateAsync(client, "broadcast");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error broadcasting full state to client");
                }
            }
        }

        private async Task BroadcastMessageAsync(WebSocketMessage message)
        {
            var openClients = _connectedClients.Keys.Where(c => c.State == WebSocketState.Open).ToList();
            _logger.LogTrace("Broadcasting {MessageType} to {Count} clients", message.GetType().Name, openClients.Count);

            foreach (var client in openClients)
            {
                try
                {
                    await SendMessageAsync(client, message, "broadcast");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error broadcasting {MessageType} to client", message.GetType().Name);
                }
            }
        }

        #endregion

        #region Helpers

        private static string DetermineDeviceClass(Services.Models.ZoneState zone)
        {
            // TODO: Zone type configuration
            return "door";
        }

        #endregion
    }
}