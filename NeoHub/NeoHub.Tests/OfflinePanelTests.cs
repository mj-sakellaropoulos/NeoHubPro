using System.Reflection;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Components.Pages;
using NeoHub.Services;
using NeoHub.Services.Handlers;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

// Limit each simulated collaborator to calls expected by the scenario.
public class OfflineProxy : DispatchProxy
{
    private Func<string,object?[],object?> call = null!;
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>call(method!.Name,args!);
    internal static T For<T>(Func<string,object?[],object?> invoke) where T:class
    {
        var proxy=Create<T,OfflineProxy>();
        ((OfflineProxy)(object)proxy).call=invoke;
        return proxy;
    }
}

public class OfflinePanelTests
{
    private readonly PanelStateService state=new(NullLogger<PanelStateService>.Instance);
    private static IMediator Replies(Func<IMessageData,SessionResponse> reply) =>
        OfflineProxy.For<IMediator>((name,args)=>name=="Send"
            ? Task.FromResult(reply(((SessionCommand)args[0]!).MessageData))
            : throw new NotSupportedException(name));

    [Fact]
    public async Task ThousandUserReadSurvivesIncompleteRefreshAndCanRetry()
    {
        state.UpdateSession("A",s=>{s.MaxUsers=1000;s.MaxPartitions=8;});
        var users=state.GetSession("A")!.UserList;
        bool fail=false;
        List<int> assignments=[];
        var mediator=Replies(request=>{
            if(fail && request is AccessCodeAttributeReadRequest {AccessCodeStart:251})
                return new SessionResponse {Success=false};
            IMessageData response=request switch {
                CommandRequestMessage {Request:NotificationLabelText l}=>new NotificationLabelText {
                    Labels=Enumerable.Range(l.Start,l.End-l.Start+1).Select(i=>$"Person {i}").ToArray()},
                AccessCodeReadRequest r=>new AccessCodeReadResponse {
                    AccessCodes=Enumerable.Range(r.AccessCodeStart,r.AccessCodeCount).Select(i=>i.ToString("D4")).ToArray()},
                AccessCodeAttributeReadRequest r=>new AccessCodeAttributeReadResponse {
                    Attributes=Enumerable.Repeat(PanelUserAttributes.CanBypassZone,r.AccessCodeCount).ToArray()},
                AccessCodePartitionAssignmentReadRequest r=>new AccessCodePartitionAssignmentReadResponse {
                    AccessCodeCount=r.AccessCodeCount,AccessCodeStart=r.AccessCodeStart,DataWidth=1,
                    PartitionBitmask=Enumerable.Repeat((byte)129,r.AccessCodeCount).ToArray()},
                UserCodeConfigurationReadRequest r=>new UserCodeConfigurationReadResponse {
                    CodeType=new UserCodeConfigurationReadResponse.UserCodeType[r.UserCodeCount]},
                _=>throw new NotSupportedException(request.GetType().Name)
            };
            if(request is AccessCodePartitionAssignmentReadRequest p)
                assignments.AddRange(Enumerable.Range(p.AccessCodeStart,p.AccessCodeCount));
            return new SessionResponse {Success=true,MessageData=response};
        });
        async Task<PanelAccessResult<PanelUserReadResult>> Scope(object?[] args)
        {
            Assert.False((bool)args[3]!);
            var action=(Func<CancellationToken,Task<PanelUserReadResult>>)args[4]!;
            return new(true,await action((CancellationToken)args[5]!));
        }
        var access=OfflineProxy.For<IPanelAccessCodeService>((name,args)=>name=="ExecuteAsync"
            ? Scope(args):throw new NotSupportedException(name));
        var service=new PanelUserService(mediator,state,access,NullLogger<PanelUserService>.Instance);
        Task<PanelUserReadResult> Read()=>service.ReadAllAsync("A","1234",default);
        Assert.True((await Read()).Success);
        Assert.Equal(Enumerable.Range(1,1000),assignments);
        Assert.Equal(1000,users.Users.Count);
        var last=users.Users[1000];
        Assert.Equal("1000",last.CodeValue);
        Assert.Equal("Person 1000",last.UserLabel);
        Assert.Equal(new byte[]{1,8},last.Partitions);
        Assert.Equal(PanelUserAttributes.CanBypassZone,last.Attributes);
        fail=true;
        Assert.False((await Read()).Success);
        Assert.Same(last,users.Users[1000]);
        Assert.False(users.IsReading);
        fail=false;
        Assert.True((await Read()).Success);
        Assert.NotSame(last,users.Users[1000]);
        Assert.False(users.IsReading);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    public async Task RejectedVirtualWriteKeepsPriorFlagsAndUnmappingBlocksStaleWrites(int slot)
    {
        state.UpdateSession("A",s=>{s.IsInitialized=true;s.ConnectionPhase=ConnectionPhase.Connected;});
        var panel=state.GetSession("A")!;
        var zones=panel.VirtualZones;
        var reply=new SectionReadResponse {SectionAddress=[560,(ushort)slot],SectionData=[0,128]};
        zones.Assign(slot,PanelControlsService.DecodeMapping(reply,slot,128));
        zones.Record(slot,128,VirtualZoneFlags.Open);
        int writes=0;
        var controls=new PanelControlsService(state,Replies(msg=>{
            if(msg is not VirtualZoneWrite) return new SessionResponse {Success=false};
            writes++;
            return new SessionResponse {Success=writes>1};
        }),null!,null!,NullLogger<PanelControlsService>.Instance);
        var flags=VirtualZoneFlags.Tamper|VirtualZoneFlags.LowBattery;
        Assert.Contains("rejected",await controls.WriteZone(panel,slot,128,flags));
        Assert.Equal(VirtualZoneFlags.Open,zones.LastSent(slot));
        await controls.WriteZone(panel,slot,128,flags);
        Assert.Equal(flags,zones.LastSent(slot));
        reply.SectionData=[0,0];
        zones.Assign(slot,PanelControlsService.DecodeMapping(reply,slot,128));
        Assert.Null(zones.LastSent(slot));
        Assert.Contains("unassigned",await controls.WriteZone(panel,slot,128,flags));
        Assert.Equal(2,writes);
    }

    [Theory]
    [InlineData(BannerRoute.Both,"0104010201040000010502")]
    [InlineData(BannerRoute.KeypadOnly,"00010201040000010502")]
    [InlineData(BannerRoute.PartitionOnly,"01040001040000010502")]
    public void TargetedUtf8Banner(BannerRoute route,string header)
    {
        var line=new string('é',16);
        var bytes=KeypadOutputs.Compose(3,2,route,line,line).Data;
        Assert.Equal(header+"40",Convert.ToHexString(bytes[..^64]));
        Assert.Equal(line+line,System.Text.Encoding.UTF8.GetString(bytes[^64..]));
        Assert.Throws<ArgumentException>(()=>KeypadOutputs.Compose(3,2,route,line+"a",""));
        Assert.Throws<ArgumentException>(()=>KeypadOutputs.Compose(3,2,route,"",line+"a"));
    }

    [Fact]
    public async Task BuzzerIsSessionScopedAndDisconnectedEmulatorRequiresFreshDisplay()
    {
        state.UpdateSession("A",_=>{});
        state.UpdateSession("B",_=>{});
        var old=state.GetSession("A")!.Keypad;
        var handler=new KeypadHandler(state,NullLogger<KeypadHandler>.Instance);
        var message=new PartitionBuzzerNotification {Partition=1,BuzzerType=3,Duration=10};
        var notification=new SessionNotification<PartitionBuzzerNotification>("A",message,DateTime.UtcNow);
        List<PartitionBuzzerNotification> heard=[];
        old.Buzzer+=(_,m)=>heard.Add(m);
        state.GetSession("B")!.Keypad.Buzzer+=(_,_)=>throw new InvalidOperationException();
        old.Begin(1,1,true,2);
        old.Finish(true,null,false);
        await handler.Handle(notification,default);
        state.RemoveSession("A");
        await handler.Handle(notification,default);
        Assert.Same(message,Assert.Single(heard));
        state.UpdateSession("A",_=>{});
        var fresh=state.GetSession("A")!.Keypad;
        Assert.NotSame(old,fresh);
        Assert.True(fresh.Begin(1,1,true,2));
        fresh.Finish(true,null,false);
        Assert.False(fresh.Snapshot.CanType);
        fresh.Receive(new KeypadLcd {Partition=1,Keypad=1,Data=[4,0,0,0,0,0,0,5,2,.."Ready"u8]},DateTime.UtcNow);
        Assert.True(fresh.Snapshot.CanType);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(33, 1, 1)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 64, 64)]
    [InlineData(1, 1, 1)]
    public async Task InvalidOrUnknownVirtualStatusNeverSends(int slot, int mask, int values)
    {
        state.UpdateSession("A",s=>{s.IsInitialized=true;s.ConnectionPhase=ConnectionPhase.Connected;});
        var panel=state.GetSession("A")!;
        panel.VirtualZones.Assign(1,10);
        int sent=0;
        var service=new PanelControlsService(state, Replies(_=>{sent++;return new SessionResponse();}),
            null!,null!,NullLogger<PanelControlsService>.Instance);
        var result=await service.UpdateZoneAsync(panel,slot,10,mask,values);
        Assert.False(result.Success);
        Assert.Equal(0,sent);
    }
}
