using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Logging;

namespace DSC.TLink.ITv2.MediatR
{
    /// <summary>
    /// Unified mediator that handles both outbound commands (from Blazor UI) 
    /// and publishes inbound notifications (from panel).
    /// Registered as singleton - uses SessionManager for routing.
    /// </summary>
    internal class SessionMediator : IRequestHandler<SessionCommand, SessionResponse>
    {
        private readonly IMediator _mediator;
        private readonly IITv2SessionManager _sessionManager;
        private readonly ILogger<SessionMediator> _logger;

        public SessionMediator(
            IMediator mediator,
            IITv2SessionManager sessionManager,
            ILogger<SessionMediator> logger)
        {
            _mediator = mediator;
            _sessionManager = sessionManager;
            _logger = logger;
        }

        #region Command Handling (Outbound from Blazor UI)

        public async Task<SessionResponse> Handle(
            SessionCommand request,
            CancellationToken cancellationToken)
        {
            var session = _sessionManager.GetSession(request.SessionID);
            if (session == null)
            {
                _logger.LogWarning("Command failed - session not found");
                return new SessionResponse
                {
                    Success = false,
                    ErrorCode = TLinkErrorCode.SessionNotFound,
                    ErrorMessage = $"Session {request.SessionID} not found"
                };
            }

            try
            {
                var result = await session.SendAsync(request.MessageData, cancellationToken);

                if (result.IsFailure)
                {
                    return new SessionResponse
                    {
                        Success = false,
                        ErrorCode = result.Error!.Value.Code,
                        ErrorMessage = result.Error.Value.Message
                    };
                }

                string RequestName() => request.MessageData is SectionRead read
                    ? $"SectionRead {string.Concat(read.SectionAddress.Select(n => $"[{n:D3}]"))} count={read.Count} index={read.Index}"
                    : request.MessageData.GetType().Name;

                if (request.MessageData is (CommandRequestMessage or KeypadMonitorCommand or VirtualZoneWrite or KeypadBanner or KeypadBuzzer or SectionWrite or SectionRead or EventBufferInfoRequest or SingleEventRequest or EventsByNumber or EventsByTime or EventReportingRead or EventReportingWrite) && result.Value is CommandError nack)
                {
                    var message = $"{RequestName()} rejected ({nack.NackCode}).";
                    if (request.MessageData is SectionRead) _logger.LogWarning("{Rejection}", message);
                    return new SessionResponse { Success = false, ErrorMessage = message };
                }

                if (result.Value is CommandResponse { ResponseCode: not CommandResponseCode.Success } errorResponse)
                {
                    if (request.MessageData is KeypadMonitorCommand keypad)
                    {
                        var code = (byte)errorResponse.ResponseCode;
                        var reason = KeypadMonitorCommand.Rejection(code);
                        _logger.LogWarning("Keypad {Number}, partition {Partition}, mode {Mode} rejected (0x{Code:X2}): {Reason}",
                            keypad.Keypad, keypad.Partition, keypad.Mode, code, reason);
                        return new SessionResponse { Success = false, ErrorMessage = reason };
                    }
                    var description = errorResponse.ResponseCode.Description();
                    var detail = $"{RequestName()} rejected (0x{(byte)errorResponse.ResponseCode:X2})";
                    if (request.MessageData is KeypadBanner)
                    {
                        if ((byte)errorResponse.ResponseCode == 1)
                            detail += " · Check the target partition and enrolled keypad number.";
                        else if ((byte)errorResponse.ResponseCode == 5)
                            detail += " · Check text format. Try UTF-8.";
                    }
                    else if (Enum.IsDefined(errorResponse.ResponseCode)) detail += $": {description}";
                    if (request.IsPartitionDiscovery && (byte)errorResponse.ResponseCode == 0x14 &&
                        request.MessageData is CommandRequestMessage { Request: ModulePartitionStatus partition })
                        _logger.LogDebug("Inactive partition selector 0x{Selector:X} during discovery: {Rejection}", partition.Partition, detail);
                    else if (request.MessageData is CommandRequestMessage { Request: SystemTroubleSummary } &&
                        errorResponse.ResponseCode == CommandResponseCode.NoTroublesPresentForRequestedType)
                        _logger.LogDebug("No troubles reported by the system summary");
                    else
                        _logger.LogWarning("{Rejection}", detail);
                    return new SessionResponse { Success = false, PanelResponseCode = (byte)errorResponse.ResponseCode, ErrorMessage = detail };
                }

                return new SessionResponse
                {
                    Success = true,
                    PanelResponseCode = result.Value is CommandResponse ack ? (byte)ack.ResponseCode : null,
                    MessageData = result.Value
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling command");
                return new SessionResponse
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        #endregion

        #region Notification Publishing (Inbound from Panel)

        /// <summary>
        /// Publishes an inbound message as a typed SessionNotification&lt;T&gt;.
        /// Called by the connection handler for each notification from the session.
        /// MultipleMessagePacket expansion is already handled by the session.
        /// </summary>
        public async Task PublishNotificationAsync(string sessionId, IMessageData message)
        {
            try
            {
                var messageType = message.GetType();
                var notificationType = typeof(SessionNotification<>).MakeGenericType(messageType);

                var notification = Activator.CreateInstance(
                    notificationType, sessionId, message, DateTime.UtcNow);

                if (notification == null)
                {
                    _logger.LogError("Failed to create notification for type {MessageType}", messageType.Name);
                    return;
                }

                await _mediator.Publish(notification);

                _logger.LogTrace("Published SessionNotification<{MessageType}>",
                    messageType.Name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error publishing notification");
            }
        }

        #endregion
    }
}
