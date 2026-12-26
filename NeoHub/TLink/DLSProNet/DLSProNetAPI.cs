// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY, without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using static DSC.TLink.DLSProNet.DLSProNetCommand;

namespace DSC.TLink.DLSProNet;

/// <summary>Read-only, one authenticated connection per download. No credential storage or automatic retries.</summary>
public sealed class DLSProNetAPI
{
    private readonly Func<Action<string>?, IDlsTransport> createTransport;
    public DLSProNetAPI() : this(trace => new DLSTLinkTransport(trace)) { }
    internal DLSProNetAPI(Func<Action<string>?, IDlsTransport> createTransport) =>
        this.createTransport = createTransport;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    public async Task<DlsDownload> DownloadAsync(DlsConnection settings, byte buffer = 1, int count = 50,
        ushort? start = null, Action<string>? trace = null, CancellationToken cancellationToken = default)
    {
        settings.Validate();
        if (buffer is not (1 or 2)) throw new ArgumentException("Select buffer 1 or 2.");
        if (count is < 0 or > 65536) throw new ArgumentException("Invalid number of events.");
        var gate = Gates.GetOrAdd(settings.Address.ToString(), _ => new SemaphoreSlim(1,1));
        if (!gate.Wait(0)) throw new InvalidOperationException("Another DLS read is in progress for this panel.");
        try
        {
            using var client = createTransport(trace);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connect.CancelAfter(TimeSpan.FromSeconds(10));
            await client.OpenAsync(settings, connect.Token);
            var code = Convert.FromHexString(settings.AccessCode);
            try { await client.ExchangeAsync(Access, code, Ack, cancellationToken); }
            finally { CryptographicOperations.ZeroMemory(code); }
            try
            {
                bool neo = settings.Mode == DlsMode.HS3128;
                var meta = await client.ExchangeAsync(neo ? Counters : Info, [buffer], neo ? CountersReply : Ack, cancellationToken);
                var info = DlsEvents.ParseInfo(buffer, meta, settings.Mode);
                trace?.Invoke($"Buffer {buffer} oldest {info.OldestLoop}/{info.Oldest}, newest {info.NewestLoop}/{info.Newest}");
                var events = new List<DlsEvent>();
                int total = 0;
                if (count == 0) return new(info, events, total);

                // These are the HS3128 ring sizes used by this reader. ProNet numbers
                // are unsigned 16-bit sequence numbers, independent of the physical ring.
                int size = neo ? (buffer == 1 ? 1000 : 2000) : 65536;
                if (info.Oldest >= size || info.Newest >= size ||
                    (neo && info.OldestLoop != info.NewestLoop && unchecked((byte)(info.OldestLoop!.Value+1)) != info.NewestLoop))
                    throw new InvalidDataException("Unexpected buffer counters. Inspect metadata before reading.");
                int available = (info.Newest - info.Oldest + size) % size + 1;
                int take = Math.Min(count,available);
                int first = start ?? ((info.Newest + size + 1 - take) % size);
                int distance = (info.Newest + size - first) % size;
                if (first >= size || distance >= available) throw new ArgumentException("Starting index outside the reported range.");
                take = Math.Min(take,distance+1);
                int batch = neo ? 29 : Math.Max(1, 232 / (15 + info.ExtensionLength));
                while (total < take)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int index = (first+total) % size;
                    int n = Math.Min(Math.Min(take-total, batch),size-index);
                    byte[] suffix = [(byte)(index >> 8), (byte)index, (byte)(n >> 8), (byte)n];
                    if (neo)
                    {
                        byte loop = (index > info.Newest ? info.OldestLoop : info.NewestLoop)!.Value;
                        var data = await client.ExchangeAsync(Records, [buffer,loop,..suffix], RecordsReply, cancellationToken);
                        DlsEvents.ParseNeo(data,loop,index,n,events);
                    }
                    else
                    {
                        var data = await client.ExchangeAsync(Read, [buffer,..suffix], Ack, cancellationToken);
                        DlsEvents.ParseProNet(data,index,n,info.ExtensionLength,events);
                    }
                    total += n;
                    trace?.Invoke($"Read {total}/{take} slots, {events.Count} populated");
                }
                events.Reverse(); // Keep panel order across clock resets.
                return new(info,events,total);
            }
            finally
            {
                // Never issue E5 (save DLS counter) or F7 (programming write).
                using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await client.ExchangeAsync(End, [], Ack, close.Token); }
                catch (Exception e) { trace?.Invoke($"End session not acknowledged ({e.GetType().Name}). Closing socket."); }
            }
        }
        finally { gate.Release(); }
    }
}
