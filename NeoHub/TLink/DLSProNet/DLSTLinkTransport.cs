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

using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DSC.TLink.DLSProNet;

// One short-lived DLS session per user action. Only the fixed read commands
// in DLSProNetCommand are exposed by the client.
internal interface IDlsTransport : IDisposable
{
    Task OpenAsync(DlsConnection settings, CancellationToken ct);
    Task<byte[]> ExchangeAsync(DLSProNetCommand command, byte[] args, DLSProNetCommand expected, CancellationToken ct);
}

internal sealed class DLSTLinkTransport : IDlsTransport
{
    private readonly TcpClient socket = new();
    private readonly Aes aes = Aes.Create();
    private ushort account;
    private readonly Action<string>? trace;
    private ushort sequence;
    private bool native;

    internal DLSTLinkTransport(Action<string>? trace) => this.trace = trace;

    public async Task OpenAsync(DlsConnection settings, CancellationToken ct)
    {
        account = Convert.ToUInt16(settings.Account, 16);
        native = settings.Mode == DlsMode.ProNet;
        await socket.ConnectAsync(settings.Address, settings.Port, ct);
        socket.NoDelay = true;
        var header = await ReceiveAsync(ct);
        if (header.Length < 12 || header[0] != 1) throw new InvalidDataException("Invalid DLS greeting.");
        var body = Unwrap(header);
        DeviceHeader panel;
        try { panel = DLSProNetHeader.ParseInitialHeader(body[4..].ToList()); }
        catch (Exception ex) { throw new InvalidDataException("Invalid DLS device header or CRC.", ex); }
        if (!panel.DeviceID.AsSpan().SequenceEqual(Convert.FromHexString(settings.PanelId)))
            throw new InvalidDataException("Panel ID mismatch. Access code was not sent.");
        if (!panel.Encrypted || panel.KeyID is not { Length: 6 })
            throw new InvalidDataException("Unsupported encryption negotiation. Access code was not sent.");
        if (panel.SessionAlreadyActive) throw new InvalidOperationException("Panel reports an active DLS session.");
        var key = AESKeyGenerator.FromDeviceHeader(panel);
        try { aes.Key = key; }
        finally { CryptographicOperations.ZeroMemory(key); }
        trace?.Invoke($"Panel {panel.DeviceType:X4} identified. Using {settings.Mode}.");
    }

    private async Task<byte[]> ReceiveAsync(CancellationToken ct)
    {
        var stream = socket.GetStream();
        byte[] length = new byte[2];
        await stream.ReadExactlyAsync(length, ct);
        int size = Word(length);
        if (size is 0 or > 8192) throw new InvalidDataException("Invalid DLS frame length.");
        byte[] data = new byte[size];
        await stream.ReadExactlyAsync(data, ct);
        return data;
    }

    internal static ushort Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
    private static void Put(Span<byte> dest, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(dest, value);
    private static ushort Sum(ReadOnlySpan<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes) sum += b;
        return unchecked((ushort)sum);
    }

    // Decode byte stuffing before checking the length and additive TLink checksum.
    private static byte[] Unwrap(byte[] frame)
    {
        if (frame.Length < 10 || frame[3] != 0x7e) throw new InvalidDataException("Missing DLS start delimiter.");
        var data = new List<byte>();
        for (int i = 4; i < frame.Length; i++)
        {
            byte b = frame[i];
            if (b == 0x7f)
            {
                byte[] result = data.ToArray();
                if (result.Length < 6 || Word(result) != result.Length - 2 ||
                    Sum(result.AsSpan(0, result.Length-2)) != Word(result.AsSpan(result.Length-2)))
                    throw new InvalidDataException("DLS length or checksum mismatch.");
                return result[..^2];
            }
            if (b == 0x7d)
            {
                if (++i >= frame.Length || frame[i] > 2) throw new InvalidDataException("Invalid DLS escape.");
                b += frame[i];
            }
            data.Add(b);
        }
        throw new InvalidDataException("Missing DLS end delimiter.");
    }

    private byte[] Wrap(byte[] payload)
    {
        byte[] packet = new byte[payload.Length + 6];
        Put(packet, (ushort)(payload.Length + 4));
        Put(packet.AsSpan(2), 7);
        payload.CopyTo(packet, 4);
        Put(packet.AsSpan(packet.Length-2), Sum(packet.AsSpan(0, packet.Length-2)));
        List<byte> wire = [1, (byte)(account >> 8), (byte)account, 0x7e];
        foreach (byte b in packet)
        {
            if (b is >= 0x7d and <= 0x7f) { wire.Add(0x7d); wire.Add((byte)(b-0x7d)); }
            else wire.Add(b);
        }
        wire.Add(0x7f);
        byte[] encrypted = aes.EncryptEcb(wire.ToArray(), PaddingMode.Zeros);
        byte[] result = new byte[encrypted.Length+2];
        Put(result, (ushort)encrypted.Length);
        encrypted.CopyTo(result, 2);
        return result;
    }

    private byte[] Encode(DLSProNetCommand command, byte[] args)
    {
        // The HS3128 uses FF, length, command, data, CRC over length through data.
        // The alternate ProNet format uses a sequence and a 16-bit command.
        var inner = new byte[args.Length + (native ? 8 : 5)];
        if (native)
        {
            Put(inner, (ushort)(inner.Length-2));
            Put(inner.AsSpan(2), sequence++);
            Put(inner.AsSpan(4), (ushort)command);
            args.CopyTo(inner, 6);
        }
        else
        {
            inner[0] = 0xff;
            inner[1] = (byte)(inner.Length-2);
            inner[2] = (byte)command;
            args.CopyTo(inner, 3);
        }
        Put(inner.AsSpan(inner.Length-2), DLSProNetHeader.CalculateCRC(inner.Skip(native ? 0 : 1).SkipLast(2)));
        return Wrap(inner);
    }

    private byte[] Decode(byte[] encrypted, DLSProNetCommand command, DLSProNetCommand expected)
    {
        if (encrypted.Length % 16 != 0) throw new InvalidDataException("Invalid DLS ciphertext length.");
        var outer = Unwrap(aes.DecryptEcb(encrypted, PaddingMode.None));
        if (Word(outer.AsSpan(2)) != 3) throw new InvalidDataException("Unexpected DLS response envelope.");
        var inner = outer[4..];
        if (native)
        {
            if (inner.Length < 7 || Word(inner) != inner.Length-2 || Word(inner.AsSpan(2)) != (ushort)(sequence-1))
                throw new InvalidDataException("Unexpected DLSProNet response sequence or length.");
        }
        else if (inner.Length < 5 || inner[0] != 0xff || inner[1] != inner.Length-2)
            throw new InvalidDataException("Invalid HS3128 reply length or marker.");
        if (DLSProNetHeader.CalculateCRC(inner.Skip(native ? 0 : 1).SkipLast(2)) != Word(inner.AsSpan(inner.Length-2)))
            throw new InvalidDataException("DLS response CRC mismatch.");
        byte reply = inner[native ? 4 : 2];
        var body = inner[(native ? 5 : 3)..^2];
        trace?.Invoke($"RX 0x{reply:X2} ({body.Length} bytes)");
        if (reply == (byte)DLSProNetCommand.Error)
            throw new InvalidOperationException($"Panel rejected {command} (0x{(byte)command:X2}), error {Convert.ToHexString(body.AsSpan(0, Math.Min(2,body.Length)))}.");
        if (reply != (byte)expected && !(native && reply == (byte)command))
            throw new InvalidDataException($"Unexpected reply 0x{reply:X2} for {command}.");
        if (expected == DLSProNetCommand.Ack && command is DLSProNetCommand.Access or DLSProNetCommand.End &&
            body.Length > 0 && body[0] != 0) throw new InvalidOperationException($"{command} failed with status 0x{body[0]:X2}.");
        return body;
    }

    public async Task<byte[]> ExchangeAsync(DLSProNetCommand command, byte[] args, DLSProNetCommand expected, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        trace?.Invoke($"TX {command} (0x{(byte)command:X2})");
        await socket.GetStream().WriteAsync(Encode(command,args), timeout.Token);
        return Decode(await ReceiveAsync(timeout.Token), command, expected);
    }

    public void Dispose() { socket.Dispose(); aes.Dispose(); }
}
