using DSC.TLink.ITv2.MediatR;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services;
using NeoHub.Services.Handlers;
using Xunit;

namespace NeoHub.Tests;

public class SessionReconnectTests
{
    private sealed class PendingRequest : IRequestHandler<SessionCommand, SessionResponse>
    {
        public TaskCompletionSource<SessionResponse> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SessionResponse> Handle(SessionCommand request, CancellationToken ct) => Reply.Task;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisconnectDuringCapabilitiesDoesNotRecreateOrInitializeAnotherSession(bool reconnect)
    {
        var services = new ServiceCollection();
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(PanelStateService).Assembly));
        var request = new PendingRequest();
        services.AddSingleton<IRequestHandler<SessionCommand,SessionResponse>>(request);
        await using var provider = services.BuildServiceProvider();
        var state = new PanelStateService(NullLogger<PanelStateService>.Instance);
        var handler = new PanelConfigurationHandler(provider.GetRequiredService<IMediator>(),state,
            null!,null!,NullLogger<PanelConfigurationHandler>.Instance);
        var pull = handler.Handle(new SessionConnectedNotification("bench"),CancellationToken.None);
        var original = state.GetSession("bench")!;
        Assert.Equal(0,original.ConfigLock.CurrentCount);
        state.RemoveSession("bench");
        if (reconnect) state.UpdateSession("bench", _ => { });
        request.Reply.SetResult(new SessionResponse { Success=false });
        await pull.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1,original.ConfigLock.CurrentCount);
        if (reconnect)
        {
            var current = state.GetSession("bench")!;
            Assert.False(current.IsInitialized);
            Assert.Equal(1,current.ConfigLock.CurrentCount);
        }
        else Assert.Null(state.GetSession("bench"));
    }

    [Fact]
    public async Task DisconnectWhileInitializationWaitsForLockLeavesOwnerAndReplacementAlone()
    {
        var state=new PanelStateService(NullLogger<PanelStateService>.Instance);
        state.UpdateSession("bench",_=>{});
        var original=state.GetSession("bench")!;
        await original.ConfigLock.WaitAsync();
        try
        {
            var handler=new PanelConfigurationHandler(null!,state,null!,null!,NullLogger<PanelConfigurationHandler>.Instance);
            var pull=handler.Handle(new SessionConnectedNotification("bench"),default);
            Assert.False(pull.IsCompleted);
            state.RemoveSession("bench");
            state.UpdateSession("bench",_=>{});
            await pull.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(0,original.ConfigLock.CurrentCount);
            var fresh=state.GetSession("bench")!;
            Assert.False(fresh.IsInitialized);
            Assert.Equal(1,fresh.ConfigLock.CurrentCount);
        }
        finally { original.ConfigLock.Release(); }
    }
}
