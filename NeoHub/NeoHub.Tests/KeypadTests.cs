using MudBlazor.Services;
using Microsoft.JSInterop;
using DSC.TLink.ITv2.Messages;
using NeoHub.Services.Models;
using Xunit;
using MediatR;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NeoHub.Services;
using DSC.TLink.ITv2.MediatR;
using System.Text.RegularExpressions;

namespace NeoHub.Tests;

public class KeypadTests
{
    private sealed class StaticJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => default;
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => default;
    }

    private readonly KeypadDisplay display = new();

    [Fact]
    public async Task NotificationsReachAllThirtyTwoRenderedCellsAndDisconnectClearsScreen()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime, StaticJs>();
        services.AddMudServices();
        services.AddSingleton<IPanelStateService, PanelStateService>();
        services.AddSingleton<PanelControlsService>(sp => new(sp.GetRequiredService<IPanelStateService>(), sp.GetRequiredService<IMediator>(), null!, null!, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PanelControlsService>>()));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(PanelStateService).Assembly));
        await using var provider = services.BuildServiceProvider();
        var panel = provider.GetRequiredService<IPanelStateService>();
        panel.UpdateSession("BENCH", s =>
        {
            s.IsInitialized = true;
            s.ConnectionPhase = ConnectionPhase.Connected;
            s.MaxPartitions = 8;
            s.Keypad.Begin(1, 1, true, 2);
            s.Keypad.Finish(true, null, false);
        });
        var mediator = provider.GetRequiredService<IMediator>();
        await mediator.Publish(new SessionNotification<KeypadLcd>("BENCH", new KeypadLcd
        {
            Partition = 1, Keypad = 1, Data = [4,0,0,0,0,0,0,5,2, .."Ready"u8]
        }, DateTime.UtcNow));
        await mediator.Publish(new SessionNotification<KeypadLed>("BENCH", new KeypadLed
        {
            Partition = 1, Keypad = 1, Data = [1,1]
        }, DateTime.UtcNow));
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<MudBlazor.MudPopoverProvider>());
        async Task<string> Render() => await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<NeoHub.Components.Pages.VirtualKeypad>()).ToHtmlString());
        var html = await Render();
        Assert.Contains("Send Banner", html);
        Assert.Contains("Keypad buzzer", html);
        Assert.DoesNotContain("Sweep", html);
        Assert.Contains("Stop monitoring", html);
        Assert.Contains("Enable keys", html);
        Assert.Equal(22, Regex.Matches(html, @"<button[^>]*data-key=[^>]*disabled").Count);
        Assert.Contains("HS2LCD", html);
        Assert.Contains("value=\"Emulator\"", html);
        Assert.Contains("mud-input", html);
        Assert.DoesNotContain("<select", html);
        Assert.Contains("Also display on emulator", html);
        Assert.Contains("Display received", html);
        var lcd = Regex.Match(html, @"<div class=""screen""[^>]*>(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        var cells = Regex.Matches(lcd, @"<span[^>]*>(.*?)</span>");
        Assert.Equal(32, cells.Count);
        Assert.Equal("Ready".PadRight(32), string.Concat(cells.Select(c => c.Groups[1].Value)));
        Assert.Contains("class=\"on\"", html);
        panel.RemoveSession("BENCH");
        var offline = await Render();
        Assert.Contains("No panels connected", offline);
        Assert.DoesNotContain("Display received", offline);
        panel.UpdateSession("SECOND", s => { s.IsInitialized=true; s.ConnectionPhase=ConnectionPhase.Connected; });
        Assert.Contains("value=\"Emulator\"", await Render());
        panel.UpdateSession("SECOND", s =>
        {
            s.Keypad.Begin(1, 1, true, 1);
            s.Keypad.Finish(true, null, false);
        });
        Assert.Contains("value=\"Monitor\"", await Render());
    }
    private void Text(params byte[] data) => display.Receive(
        new KeypadLcd { Partition = 1, Keypad = 1, Data = data }, DateTime.UtcNow);

    [Fact]
    public void AppliesPatchesDuringStartAndClearsOnStop()
    {
        Assert.True(display.Begin(1,1,true));
        Text(4, 1,0,0,0, 0,0, 2,2, 65,66);
        Assert.Equal(1u,display.Snapshot.Blink);
        display.Finish(true,null,false);
        Text(0,1,15,2,3,0,67);
        Assert.Equal("AB" + new string(' ',29) + "C", display.Snapshot.Text);
        Assert.Equal(2,display.Snapshot.Screens);
        Assert.True(display.Begin(1,1,false));
        display.Finish(false,null,false);
        Text(0,0,0,1,2,65);
        Assert.False(display.Snapshot.Selected);
        Assert.Equal(new string(' ',32),display.Snapshot.Text);
    }

    [Fact]
    public void IsolatesPartitionsKeypadsAndRejectsMalformedData()
    {
        display.Begin(1,1,true);
        display.Receive(new KeypadLed { Partition = 2, Keypad = 1, Data = [1,1] },DateTime.UtcNow);
        display.Receive(new KeypadLcd { Partition = 1, Keypad = 2, Data = [0,0,0,1,2,65] },DateTime.UtcNow);
        Assert.Null(display.Snapshot.LastUpdate);
        Text(0,0,0,1,2,65);
        Text(4,0);
        Text(0,1,15,2,2,65,66);
        Text(0,0,0,1,3,0);
        Text(0,0,0,3,2,65);
        Assert.Equal(4,display.Snapshot.Rejected);
        Assert.Equal(1,display.Snapshot.Screens);
        Assert.Equal('A',display.Snapshot.Text[0]);
    }

    [Fact]
    public void CursorAndIndicatorsAreIndependent()
    {
        display.Begin(1,1,true);
        display.Receive(new KeypadCursor { Partition=1,Keypad=1,Data=[2,1,3] },DateTime.UtcNow);
        display.Receive(new KeypadLed { Partition=1,Keypad=1,Data=[5,2] },DateTime.UtcNow);
        Assert.Equal(19,display.Snapshot.Cursor);
        Assert.True(display.Snapshot.Block);
        Assert.Null(display.Snapshot.Indicators[0]);
        Assert.Equal((byte)2,display.Snapshot.Indicators[4]);
    }

    [Fact]
    public void OnlyOneMonitorAndTimeoutAllowsStop()
    {
        Assert.True(display.Begin(1,1,true));
        Assert.False(display.Begin(2,1,true));
        display.Finish(true,"timeout",true);
        Assert.False(display.Begin(2,1,false));
        Assert.True(display.Begin(1,1,false));
        display.Finish(false,null,false);
        Assert.True(display.Begin(2,1,true));
        display.Finish(true,"denied",false);
        Assert.False(display.Snapshot.Selected);
    }
    [Fact]
    public void MatrixCoversPrintableAscii()
    {
        for (char c = '!'; c <= '~'; c++)
            Assert.NotEmpty(NeoHub.Components.Pages.LcdGlyph.PathFor(c)!);
        Assert.Equal("", NeoHub.Components.Pages.LcdGlyph.PathFor(' '));
        Assert.Null(NeoHub.Components.Pages.LcdGlyph.PathFor('é'));
    }

    [Fact]
    public void OnlyConfirmedEmulatorWithDisplayCanType()
    {
        var active = new KeypadFrame { Mode = 2, Number = 1, Screens = 1 };
        Assert.True(active.CanType);
        Assert.False((active with { Mode = 1 }).CanType);
        Assert.False((active with { Pending = true }).CanType);
        Assert.False((active with { Error = "timeout" }).CanType);
        Assert.False((active with { Screens = 0 }).CanType);
        Assert.False((active with { Number = 0 }).CanType);
        Assert.Same(active.Activation, (active with { Screens = 2 }).Activation);
        display.Begin(1,1,true,2);
        display.Finish(true,null,false);
        var original = display.Snapshot.Activation;
        display.Begin(1,1,false);
        display.Finish(false,null,false);
        display.Begin(1,1,true,2);
        Assert.NotSame(original, display.Snapshot.Activation);
    }
    [Fact]
    public void RealWireCellsAloneDetermineLcdText()
    {
        display.Begin(1,1,true,2);
        display.Finish(true,null,false);
        foreach(var raw in new[]{"12345".PadRight(16)+"67890".PadRight(16), "0".PadLeft(11).PadRight(32)})
        {
            var data = System.Text.Encoding.BigEndianUnicode.GetBytes(raw);
            Text([4,0,0,0,0,0,0,64,3,..data]);
            Assert.Equal(raw,display.Snapshot.Text);
            var shape = NeoHub.Services.Handlers.KeypadHandler.InspectLcd(data,3);
            Assert.Equal(raw.Trim().Length == 1 ? 1 : 10,shape.Count);
            Assert.Equal(raw.Trim().Length == 1 ? 10 : 20,shape.Last);
        }
    }

    [Fact]
    public void LightBarAndScreenChangesDoNotOverwriteOtherLeds()
    {
        display.Begin(1,1,true,2);
        display.Finish(true,null,false);
        void Led(byte id,byte state) => display.Receive(new KeypadLed {
            Partition=1,Keypad=1,Data=[id,state]
        },DateTime.UtcNow);
        Led(1,1); Led(2,0); Led(5,2); Led(9,1); Led(10,1);
        Text(0,0,0,1,2,65);
        Assert.Equal(new byte?[]{1,0,null,null,2,null,null,null,1,1,null},display.Snapshot.Indicators);
        Led(1,0); Led(5,0); Led(9,0);
        Assert.Equal(new byte?[]{0,0,null,null,0,null,null,null,0,1,null},display.Snapshot.Indicators);
    }
}
