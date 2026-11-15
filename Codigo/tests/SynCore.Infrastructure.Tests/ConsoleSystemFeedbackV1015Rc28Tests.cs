using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSystemFeedbackV1015Rc28Tests
{
    [Fact]
    public async Task SensoryPreferencesPersistClampAndMigrateFromDormantLegacySetting()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();
        Assert.True(value.InterfaceSounds);Assert.True(value.InterfaceVibration);Assert.Equal(65,value.InterfaceVolume);Assert.Equal(65,value.VibrationIntensity);
        value.InterfaceSounds=false;value.InterfaceVolume=73;value.InterfaceVibration=false;value.VibrationIntensity=900;await service.SaveAsync(value);
        var restored=await service.LoadAsync();Assert.False(restored.InterfaceSounds);Assert.False(restored.InterfaceVibration);Assert.Equal(73,restored.InterfaceVolume);Assert.Equal(200,restored.VibrationIntensity);Assert.Equal(14,restored.SchemaVersion);
        await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":11,\"InterfaceVibration\":false,\"VibrationIntensity\":30}");
        Assert.True((await new ConsolePreferencesService(settings).LoadAsync()).InterfaceVibration);
    }

    [Fact]
    public void NavigationIsThrottledWhileDistinctActionsRemainImmediate()
    {
        var now=DateTimeOffset.Parse("2026-08-30T00:00:00Z");var gate=new ConsoleFeedbackGate(()=>now);
        Assert.True(gate.TryEnter(ConsoleFeedbackCue.Navigate));Assert.False(gate.TryEnter(ConsoleFeedbackCue.Navigate));now+=TimeSpan.FromMilliseconds(34);Assert.False(gate.TryEnter(ConsoleFeedbackCue.Navigate));now+=TimeSpan.FromMilliseconds(1);Assert.True(gate.TryEnter(ConsoleFeedbackCue.Navigate));
        Assert.True(gate.TryEnter(ConsoleFeedbackCue.Confirm));Assert.False(gate.TryEnter(ConsoleFeedbackCue.Confirm));Assert.True(gate.TryEnter(ConsoleFeedbackCue.WarningError));
    }

    [Fact]
    public async Task OnlyRealUserInteractionProducesFeedbackAndDisabledHapticsRemainSilent()
    {
        var preferences=new ConsolePreferences{InterfaceSounds=true,InterfaceVibration=true,VibrationIntensity=40};var sounds=new List<ConsoleUiSound>();var haptics=new FakeHaptics();
        using var feedback=new ConsoleSystemFeedback(sound=>{sounds.Add(sound);return true;},haptics,()=>preferences,()=>true);
        Assert.False(feedback.Play(ConsoleFeedbackCue.Navigate));Assert.Empty(sounds);Assert.Empty(haptics.Cues);
        using(feedback.BeginUserInteraction(ConsoleAction.Right)){feedback.Play(ConsoleFeedbackCue.Navigate);}
        await feedback.PendingHaptics;Assert.Equal([ConsoleUiSound.Move],sounds);Assert.Equal([ConsoleHapticCue.Navigate],haptics.Cues);
        preferences.InterfaceSounds=false;preferences.InterfaceVibration=false;using(feedback.BeginUserInteraction(ConsoleAction.Accept)){}
        await feedback.PendingHaptics;Assert.Single(sounds);Assert.Single(haptics.Cues);
        feedback.ControllerConnectionChanged(false);Assert.True(haptics.StopCount>0);
        var keyboardHaptics=new FakeHaptics();using var keyboardFeedback=new ConsoleSystemFeedback(_=>true,keyboardHaptics,()=>new ConsolePreferences{InterfaceVibration=true},()=>false);using(keyboardFeedback.BeginUserInteraction(ConsoleAction.Accept)){}await keyboardFeedback.PendingHaptics;Assert.Empty(keyboardHaptics.Cues);
    }

    [Fact]
    public async Task HapticProfilesAreShortDistinctAndAlwaysFinishAtZero()
    {
        foreach(var cue in Enum.GetValues<ConsoleHapticCue>())
        {
            var calls=new List<(ushort Left,ushort Right)>();var pattern=new XInputFeedbackVibrationPattern((_,left,right)=>{calls.Add((left,right));return 0;},(_,_)=>false);
            await pattern.PlayAsync(0,cue,100,CancellationToken.None);Assert.NotEmpty(calls);Assert.Equal((0,0),calls[^1]);Assert.Contains(calls,value=>value.Left>0||value.Right>0);
        }
        Assert.Single(XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Navigate));Assert.Equal(2,XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Success).Count);Assert.Equal(2,XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.WarningError).Count);
    }

    [Fact]
    public async Task DisconnectCancelsActivePulseAndForcesMotorsOff()
    {
        var haptics=new BlockingHaptics();var preferences=new ConsolePreferences{InterfaceSounds=false,InterfaceVibration=true,VibrationIntensity=30};using var feedback=new ConsoleSystemFeedback(_=>false,haptics,()=>preferences,()=>true);
        using(feedback.BeginUserInteraction(ConsoleAction.Accept)){}await haptics.Started.Task.WaitAsync(TimeSpan.FromSeconds(1));feedback.ControllerConnectionChanged(false);await feedback.PendingHaptics.WaitAsync(TimeSpan.FromSeconds(1));Assert.True(haptics.Cancelled);Assert.True(haptics.StopCount>0);
    }

    [Fact]
    public void ConsoleUsesSharedFeedbackAndExposesRequestedSettingsWithoutProgrammaticFocusNoise()
    {
        var codigo=FindCodigo();var model=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));var window=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var provider=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","GamepadInputProvider.cs"));
        Assert.Contains("Respuesta háptica",model);Assert.Contains("Intensidad háptica",model);Assert.Contains("BeginUserFeedback",window);Assert.Contains("HandleUserAction",window);Assert.Contains("feedback.Play(ConsoleFeedbackCue.Navigate)",model);Assert.Contains("PlayConsoleFeedbackVibrationAsync",provider);Assert.Contains("StopConsoleVibration",provider);
    }

    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class FakeHaptics:IConsoleFeedbackVibrationProvider
    {
        public List<ConsoleHapticCue> Cues{get;}=[];public int StopCount{get;private set;}
        public Task PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue cue,int intensity,CancellationToken ct=default){Cues.Add(cue);return Task.CompletedTask;}
        public void StopConsoleVibration()=>StopCount++;
    }
    private sealed class BlockingHaptics:IConsoleFeedbackVibrationProvider
    {
        public TaskCompletionSource<bool> Started{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public bool Cancelled{get;private set;}public int StopCount{get;private set;}
        public async Task PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue cue,int intensity,CancellationToken ct=default){Started.TrySetResult(true);try{await Task.Delay(Timeout.InfiniteTimeSpan,ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){Cancelled=true;throw;}}
        public void StopConsoleVibration()=>StopCount++;
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
