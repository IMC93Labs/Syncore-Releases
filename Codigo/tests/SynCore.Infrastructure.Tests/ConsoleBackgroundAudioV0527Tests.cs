using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleBackgroundAudioV0527Tests
{
    [Fact]
    public async Task CompatibleCustomAudioValidatesAndMissingOrInvalidAudioDoesNot()
    {
        var codigo=FindCodigo();var valid=Path.Combine(codigo,"Assets","Console","Audio","ambient-loop.wav");var invalid=Path.Combine(Path.GetTempPath(),"gsh-invalid-audio-"+Guid.NewGuid().ToString("N")+".wav");
        await File.WriteAllTextAsync(invalid,"not audio");try{Assert.True(await ConsoleAudioService.ValidateAmbientFileAsync(valid));Assert.False(await ConsoleAudioService.ValidateAmbientFileAsync(invalid));File.Delete(invalid);Assert.False(await ConsoleAudioService.ValidateAmbientFileAsync(invalid));}finally{if(File.Exists(invalid))File.Delete(invalid);}
    }

    [Fact]
    public async Task AmbientToggleVolumeAndLocalPathPersistIndependently()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();value.AmbientMusic=false;value.MusicVolume=61;value.CustomAmbientAudioPath=Path.Combine(Path.GetTempPath(),"local-only.mp3");await service.SaveAsync(value);var restored=await service.LoadAsync();
        Assert.False(restored.AmbientMusic);Assert.Equal(61,restored.MusicVolume);Assert.Equal(Path.GetFullPath(value.CustomAmbientAudioPath),restored.CustomAmbientAudioPath);
        var remote=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.Infrastructure","RemoteLibraryServices.cs"));Assert.DoesNotContain("CustomAmbientAudioPath",remote);
    }

    [Fact]
    public void SettingsExposeSelectionRestoreAndIndependentAmbientControls()
    {
        var codigo=FindCodigo();var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellView.xaml"));var viewModel=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));
        foreach(var text in new[]{"Sonido ambiente","Volumen ambiente","Sonido personalizado"})Assert.Contains(text,viewModel);
        Assert.Contains("ChangeAmbientSoundRequested",viewModel);Assert.Contains("RestoreDefaultAmbientAsync",viewModel);Assert.Contains("CustomAmbientAudioPath=null",viewModel);
    }

    [Fact]
    public void AmbientLifecycleUsesOneOutputFadesAndFallsBackWithoutTouchingUiSounds()
    {
        var codigo=FindCodigo();var audio=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","ConsoleAmbientSound.cs"));
        Assert.Contains("private WaveOutEvent? ambientOutput",audio);Assert.Contains("loadedAmbientName,desired",audio);Assert.Contains("ExitAsync",audio);Assert.Contains("SetPausedForGameAsync",audio);Assert.Contains("El sonido personalizado no está disponible; se usa el predeterminado",audio);Assert.Contains("Dictionary<ConsoleUiSound,ConsoleSoundPool>",audio);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
