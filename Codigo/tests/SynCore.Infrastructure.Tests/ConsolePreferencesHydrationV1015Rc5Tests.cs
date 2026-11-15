using System.Text.Json;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePreferencesHydrationV1015Rc5Tests
{
    [Fact]
    public async Task FirstEntryUsesAllPersistedAppearanceValuesBeforeAnySettingsViewOpens()
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,JsonSerializer.Serialize(new ConsolePreferences{CarouselPosition="Abajo",CarouselVerticalOffset=47,CarouselCoverSize=113,CarouselSpacing=29,ShowGameTitle=true,ConsoleTheme="Verde",CustomBackgroundImagePath=Path.Combine(Path.GetTempPath(),"fondo.png"),CustomAmbientAudioPath=Path.Combine(Path.GetTempPath(),"audio.wav")}));var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));

        await shell.InitializeAsync();var initialized=shell.Preferences;

        Assert.Equal("Abajo",initialized.CarouselPosition);Assert.Equal(47,initialized.CarouselVerticalOffset);Assert.Equal(113,initialized.CarouselCoverSize);Assert.Equal(20,initialized.CarouselSpacing);Assert.True(initialized.ShowGameTitle);Assert.Equal("Verde",initialized.ConsoleTheme);Assert.Equal(1,settings.PreferenceReads);
        await shell.EnterAsync();Assert.Same(initialized,shell.Preferences);Assert.Equal("Abajo",shell.Preferences.CarouselPosition);Assert.Equal(1,settings.PreferenceReads);
        await shell.EnterAsync();Assert.Same(initialized,shell.Preferences);Assert.Equal("Abajo",shell.Preferences.CarouselPosition);Assert.Equal(1,settings.PreferenceReads);
    }

    [Theory]
    [InlineData("Arriba")]
    [InlineData("Centro")]
    [InlineData("Abajo")]
    public async Task EveryCarouselPositionSurvivesACompletelyNewServiceInstance(string position)
    {
        var settings=new MemorySettings();var first=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await first.InitializeAsync();first.Preferences.CarouselPosition=position;first.Preferences.CarouselVerticalOffset=-31;first.Preferences.CarouselCoverSize=87;first.Preferences.CarouselSpacing=12;await first.SavePreferencesAsync();

        var restarted=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restarted.InitializeAsync();

        Assert.Equal(position,restarted.Preferences.CarouselPosition);Assert.Equal(-31,restarted.Preferences.CarouselVerticalOffset);Assert.Equal(87,restarted.Preferences.CarouselCoverSize);Assert.Equal(12,restarted.Preferences.CarouselSpacing);
    }

    [Fact]
    public void StartupAndEntryAwaitHydrationBeforeCreatingConsoleShellWindow()
    {
        var codigo=FindCodigo();var app=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","App.xaml.cs"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.True(app.IndexOf("GetRequiredService<IConsoleShellService>().InitializeAsync()",StringComparison.Ordinal)<app.IndexOf("windowCoordinator.ShowOrActivateAsync()",StringComparison.Ordinal));Assert.True(main.IndexOf("await consoleShell.InitializeAsync()",StringComparison.Ordinal)<main.IndexOf("new ConsoleShellWindow",StringComparison.Ordinal));Assert.DoesNotContain("GetRequiredService<IConsolePreferencesService>().LoadAsync()).StartInConsole",app,StringComparison.Ordinal);
    }

    [Fact] public async Task NewProfilesAndMissingFieldsDefaultToBottomGalleryAndSoftPan()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var fresh=await service.LoadAsync();Assert.Equal("Abajo",fresh.CarouselPosition);Assert.Equal("Pan suave",fresh.BackgroundMotion);
        await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":14}");var partial=await service.LoadAsync();Assert.Equal("Abajo",partial.CarouselPosition);Assert.Equal("Pan suave",partial.BackgroundMotion);
    }
    [Fact] public async Task ExplicitGalleryPositionAndDisabledMotionRemainUnchanged()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);await service.SaveAsync(new(){CarouselPosition="Arriba",BackgroundMotion="Estático",ReduceAnimations=true});
        var restored=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal("Arriba",restored.CarouselPosition);Assert.Equal("Estático",restored.BackgroundMotion);Assert.True(restored.ReduceAnimations);
    }

    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public int PreferenceReads{get;private set;}
        public Task<string?> GetAsync(string key,CancellationToken ct=default){if(key==ConsolePreferencesService.Key)PreferenceReads++;return Task.FromResult(values.GetValueOrDefault(key));}
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
