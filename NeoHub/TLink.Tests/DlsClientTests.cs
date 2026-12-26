using DSC.TLink.DLSProNet;
using static DSC.TLink.DLSProNet.DLSProNetCommand;
using Xunit;

namespace DSC.TLink.Tests;

public class DlsClientTests
{
    // Synthetic protocol fixtures for the in-memory transport. No panel credentials.
    private static readonly DlsConnection Panel = new() {
        Address=System.Net.IPAddress.Loopback, PanelId="000000000001",Account="ABCD",AccessCode="123456"
    };

    private sealed class Script : IDlsTransport
    {
        public readonly List<string> Calls = [];
        public Func<DLSProNetCommand,byte[],CancellationToken,Task<byte[]>> Reply = (_,_,_)=>Task.FromResult<byte[]>([]);
        public bool Closed;
        public Task OpenAsync(DlsConnection settings,CancellationToken ct)
        {
            Calls.Add("open");
            return Task.CompletedTask;
        }
        public Task<byte[]> ExchangeAsync(DLSProNetCommand command,byte[] args,DLSProNetCommand expected,CancellationToken ct)
        {
            Calls.Add($"{command}:{Convert.ToHexString(args)}:{expected}");
            return Reply(command,args,ct);
        }
        public void Dispose() => Closed=true;
    }

    [Fact]
    public async Task WrapPreservesDuplicatesAndPanelOrderAcrossClockReset()
    {
        var fake = new Script { Reply = (cmd,args,_)=>Task.FromResult(Convert.FromHexString(cmd switch {
            Counters=>"FF03E6000001000000",
            Records when args[1]==255=>"006B2D8FA7255262006B2D8FA7255262",
            Records=>"3FFFFFFFFFFFFFFF015A49927B2134E1",
            _=>""
        })) };
        var result = await new DLSProNetAPI(_=>fake).DownloadAsync(Panel,count:1000);
        Assert.Equal(4,result.SlotsRead);
        Assert.Equal(new int[]{1,999,998},result.Events.Select(e=>(int)e.Index));
        Assert.Equal(new int[]{0,255,255},result.Events.Select(e=>(int)e.Loop!));
        Assert.Equal(2018,result.Events[0].PanelTime!.Value.Year);
        Assert.Equal(result.Events[1].Raw,result.Events[2].Raw);
        Assert.Equal(new[]{"open","Access:123456:Ack","Counters:01:CountersReply",
            "Records:01FF03E60002:RecordsReply","Records:010000000002:RecordsReply","End::Ack"},fake.Calls);
        Assert.True(fake.Closed);
    }

    [Fact]
    public async Task NewestThirtySlotsSplitAtBatchLimitAndInvalidStartStillEndsSession()
    {
        var fake = new Script { Reply = (cmd,args,_)=>Task.FromResult(cmd switch {
            Counters=>Convert.FromHexString("FF021F00021E000216"),
            Records=>new byte[8*args[^1]], _=>Array.Empty<byte>()
        }) };
        var api=new DLSProNetAPI(_=>fake);
        var result=await api.DownloadAsync(Panel,count:30);
        Assert.Equal(30,result.Events.Count);
        Assert.Equal(542,result.Events.First().Index);
        Assert.Equal(513,result.Events.Last().Index);
        Assert.Contains("Records:01000201001D:RecordsReply",fake.Calls);
        Assert.Contains("Records:0100021E0001:RecordsReply",fake.Calls);
        await Assert.ThrowsAsync<ArgumentException>(()=>api.DownloadAsync(Panel,start:1000));
        Assert.Equal("End::Ack",fake.Calls.Last());
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("timeout")]
    [InlineData("cancel")]
    public async Task FailureReleasesPanelForNextRead(string reason)
    {
        using var cancel=new CancellationTokenSource();
        var fake=new Script { Reply=(cmd,_,ct)=>{
            if(cmd==Access && reason=="reject") throw new InvalidOperationException("Rejected");
            if(cmd==Counters)
            {
                if(reason=="timeout") throw new TimeoutException();
                cancel.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            if(cmd==End) ct.ThrowIfCancellationRequested();
            return Task.FromResult<byte[]>([]);
        }};
        var next=new Script { Reply=(cmd,_,_)=>Task.FromResult(new byte[cmd==Counters?9:0]) };
        Queue<Script> scripts=new([fake,next]);
        var api=new DLSProNetAPI(_=>scripts.Dequeue());
        var error=await Record.ExceptionAsync(()=>api.DownloadAsync(Panel,cancellationToken:cancel.Token));
        Assert.Equal(reason switch { "reject"=>typeof(InvalidOperationException),"timeout"=>typeof(TimeoutException),
            _=>typeof(OperationCanceledException) },error?.GetType());
        Assert.True(fake.Closed);
        Assert.Equal(reason!="reject",fake.Calls.Contains("End::Ack"));
        Assert.Empty((await api.DownloadAsync(Panel,count:0)).Events);
        Assert.Equal(new[]{"open","Access:123456:Ack","Counters:01:CountersReply","End::Ack"},next.Calls);
        Assert.True(next.Closed);
    }

    [Fact]
    public async Task ConcurrentReadIsRejectedUntilCancelledOwnerCloses()
    {
        using var cancel=new CancellationTokenSource();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake=new Script {Reply=async (cmd,args,ct)=>{
            if(cmd==Counters)
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite,ct);
            }
            return [];
        }};
        var api=new DLSProNetAPI(_=>fake);
        var running=api.DownloadAsync(Panel,cancellationToken:cancel.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>api.DownloadAsync(Panel,count:0));
            Assert.False(fake.Closed);
        }
        finally { cancel.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>running);
        Assert.True(fake.Closed);
        Assert.Equal("End::Ack",fake.Calls.Last());
    }

    [Fact]
    public async Task AlternateDriverSplitsAtUnsignedSequenceWrap()
    {
        var panel=new DlsConnection {Address=Panel.Address,Account=Panel.Account,PanelId=Panel.PanelId,
            AccessCode=Panel.AccessCode,Mode=DlsMode.ProNet};
        var fake=new Script {Reply=(cmd,args,_)=>Task.FromResult(Convert.FromHexString(cmd switch {
            Info=>"FFFF00006400",Read=>"7F10B589000123",_=>""
        }))};
        var result=await new DLSProNetAPI(_=>fake).DownloadAsync(panel,buffer:2,count:2);
        Assert.Equal(new int[]{0,65535},result.Events.Select(e=>(int)e.Index));
        Assert.Equal(new[]{"open","Access:123456:Ack","Info:02:Ack","Read:02FFFF0001:Ack",
            "Read:0200000001:Ack","End::Ack"},fake.Calls);
    }
}
