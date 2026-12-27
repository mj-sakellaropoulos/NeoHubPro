// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;

namespace DSC.TLink.ITv2;

internal interface IMessageReceiver : IDisposable
{
    bool TryReceive(ITv2Packet packet);
    bool TryReceiveSubMessage(IMessageData message);
    Task<IMessageData?> Result(CancellationToken ct);
    bool IsCompleted { get; }
}

/// <summary>
/// Tracks a pending outbound message waiting for a response.
///
/// For notifications: completes when a SimpleAck arrives with matching ReceiverSequence.
/// For commands: completes when a command message arrives with matching CommandSequence
/// (SimpleAck just marks protocol-level acknowledgement for async responses).
/// </summary>
internal sealed class MessageReceiver : IMessageReceiver
{
    private readonly byte _senderSequence;
    private readonly byte? _commandSequence;
    private readonly ITv2Command? _senderCommandType;
    private readonly ITv2Command? _receiveCommandType;
    private readonly TaskCompletionSource<IMessageData?> _tcs;
    private EventRangeResponse? _range;

    // Both range requests return 0x4101. The top bit of the count marks
    // the final packet, independently of the transport's 0x0622 fragments.
    private bool AcceptResponse(IMessageData message)
    {
        if (message is EventRangeResponse part)
        {
            lock (_tcs)
            {
                if (_tcs.Task.IsCompleted) return false;
                if (_range == null) _range = part;
                else _range.Continuations.Add(part.Data);
                if (part.Data.Length < 5 || (part.Data[3] & 0x80) != 0 ||
                    _range.Continuations.Count >= 127 || (part.Data[3] == 0 && part.Data[4] == 0))
                    _tcs.TrySetResult(_range);
            }
            return true;
        }
        _tcs.TrySetResult(message);
        return true;
    }

    private void Cancel(CancellationToken ct)
    {
        lock (_tcs)
        {
            if (_range != null) _tcs.TrySetResult(_range);
            else _tcs.TrySetCanceled(ct);
        }
    }

    private MessageReceiver(byte senderSequence, byte? commandSequence, ITv2Command? command)
    {
        _senderSequence = senderSequence;
        _commandSequence = commandSequence;
        if (command.HasValue)
        {
            _senderCommandType = command.Value;
            _receiveCommandType = command == ITv2Command.Logging_Event_Buffer_Read_by_Date_Time_Stamp
                ? ITv2Command.Response_Event_Buffer_Read_By_Date_Time_Stamp
                : (ITv2Command)((int)command | 0x4000);
        }
        _tcs = new TaskCompletionSource<IMessageData?>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private (int Partition, int Keypad)? KeyTarget { get; init; }
    private bool IsArrow { get; init; }

    public static MessageReceiver CreateNotificationReceiver(byte senderSequence, KeypadKeyPress? key = null)
        => new(senderSequence, commandSequence: null, command: null)
        {
            KeyTarget = key is null ? null : (key.Partition, key.Keypad),
            IsArrow = key?.Key is 20 or 21
        };

    public static MessageReceiver CreateCommandReceiver(byte senderSequence, byte commandSequence, ITv2Command command)
        => new(senderSequence, commandSequence, command);

    public bool TryReceive(ITv2Packet packet)
    {
        if (IsCompleted) return false;
        if (packet.Message is CommandError globalError && globalError.NackCommand == _senderCommandType)
        {
            _tcs.TrySetResult(packet.Message);
            return true;
        }

        // Some panel commands ACK on the original transaction and then deliver
        // the actual response as a new inbound transaction (different receiver sequence).
        // Accept command-type response globally by command id.
        if (_commandSequence is not null && packet.Message is not SimpleAck && packet.Message.Command == _receiveCommandType)
        {
            return AcceptResponse(packet.Message);
        }

        if (packet.ReceiverSequence == _senderSequence)
        {
            // During rapid navigation the HS3128 sometimes returns only a sequenced
            // key click. It identifies a partition, not a keypad, so limit this
            // fallback to short navigation presses and still deliver the sound.
            if (IsArrow && KeyTarget is { } arrow &&
                packet.Message is PartitionBuzzerNotification { BuzzerType: 9, Duration: 0 } click &&
                click.Partition == arrow.Partition)
            {
                _tcs.TrySetResult(null);
                return false;
            }
            // HS3128 can omit SimpleAck on the last digit of an access code.
            // Require both the access-code transition and this keypad's LEDs
            // in the same sequenced packet. Still publish all its notifications.
            if (KeyTarget is { } target && packet.Message is MultipleMessagePacket batch &&
                batch.Messages.Any(m => m is NotificationArmDisarm change &&
                    change.Partition == target.Partition &&
                    change.Method == NotificationArmDisarm.ArmDisarmMethod.AccessCode) &&
                batch.Messages.Any(m => m is KeypadLed led &&
                    led.Partition == target.Partition && led.Keypad == target.Keypad))
            {
                _tcs.TrySetResult(null);
                return false;
            }
            if (packet.Message is CommandError errorMessage && errorMessage.NackCommand == _senderCommandType)
            {
                _tcs.TrySetResult(packet.Message);
                return true;
            }
            //This appears to be a sequencing strategy in addition to command sequence.
            //Message responses have have bit18 set in the command byte to indicate it is a response
            if (packet.Message is not SimpleAck && packet.Message.Command == _receiveCommandType)
            {
                return AcceptResponse(packet.Message);
            }
            //SimpleAck is sufficient to complete a non-command sequence transaction eg: a notification
            if (packet.Message is SimpleAck && _commandSequence is null)
            {
                _tcs.TrySetResult(null);
                return true;
            }
            // Protocol-level ack for a command; consume without completing
            if (packet.Message is SimpleAck && _commandSequence is not null)
            {
                return true;
            }
        }

        if (packet.Message is ICommandMessage commandMessage)
            return TryReceiveSubMessage(commandMessage);

        return false;
    }

    public bool TryReceiveSubMessage(IMessageData message)
    {
        if (IsCompleted) return false;
        if (_commandSequence is not null)
        {
            if (message is CommandError error && error.NackCommand == _senderCommandType)
            {
                _tcs.TrySetResult(error);
                return true;
            }

            // Async command responses can arrive as non-ICommandMessage payloads
            // embedded inside MultipleMessagePacket. Match by response command id.
            if (message.Command == _receiveCommandType)
            {
                return AcceptResponse(message);
            }
        }

        if (_receiveCommandType == ITv2Command.Response_Event_Buffer_Read_By_Event_Number &&
            message is CommandResponse { ResponseCode: CommandResponseCode.Success } ack && ack.CommandSequence == _commandSequence)
            return true;

        if (_commandSequence is not null && message is ICommandMessage cmd && cmd.CommandSequence == _commandSequence)
        {
            _tcs.TrySetResult(cmd);
            return true;
        }
        return false;
    }

    public async Task<IMessageData?> Result(CancellationToken ct)
    {
        using var registration = ct.Register(() => Cancel(ct));
        return await _tcs.Task.ConfigureAwait(false);
    }

    public bool IsCompleted => _tcs.Task.IsCompleted;

    public void Dispose() => _tcs.TrySetCanceled();
}
