using Microsoft.Extensions.Logging.Abstractions;
using System.IO.Pipelines;
using Xunit;

namespace DSC.TLink.Tests;

public class TransportReadTests
{
    private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    [Fact]
    public async Task CoalescedRepliesDoNotWaitForAnotherWrite()
    {
        var pipe = new Pipe();
        var transport = new TLinkTransport(new Duplex(pipe.Reader, pipe.Writer), NullLogger<TLinkTransport>.Instance);
        await pipe.Writer.WriteAsync(new byte[] {1,126,10,127, 1,126,11,127, 1,126,12,127});
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        foreach (byte expected in new byte[] {10,11,12})
        {
            var result = await transport.ReadMessageAsync(timeout.Token);
            Assert.True(result.IsSuccess, $"Frame {expected} blocked on an open pipe with no further writes");
            Assert.Equal(new byte[]{expected}, result.Value.Payload.ToArray());
        }
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task PartialNextFrameWaitsForItsTerminator()
    {
        var pipe = new Pipe();
        var transport = new TLinkTransport(new Duplex(pipe.Reader, pipe.Writer), NullLogger<TLinkTransport>.Instance);
        await pipe.Writer.WriteAsync(new byte[] {1,126,10,127, 1,126,11,125});
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Assert.True((await transport.ReadMessageAsync(timeout.Token)).IsSuccess);
        var pending = transport.ReadMessageAsync(timeout.Token);
        Assert.False(pending.IsCompleted);
        await pipe.Writer.WriteAsync(new byte[] {2,127});
        Assert.Equal(new byte[]{11,127}, (await pending).Value.Payload.ToArray());
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }
}
