using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleFeedbackCalibrationV1015Rc29Tests
{
    [Fact]
    public void AudioGainIsClearlyRaisedOrderedAndClippingSafe()
    {
        var navigate=ConsoleAudioService.Headroom(ConsoleUiSound.Move);var back=ConsoleAudioService.Headroom(ConsoleUiSound.Back);var confirm=ConsoleAudioService.Headroom(ConsoleUiSound.Accept);var success=ConsoleAudioService.Headroom(ConsoleUiSound.Notification);var error=ConsoleAudioService.Headroom(ConsoleUiSound.Error);
        Assert.Equal(.16f,navigate);Assert.Equal(.66f,back);Assert.Equal(.76f,confirm);Assert.Equal(.84f,success);Assert.Equal(.92f,error);Assert.True(navigate<back&&back<confirm&&confirm<success&&success<error);Assert.InRange(error,0,1);
        var defaults=new ConsolePreferences();Assert.Equal(65,defaults.InterfaceVolume);Assert.InRange(error*defaults.InterfaceVolume/100f,0,.60f);
    }

    [Fact]
    public void HapticProfilesAreStrongerDistinctAndStillDiscretePulses()
    {
        var navigate=Assert.Single(XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Navigate));var back=Assert.Single(XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Back));var confirm=Assert.Single(XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Confirm));var success=XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.Success);var error=XInputFeedbackVibrationPattern.Profile(ConsoleHapticCue.WarningError);
        Assert.Equal((28,18,TimeSpan.FromMilliseconds(38),TimeSpan.Zero),navigate);Assert.Equal((38,22,TimeSpan.FromMilliseconds(48),TimeSpan.Zero),back);Assert.Equal((52,32,TimeSpan.FromMilliseconds(58),TimeSpan.Zero),confirm);
        Assert.Equal(2,success.Count);Assert.Equal((58,35), (success[1].Left,success[1].Right));Assert.Equal(2,error.Count);Assert.Equal((68,28),(error[0].Left,error[0].Right));Assert.Equal((36,65),(error[1].Left,error[1].Right));Assert.All(error,pulse=>Assert.InRange(pulse.Duration.TotalMilliseconds,1,70));
        Assert.Equal(65,new ConsolePreferences().VibrationIntensity);Assert.Equal(TimeSpan.FromMilliseconds(35),ConsoleFeedbackGate.NavigationCooldown);
    }

    [Fact]
    public async Task Rc28DefaultsMigrateButExplicitCalibrationIsPreserved()
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":12,\"InterfaceVolume\":35,\"VibrationIntensity\":30}");var migrated=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(14,migrated.SchemaVersion);Assert.Equal(65,migrated.InterfaceVolume);Assert.Equal(65,migrated.VibrationIntensity);
        await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":12,\"InterfaceVolume\":78,\"VibrationIntensity\":74}");var custom=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(78,custom.InterfaceVolume);Assert.Equal(74,custom.VibrationIntensity);
    }

    [Fact] public async Task MaximumConsoleIntensityRaisesMotorOutputWithoutOverflowAndStopsAtZero()
    {
        var old=new List<(ushort Left,ushort Right)>();var maximum=new List<(ushort Left,ushort Right)>();
        await new XInputFeedbackVibrationPattern((_,left,right)=>{old.Add((left,right));return 0;},(_,_)=>false).PlayAsync(0,ConsoleHapticCue.Confirm,100,default);
        await new XInputFeedbackVibrationPattern((_,left,right)=>{maximum.Add((left,right));return 0;},(_,_)=>false).PlayAsync(0,ConsoleHapticCue.Confirm,200,default);
        Assert.True(maximum[0].Left>old[0].Left);Assert.True(maximum[0].Right>old[0].Right);Assert.Equal((ushort.MaxValue,(ushort)Math.Round(ushort.MaxValue*.64,MidpointRounding.AwayFromZero)),maximum[0]);Assert.Equal(((ushort)0,(ushort)0),maximum[^1]);
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
