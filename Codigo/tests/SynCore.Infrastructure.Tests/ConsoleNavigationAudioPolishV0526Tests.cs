using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleNavigationAudioPolishV0526Tests
{
    [Fact]
    public void RapidMovementAndDuplicateActionsAreDebouncedWithoutBlockingNavigation()
    {
        var now=DateTimeOffset.Parse("2026-08-15T00:00:00Z");var gate=new ConsoleUiSoundGate(()=>now);
        Assert.True(gate.TryEnter(ConsoleUiSound.Move));Assert.True(gate.TryEnter(ConsoleUiSound.Move));
        now+=TimeSpan.FromMilliseconds(89);Assert.True(gate.TryEnter(ConsoleUiSound.Move));now+=TimeSpan.FromMilliseconds(1);Assert.True(gate.TryEnter(ConsoleUiSound.Move));
        Assert.True(gate.TryEnter(ConsoleUiSound.Accept));Assert.False(gate.TryEnter(ConsoleUiSound.Accept));now+=TimeSpan.FromMilliseconds(120);Assert.True(gate.TryEnter(ConsoleUiSound.Accept));
    }

    [Fact]
    public void LogicalActionsRemainIndependentAcrossControllerFamilies()
    {
        foreach(var family in new[]{ConsoleControllerFamily.XboxXInput,ConsoleControllerFamily.PlayStation,ConsoleControllerFamily.Nintendo,ConsoleControllerFamily.GenericHid})
        {
            Assert.NotEmpty(ConsoleInputBindings.ControllerGlyph(ConsoleAction.Accept,family));Assert.NotEmpty(ConsoleInputBindings.ControllerGlyph(ConsoleAction.Back,family));
        }
        Assert.Contains(ConsoleUiSound.Menu,Enum.GetValues<ConsoleUiSound>());Assert.Contains(ConsoleUiSound.Error,Enum.GetValues<ConsoleUiSound>());
    }

    [Fact]
    public async Task InterfaceSoundAndVolumePreferencesPersistAndNormalize()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();value.InterfaceSounds=false;value.InterfaceVolume=73;await service.SaveAsync(value);var restored=await service.LoadAsync();Assert.False(restored.InterfaceSounds);Assert.Equal(73,restored.InterfaceVolume);
        restored.InterfaceVolume=900;await service.SaveAsync(restored);Assert.Equal(100,(await service.LoadAsync()).InterfaceVolume);
    }

    [Fact]
    public void MenuErrorNotificationAndNavigationUsePreloadedOwnedResources()
    {
        var codigo=FindCodigo();var service=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","ConsoleAmbientSound.cs"));var viewModel=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("ConsoleUiSound.Menu=>\"menu.wav\"",service);Assert.Contains("if(name==\"menu.wav\")GenerateMenuSound(memory)",service);Assert.DoesNotContain("else if(name==\"menu.wav\")GenerateMenuSound(memory)",service);Assert.Contains("ConsoleUiSound.Error=>\"error.wav\"",service);Assert.Contains("ActionCooldown=TimeSpan.FromMilliseconds(120)",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);Assert.Contains("NotifyUnavailableAction",viewModel);
        Assert.Contains("Sonidos de interfaz",File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs")));Assert.Contains("Volumen de interfaz",File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs")));
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
