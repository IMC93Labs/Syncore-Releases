using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PerformanceOverlayShortcutV0533Tests
{
    [Fact]
    public void AfterburnerToggleHotkeyIsDetectedWithoutChangingConfiguration()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var service=tree.Service(sender);var status=service.Inspect("Automático");
        Assert.True(status.Available);Assert.True(status.Configured);Assert.Equal(0x79,status.Hotkey!.VirtualKey);Assert.Equal("F10",status.Hotkey.Display);Assert.Equal("OSDToggleHotkey=00000079h",File.ReadAllText(tree.Config));
    }

    [Fact]
    public void MissingSoftwareAndMissingHotkeyAreReportedWithoutSending()
    {
        var sender=new FakeSender();var missing=new PerformanceOverlayService(sender,[Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))],[Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))]);
        Assert.False(missing.Inspect("Automático").Available);Assert.False((awaitResult(missing.ToggleAsync(true,true,"Automático"))).Sent);Assert.Equal(0,sender.Count);
        using var tree=new OverlayTree("OSDToggleHotkey=00000000h");Assert.False(tree.Service(sender).Inspect("Automático").Configured);
        static PerformanceOverlayToggleResult awaitResult(Task<PerformanceOverlayToggleResult> task)=>task.GetAwaiter().GetResult();
    }

    [Fact]
    public async Task InstalledButStoppedOverlayDoesNotSendHotkeys()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var service=tree.Service(sender,running:false);

        var result=await service.ToggleAsync(true,true,"Automático");

        Assert.False(result.Sent);Assert.Contains("ejecución",result.Message);Assert.Equal(0,sender.Count);
    }

    [Fact]
    public async Task ToggleRequiresEnabledSettingAndRunningGame()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var service=tree.Service(sender);
        Assert.False((await service.ToggleAsync(false,true,"Automático")).Sent);Assert.False((await service.ToggleAsync(true,false,"Automático")).Sent);Assert.Equal(0,sender.Count);
        Assert.True((await service.ToggleAsync(true,true,"Automático")).Sent);Assert.Equal(1,sender.Count);Assert.Equal("F10",sender.Last!.Display);
    }

    [Fact]
    public async Task RtssDirectApiTogglesTheVisibleFlagWithoutRequiringAKeyboardHotkey()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000000h");var sender=new FakeSender();var direct=new FakeRtssController(0);

        var first=await tree.Service(sender,rtssOsdController:direct).ToggleAsync(true,true,"Automático");
        var second=await tree.Service(sender,rtssOsdController:direct).ToggleAsync(true,true,"Automático");

        Assert.True(first.Sent);Assert.True(second.Sent);Assert.Equal(2,direct.Count);Assert.Equal((uint)0,direct.Calls[0].Before);Assert.Equal(WindowsRtssOsdController.OsdVisibleFlag,direct.Calls[0].After);Assert.Equal(WindowsRtssOsdController.OsdVisibleFlag,direct.Calls[1].Before);Assert.Equal((uint)0,direct.Calls[1].After);Assert.Equal(0,sender.Count);
    }

    [Fact]
    public async Task KeyboardHotkeyIsUsedOnlyWhenRtssDirectExportsAreUnavailable()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var unavailable=new FakeRtssController(apiAvailable:false);

        var result=await tree.Service(sender,rtssOsdController:unavailable).ToggleAsync(true,true,"Automático");

        Assert.True(result.Sent);Assert.Equal(1,unavailable.Count);Assert.Equal(1,sender.Count);Assert.Equal("F10",sender.Last!.Display);
    }

    [Fact]
    public async Task DirectRtssFailureDoesNotFallBackToKeyboardWhenTheApiIsAvailable()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var failed=new FakeRtssController(apiAvailable:true,sent:false);

        var result=await tree.Service(sender,rtssOsdController:failed).ToggleAsync(true,true,"Automático");

        Assert.False(result.Sent);Assert.Equal(1,failed.Count);Assert.Equal(0,sender.Count);
    }

    [Fact]
    public void XboxStartAndBackChordFiresOnceOnlyAfterBothButtonsAreReleased()
    {
        var processor=new GamepadStateProcessor(new Clock());var start=GamepadStateProcessor.XInputGamepadStart;var view=GamepadStateProcessor.XInputGamepadBack;
        Assert.Empty(processor.Process(new(0,0,0)));
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(start,0,0)));
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new((ushort)(start|view),0,0)));
        Assert.Empty(processor.Process(new((ushort)(start|view),0,0)));
        Assert.Empty(processor.Process(new(start,0,0)));
        Assert.Empty(processor.Process(new((ushort)(start|view),0,0)));
        Assert.Empty(processor.Process(new(view,0,0)));
        Assert.Empty(processor.Process(new(0,0,0)));
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new((ushort)(start|view),0,0)));
        Assert.Empty(processor.Process(new((ushort)(start|view),0,0)));
        Assert.Empty(processor.Process(new(0,0,0)));
        _=processor.Process(new(start,0,0));
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new((ushort)(start|view),0,0)));
    }

    [Fact]
    public void XboxStartThenBackOrBackThenStartWithinChordWindowActivatesExactlyOnce()
    {
        var clock=new AdjustableClock();var processor=new GamepadStateProcessor(clock);var start=GamepadStateProcessor.XInputGamepadStart;var view=GamepadStateProcessor.XInputGamepadBack;
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(start,0,0)));clock.Advance(80);
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new(view,0,0)));
        Assert.Empty(processor.Process(new(0,0,0)));clock.Advance(20);
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(view,0,0)));clock.Advance(80);
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new(start,0,0)));
    }

    [Fact]
    public void XboxSeparatedPartialPressesAndGuideBitNeverActivateOverlay()
    {
        var clock=new AdjustableClock();var processor=new GamepadStateProcessor(clock);var start=GamepadStateProcessor.XInputGamepadStart;var view=GamepadStateProcessor.XInputGamepadBack;
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(start,0,0)));clock.Advance((int)GamepadStateProcessor.PerformanceOverlayChordWindow.TotalMilliseconds+1);
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(view,0,0)));processor.Process(new(0,0,0));
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(0x0400,0,0)));
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new((ushort)(0x0400|start),0,0)));
    }

    [Fact]
    public async Task FiveCompleteXboxChordsUseTheConfiguredF10ExactlyFiveTimes()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=00000079h");var sender=new FakeSender();var service=tree.Service(sender);var processor=new GamepadStateProcessor(new Clock());var chord=(ushort)(GamepadStateProcessor.XInputGamepadStart|GamepadStateProcessor.XInputGamepadBack);
        for(var index=0;index<5;index++){foreach(var action in processor.Process(new(chord,0,0)).Where(value=>value==ConsoleAction.PerformanceOverlay))Assert.True((await service.ToggleAsync(true,true,"Automático")).Sent);processor.Process(new(0,0,0));}
        Assert.Equal(5,sender.Count);Assert.Equal("F10",sender.Last!.Display);
    }

    [Fact]
    public async Task XboxChordUsesTheConfiguredAfterburnerHotkeyInsteadOfF10()
    {
        using var tree=new OverlayTree("OSDToggleHotkey=0000007Ah");var sender=new FakeSender();var service=tree.Service(sender);var processor=new GamepadStateProcessor(new Clock());var chord=(ushort)(GamepadStateProcessor.XInputGamepadStart|GamepadStateProcessor.XInputGamepadBack);

        foreach(var action in processor.Process(new(chord,0,0)).Where(value=>value==ConsoleAction.PerformanceOverlay))Assert.True((await service.ToggleAsync(true,true,"Automático")).Sent);

        Assert.Equal(1,sender.Count);Assert.Equal("F11",sender.Last!.Display);
    }

    [Fact]
    public void ChordWorksInEitherOrderAndResetsAfterControllerReconnect()
    {
        var processor=new GamepadStateProcessor(new Clock());
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(0x0020,0,0)));
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new(0x0030,0,0)));
        processor.Reset();
        Assert.DoesNotContain(ConsoleAction.PerformanceOverlay,processor.Process(new(0x0010,0,0)));
        Assert.Equal([ConsoleAction.PerformanceOverlay],processor.Process(new(0x0030,0,0)));
    }

    [Theory]
    [InlineData(ConsoleControllerFamily.PlayStation,9,10)]
    [InlineData(ConsoleControllerFamily.Nintendo,9,10)]
    [InlineData(ConsoleControllerFamily.GenericHid,7,8)]
    public void LogicalChordIsPreparedForEveryControllerProfile(ConsoleControllerFamily family,int view,int menu)
    {
        var physical=(1u<<(view-1))|(1u<<(menu-1));Assert.Equal(0x0030,ControllerProfiles.MapButtons(physical,family)&0x0030);
        Assert.Equal(ConsoleAction.PerformanceOverlay,ConsoleInputBindings.FromSimulatedButton("PERFORMANCE_OVERLAY"));
    }

    [Fact]
    public async Task PreferencePersistsLocallyAndManualCombinationIsSupported()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();Assert.True(value.PerformanceOverlayShortcut);
        value.PerformanceOverlayShortcutConfigured=true;value.PerformanceOverlayShortcut=false;value.PerformanceOverlayHotkey="Ctrl+F11";await service.SaveAsync(value);var restored=await service.LoadAsync();Assert.False(restored.PerformanceOverlayShortcut);Assert.True(restored.PerformanceOverlayShortcutConfigured);Assert.Equal("Ctrl+F11",restored.PerformanceOverlayHotkey);
        var hotkey=PerformanceOverlayService.ParseDisplayHotkey(restored.PerformanceOverlayHotkey)!;Assert.True(hotkey.Control);Assert.Equal(0x7A,hotkey.VirtualKey);
    }

    [Fact]
    public async Task LegacyPreferencesWithoutAnExplicitOverlayChoiceAreMigratedEnabled()
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":8,\"PerformanceOverlayShortcut\":false}");
        var restored=await new ConsolePreferencesService(settings).LoadAsync();
        Assert.True(restored.PerformanceOverlayShortcut);Assert.False(restored.PerformanceOverlayShortcutConfigured);Assert.Equal(14,restored.SchemaVersion);
    }

    [Fact]
    public void SendInputUsesTheNativeInputUnionSizeAndBuildsAValidKeyDownUpPair()
    {
        var expectedInputSize=IntPtr.Size==8?40:28;var expectedKeyboardSize=IntPtr.Size==8?24:16;
        Assert.Equal(expectedInputSize,WindowsPerformanceHotkeySender.NativeInputSize);Assert.Equal(expectedKeyboardSize,WindowsPerformanceHotkeySender.NativeKeyboardInputSize);
        var inputs=WindowsPerformanceHotkeySender.DescribeKeyStroke(new PerformanceHotkey(0x79));
        Assert.Equal(2,inputs.Count);Assert.Equal((uint)1,inputs[0].Type);Assert.Equal((ushort)0x79,inputs[0].VirtualKey);Assert.Equal((ushort)0,inputs[0].ScanCode);Assert.Equal((uint)0,inputs[0].Flags);Assert.Equal((uint)2,inputs[1].Flags);
    }

    [Fact]
    public void PhysicalScanCodeKeyPressSeparatesDownUpAndUsesTheConfiguredHoldDuration()
    {
        var inputs=WindowsPerformanceHotkeySender.DescribeKeyStroke(new PerformanceHotkey(0x79),0x44);

        Assert.Equal(TimeSpan.FromMilliseconds(75),WindowsPerformanceHotkeySender.PhysicalKeyHoldDuration);
        Assert.Equal(2,inputs.Count);
        Assert.All(inputs,input=>{Assert.Equal((uint)1,input.Type);Assert.Equal((ushort)0x79,input.VirtualKey);Assert.Equal((ushort)0x44,input.ScanCode);});
        Assert.Equal((uint)0,inputs[0].Flags);
        Assert.Equal((uint)2,inputs[1].Flags);
    }

    [Fact]
    public void IntegrationDoesNotChangeGameFocusLaunchOrReturn()
    {
        var root=FindCodigo();var service=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","PerformanceOverlayService.cs"));var console=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));
        foreach(var forbidden in new[]{"SetForegroundWindow","ShowWindow","WriteAllText","MemorySharp","CreateRemoteThread"})Assert.DoesNotContain(forbidden,service,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("source.HasActiveSession",console);Assert.Contains("gameReturn.TryComplete",console);Assert.Contains("RestoreConsoleAfterGameAsync",console);Assert.Contains("gameWindowActivation.ActivateAsync",console);
    }

    [Fact]
    public void RtssUiUsesDirectControlAndRuntimeDiagnosticsStayHighLevel()
    {
        var root=FindCodigo();var viewModel=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellViewModel.cs"));var gamepad=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","GamepadInputProvider.cs"));var overlay=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","PerformanceOverlayService.cs"));

        Assert.Contains("muestra u oculta el overlay seleccionado",viewModel);Assert.Contains("Tecla de compatibilidad de RTSS",viewModel);Assert.DoesNotContain("Reutiliza Toggle On-Screen Display",viewModel);
        Assert.Contains("directRtss.ToggleAsync",overlay);Assert.Contains("hotkeyFallback",overlay);Assert.DoesNotContain("sendInputLayout",overlay);Assert.DoesNotContain("GetAsyncKeyState",overlay);
        Assert.DoesNotContain("TraceProbe",gamepad);Assert.DoesNotContain("ControllerRuntimeDiagnostics.Write(\"Probe\"",gamepad);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class Clock:IMonotonicGamepadClock{public TimeSpan Now=>TimeSpan.Zero;}
    private sealed class AdjustableClock:IMonotonicGamepadClock{public TimeSpan Now{get;private set;}public void Advance(int milliseconds)=>Now+=TimeSpan.FromMilliseconds(milliseconds);}
    private sealed class FakeSender:IPerformanceHotkeySender{public int Count;public PerformanceHotkey? Last;public Task<bool> SendAsync(PerformanceHotkey hotkey,CancellationToken ct=default){Count++;Last=hotkey;return Task.FromResult(true);}}
    private sealed class OverlayTree:IDisposable
    {
        public string Root { get; }=Path.Combine(Path.GetTempPath(),"gsh-overlay-"+Guid.NewGuid().ToString("N"));public string Afterburner=>Path.Combine(Root,"ab");public string Rtss=>Path.Combine(Root,"rtss");public string Config=>Path.Combine(Afterburner,"Profiles","MSIAfterburner.cfg");
        public OverlayTree(string config){Directory.CreateDirectory(Path.GetDirectoryName(Config)!);Directory.CreateDirectory(Rtss);File.WriteAllText(Path.Combine(Afterburner,"MSIAfterburner.exe"),"");File.WriteAllText(Path.Combine(Rtss,"RTSS.exe"),"");File.WriteAllText(Config,config);}
        public PerformanceOverlayService Service(IPerformanceHotkeySender sender,bool running=true,IRtssOsdController? rtssOsdController=null)=>new(sender,[Afterburner],[Rtss],_=>running,rtssOsdController);public void Dispose(){if(Directory.Exists(Root))Directory.Delete(Root,true);}
    }
    private sealed class FakeRtssController(uint flags=0,bool apiAvailable=true,bool sent=true):IRtssOsdController
    {
        private uint flags=flags;private readonly bool apiAvailable=apiAvailable;private readonly bool sent=sent;public int Count;public List<(uint Before,uint After)> Calls { get; }=[];
        public Task<RtssOsdToggleResult> ToggleAsync(string rtssRoot,CancellationToken ct=default)
        {
            Count++;var before=flags;var completed=apiAvailable&&sent;if(completed)flags^=WindowsRtssOsdController.OsdVisibleFlag;Calls.Add((before,flags));return Task.FromResult(new RtssOsdToggleResult(apiAvailable,completed,before,flags,Path.Combine(rtssRoot,"RTSSHooks64.dll"),completed?"ok":"failed"));
        }
        public Task<RtssOsdToggleResult> SetVisibleAsync(string rtssRoot,bool visible,CancellationToken ct=default)
        {
            Count++;var before=flags;var completed=apiAvailable&&sent;if(completed)flags=visible?flags|WindowsRtssOsdController.OsdVisibleFlag:flags&~WindowsRtssOsdController.OsdVisibleFlag;Calls.Add((before,flags));return Task.FromResult(new RtssOsdToggleResult(apiAvailable,completed,before,flags,Path.Combine(rtssRoot,"RTSSHooks64.dll"),completed?"ok":"failed"));
        }
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task DeleteAsync(string key,CancellationToken ct=default){values.Remove(key);return Task.CompletedTask;}
    }
}
