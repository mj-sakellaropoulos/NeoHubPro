using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Api.WebSocket;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services;
using NeoHub.Services.Handlers;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class WebSocketContractTests
{
    // The HTTP upgrade, receive loop and JSON handler run in process, without a listening port.
    private sealed class Client(params string[] requests) : WebSocket, IHttpWebSocketFeature
    {
        private readonly Queue<string> input=new(requests);
        private readonly TaskCompletionSource<WebSocketReceiveResult> close=new();
        private WebSocketState state=WebSocketState.Open;
        public List<JsonNode> Messages {get;}=[];
        public bool IsWebSocketRequest=>true;
        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)=>Task.FromResult<WebSocket>(this);
        public override WebSocketState State=>state;
        public override WebSocketCloseStatus? CloseStatus=>null;
        public override string? CloseStatusDescription=>null;
        public override string? SubProtocol=>null;
        public override void Abort()=>state=WebSocketState.Aborted;
        public override void Dispose()=>state=WebSocketState.Closed;
        public override Task CloseAsync(WebSocketCloseStatus status,string? description,CancellationToken token)
        {
            state=WebSocketState.Closed;
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? description,CancellationToken token)
            =>CloseAsync(status,description,token);
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer,CancellationToken token)
        {
            if(!input.TryDequeue(out var json)) return close.Task;
            int length=Encoding.UTF8.GetBytes(json,buffer.AsSpan());
            return Task.FromResult(new WebSocketReceiveResult(length,WebSocketMessageType.Text,true));
        }
        public override Task SendAsync(ArraySegment<byte> buffer,WebSocketMessageType type,bool end,CancellationToken token)
        {
            Messages.Add(JsonNode.Parse(buffer.AsSpan())!);
            return Task.CompletedTask;
        }
        public Task Connect(PanelWebSocketHandler handler)
        {
            var context=new DefaultHttpContext();
            context.Features.Set<IHttpWebSocketFeature>(this);
            return handler.HandleConnectionAsync(context);
        }
        public void Disconnect()=>close.SetResult(new(0,WebSocketMessageType.Close,true));
    }

    private readonly PanelStateService state=new(NullLogger<PanelStateService>.Instance);
    private readonly List<string> calls=[];
    private readonly List<DSC.TLink.ITv2.Messages.CommandMessageBase> keypadCommands = [];
    private PanelWebSocketHandler Handler(IPanelOutputService? outputs = null)
    {
        var commands=OfflineProxy.For<IPanelCommandService>((name,args)=>{
            calls.Add(name+"/"+string.Join("/",args));
            return Task.FromResult(args[0] is "missing" ? PanelCommandResult.Error("Session missing") : PanelCommandResult.Ok());
        });
        return new(state,commands,()=>new[]{"A","B"},new SessionMonitor(),NullLogger<PanelWebSocketHandler>.Instance,
            outputs ?? OfflineProxy.For<IPanelOutputService>((_, args) => {
                keypadCommands.Add((DSC.TLink.ITv2.Messages.CommandMessageBase)args[1]!);
                return Task.FromResult(PanelCommandResult.Ok());
            }));
    }

    [Fact]
    public async Task EntryDelayPublishesPendingForLiveClientsAndReconnects()
    {
        state.UpdatePartition("A", new() { PartitionNumber = 1, Status = PartitionStatus.ArmedAway });
        var handler = Handler();
        using var live = new Client();
        var listening = live.Connect(handler);
        var entry = new EntryDelayNotificationHandler(state, NullLogger<EntryDelayNotificationHandler>.Instance);
        await entry.Handle(new("A", new NotificationEntryDelay
        {
            Partition = 1, Status = NotificationEntryDelay.EntryDelayStatusEnum.NormalEntryDelay,
            DurationInSeconds = 30
        }, DateTime.UtcNow), default);
        Assert.True(JsonNode.DeepEquals(live.Messages.Single(), JsonNode.Parse(
            """{"type":"partition_update","session_id":"A","partition_number":1,"status":"pending"}""")));

        using var reconnect = new Client("""{"type":"get_full_state"}""");
        var connected = reconnect.Connect(handler);
        var session = reconnect.Messages.Single()["sessions"]!.AsArray().Single(s => (string?)s!["session_id"] == "A");
        Assert.Equal("pending", (string?)session!["partitions"]![0]!["status"]);

        // An authoritative report can end the delay without changing the stored armed mode.
        AlarmStatusMonitor.Apply(state, state.GetSession("A")!, new ModulePartitionStatus
        {
            Partition = 1, PartitionStatus = [(byte)ModulePartitionStatus.PartitionStatus1.ArmedAway, 0]
        });
        Assert.Equal("armed_away", (string?)live.Messages.Last()["status"]);
        reconnect.Disconnect();
        live.Disconnect();
        await Task.WhenAll(connected, listening).WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task FullStateAndUpdatesUseStableNamesAndPanelIdentity()
    {
        state.UpdatePartition("A",new(){PartitionNumber=1,Status=PartitionStatus.ArmedAway});
        state.UpdateZone("A",new(){ZoneNumber=1,IsOpen=true,Partitions=[1]});
        state.UpdateZone("B",new(){ZoneNumber=1,IsOpen=false,Partitions=[2]});
        using var client=new Client("""{"type":"get_full_state"}""");
        var task=client.Connect(Handler());
        state.UpdateZone("B",new(){ZoneNumber=1,IsBypassed=true});
        state.UpdatePartition("A",new(){PartitionNumber=1,Status=PartitionStatus.ArmedNight});
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3,client.Messages.Count);
        var full=client.Messages[0];
        Assert.Equal("full_state",(string?)full["type"]);
        var sessions=full["sessions"]!.AsArray();
        Assert.Equal(2,sessions.Count);
        var a=sessions.Single(s=>(string?)s!["session_id"]=="A")!;
        var b=sessions.Single(s=>(string?)s!["session_id"]=="B")!;
        Assert.Equal("armed_away",(string?)a["partitions"]![0]!["status"]);
        Assert.Equal(1,(int)a["zones"]![0]!["zone_number"]!);
        Assert.True((bool)a["zones"]![0]!["open"]!);
        Assert.False((bool)b["zones"]![0]!["open"]!);
        Assert.Equal(2,(int)b["zones"]![0]!["partitions"]![0]!);
        Assert.True(JsonNode.DeepEquals(client.Messages[1],JsonNode.Parse(
            """{"type":"zone_update","session_id":"B","zone_number":1,"open":false,"bypassed":true}""")));
        Assert.True(JsonNode.DeepEquals(client.Messages[2],JsonNode.Parse(
            """{"type":"partition_update","session_id":"A","partition_number":1,"status":"armed_night"}""")));
    }

    [Fact]
    public async Task CommandsRouteToCorrectPanelAndErrorsDoNotBreakConnection()
    {
        using var client=new Client(
            """{"type":"arm_away","session_id":"A","partition_number":1,"code":"1234"}""",
            """{"type":"arm_home","session_id":"A","partition_number":2}""",
            """{"type":"arm_night","session_id":"B","partition_number":3}""",
            """{"type":"disarm","session_id":"B","partition_number":4,"code":"4321"}""",
            """{"type":"bypass_zone","session_id":"B","partition_number":1,"zone_number":32,"bypass":true}""",
            """{"type":"bypass_zone","session_id":"A","partition_number":1,"zone_number":32,"bypass":false}""",
            """{"type":"disarm","session_id":"missing","partition_number":1}""",
            """{"type":"unknown"}""","{","""{"type":"arm_home"}""","""{"type":"get_full_state"}""");
        var task=client.Connect(Handler());
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[]{"ArmAsync/A/1/AwayArm/1234","ArmAsync/A/2/StayArm/","ArmAsync/B/3/NightArm/",
            "DisarmAsync/B/4/4321","BypassZoneAsync/B/1/32/True/","BypassZoneAsync/A/1/32/False/",
            "DisarmAsync/missing/1/"},calls);
        Assert.Equal(5,client.Messages.Count);
        Assert.All(client.Messages.Take(4),m=>Assert.Equal("error",(string?)m["type"]));
        Assert.Equal("Session missing",(string?)client.Messages[0]["message"]);
        Assert.Equal("full_state",(string?)client.Messages.Last()["type"]);
    }

    [Fact]
    public async Task OlderClientDisconnectDoesNotRemoveNewerSubscriber()
    {
        var handler=Handler();
        using var first=new Client();
        using var second=new Client();
        var one=first.Connect(handler);
        var two=second.Connect(handler);
        first.Disconnect();
        await one.WaitAsync(TimeSpan.FromSeconds(3));
        state.UpdateZone("A",new(){ZoneNumber=1,IsOpen=true});
        second.Disconnect();
        await two.WaitAsync(TimeSpan.FromSeconds(3));
        state.UpdateZone("A",new(){ZoneNumber=2,IsOpen=true});
        Assert.Empty(first.Messages);
        Assert.Equal(1,(int)Assert.Single(second.Messages)["zone_number"]!);
    }

    private void ReadyPanel()
    {
        state.UpdateSession("A", s => { s.ConnectionPhase=ConnectionPhase.Connected; s.IsInitialized=true; });
        state.UpdatePartition("A", new() { PartitionNumber=1 });
        state.UpdateZone("A", new() { ZoneNumber=10, Partitions=[1] });
    }

    [Fact]
    public async Task ActionsReturnCorrelatedAcknowledgementsAndEncodeKeypadTargets()
    {
        ReadyPanel();
        using var client=new Client(
            """{"type":"get_full_state"}""",
            """{"type":"bypass_zone","request_id":"a","session_id":"A","partition_number":1,"zone_number":10,"bypass":true,"code":"0123"}""",
            """{"type":"bypass_zone","request_id":"b","session_id":"A","partition_number":1,"zone_number":10,"bypass":false}""",
            """{"type":"send_banner","request_id":"c","session_id":"A","partition_number":1,"keypad":2,"route":"partition","line1":"Café","line2":"Open","duration":7}""",
            """{"type":"buzzer","request_id":"d","session_id":"A","partition_number":1,"keypad":2,"pattern":11,"duration":3}""",
            """{"type":"buzzer","request_id":"e","session_id":"A","partition_number":1,"keypad":2,"pattern":0,"duration":1}""");
        var task=client.Connect(Handler());
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(6,client.Messages.Count);
        Assert.Contains("command_result",client.Messages[0]["capabilities"]!.AsArray().Select(x=>(string?)x));
        Assert.Equal(new[]{"BypassZoneAsync/A/1/10/True/0123","BypassZoneAsync/A/1/10/False/"},calls);
        Assert.Equal(new[]{"a","b","c","d","e"},client.Messages.Skip(1).Select(m=>(string?)m["request_id"]));
        Assert.All(client.Messages.Skip(1),m=>{
            Assert.Equal("command_result",(string?)m["type"]);
            Assert.True((bool)m["success"]!);
        });
        var banner=Assert.IsType<KeypadBanner>(keypadCommands[0]);
        Assert.Equal(new byte[]{1,1,0,1,4,0,0,1,7,2,21},banner.Data[..11]);
        Assert.Equal("Café".PadRight(16)+"Open",Encoding.UTF8.GetString(banner.Data[11..]));
        Assert.Equal(KeypadBuzzer.Create(1,2,11,3).Data,Assert.IsType<KeypadBuzzer>(keypadCommands[1]).Data);
        Assert.Equal(KeypadBuzzer.Create(1,2,0,0).Data,Assert.IsType<KeypadBuzzer>(keypadCommands[2]).Data);
        Assert.Equal(1,state.GetSession("A")!.ConfigLock.CurrentCount);
    }

    [Fact]
    public async Task InvalidTargetsAndParametersAreRejectedBeforeSending()
    {
        ReadyPanel();
        using var client=new Client(
            """{"type":"bypass_zone","request_id":"1","session_id":"A","partition_number":2,"zone_number":10,"bypass":true}""",
            """{"type":"bypass_zone","request_id":"2","session_id":"B","partition_number":1,"zone_number":10,"bypass":true}""",
            """{"type":"send_banner","request_id":"3","session_id":"A","partition_number":1,"line1":"12345678901234567","duration":5}""",
            """{"type":"send_banner","request_id":"4","session_id":"A","partition_number":1,"route":"all","line1":"Hi","duration":5}""",
            """{"type":"buzzer","request_id":"5","session_id":"A","partition_number":1,"keypad":33,"pattern":9,"duration":1}""",
            """{"type":"buzzer","request_id":"6","session_id":"A","partition_number":1,"pattern":37,"duration":1}""",
            """{"type":"buzzer","request_id":"7","session_id":"A","partition_number":1,"pattern":9,"duration":0}""");
        var task=client.Connect(Handler());
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(7,client.Messages.Count);
        Assert.All(client.Messages,m=>{
            Assert.False((bool)m["success"]!);
            Assert.NotNull(m["message"]);
        });
        Assert.Empty(calls);
        Assert.Empty(keypadCommands);
    }

    [Fact]
    public async Task VirtualContactSnapshotChangesAndRemovalStaySessionScoped()
    {
        ReadyPanel();
        var slots = state.GetSession("A")!.VirtualZones;
        slots.Assign(1, 10);
        using var client = new Client("""{"type":"get_full_state"}""");
        var task = client.Connect(Handler());
        slots.Record(1, 10, VirtualZoneFlags.Masked);
        state.UpdateZone("A", new() { ZoneNumber=10, IsOpen=true, IsLowBattery=false, IsTampered=true });
        slots.Assign(1, 0);
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        var full = client.Messages[0];
        Assert.Contains("set_virtual_zone",full["capabilities"]!.AsArray().Select(i=>(string?)i));
        var sessions = full["sessions"]!.AsArray();
        var initial = Assert.Single(sessions[0]!["virtual_zones"]!.AsArray())!;
        Assert.Equal(1,(int)initial["slot"]!);
        Assert.Equal(10,(int)initial["zone_number"]!);
        Assert.Null(initial["reported"]);
        Assert.Null(initial["last_sent"]);
        Assert.Empty(sessions[1]!["virtual_zones"]!.AsArray());
        var changes = client.Messages.Where(m=>(string?)m["type"]=="virtual_zones_update").ToArray();
        Assert.Equal(3,changes.Length);
        Assert.All(changes,m=>Assert.Equal("A",(string?)m["session_id"]));
        Assert.Equal(32,(int)changes[0]["virtual_zones"]![0]!["last_sent"]!);
        Assert.Equal(3,(int)changes[1]["virtual_zones"]![0]!["reported"]!);
        Assert.Empty(changes[2]["virtual_zones"]!.AsArray());
    }

    [Fact]
    public async Task VirtualWriteUsesExpectedMappingAndOnlyTouchesRequestedFlags()
    {
        ReadyPanel();
        var panel=state.GetSession("A")!;
        panel.MaxZones=128;
        panel.VirtualZones.Assign(32,10);
        panel.VirtualZones.Record(32,10,VirtualZoneFlags.Masked | VirtualZoneFlags.Fault);
        state.UpdateZone("A",new() {ZoneNumber=10,IsTampered=true,IsLowBattery=true});
        var writes=new List<byte[]>();
        var mediator=OfflineProxy.For<MediatR.IMediator>((_,args)=>{
            var message=((DSC.TLink.ITv2.MediatR.SessionCommand)args[0]!).MessageData;
            if (message is VirtualZoneWrite write) writes.Add(write.Data);
            return Task.FromResult(new DSC.TLink.ITv2.MediatR.SessionResponse {
                Success=message is VirtualZoneWrite && writes.Count==1 });
        });
        var service=new PanelControlsService(state,mediator,null!,null!,NullLogger<PanelControlsService>.Instance);
        using var client=new Client(
            """{"type":"set_virtual_zone","request_id":"a","session_id":"A","slot":32,"zone_number":10,"mask":3,"values":1}""",
            """{"type":"set_virtual_zone","request_id":"b","session_id":"A","slot":32,"zone_number":11,"mask":1,"values":1}""",
            """{"type":"set_virtual_zone","request_id":"c","session_id":"A","slot":32,"zone_number":10,"mask":1,"values":2}""",
            """{"type":"set_virtual_zone","request_id":"d","session_id":"A","slot":32,"zone_number":10,"mask":63,"values":0}""",
            """{"type":"set_virtual_zone","request_id":"e","session_id":"missing","slot":32,"zone_number":10,"mask":1,"values":1}""");
        var task=client.Connect(Handler(service));
        client.Disconnect();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        var results=client.Messages.Where(m=>(string?)m["type"]=="command_result").ToArray();
        Assert.Equal(new[]{"a","b","c","d","e"},results.Select(m=>(string?)m["request_id"]));
        Assert.Equal(new[]{true,false,false,false,false},results.Select(m=>(bool)m["success"]!));
        Assert.Equal(2,writes.Count);
        Assert.Equal(new byte[]{1,1,1,32,1,41},writes[0]);
        Assert.Equal(new byte[]{1,1,1,32,1,0},writes[1]);
        Assert.Equal((VirtualZoneFlags)41,panel.VirtualZones.LastSent(32));
        Assert.Equal(1,panel.ConfigLock.CurrentCount);
    }
}
