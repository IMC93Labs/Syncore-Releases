using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV046Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact] public void EverySecondaryViewHasAnExplicitInitialSurface()
    {
        var navigation=new ConsoleFullNavigation();
        var expected=new Dictionary<ConsoleView,ConsoleNavigationSurface>
        {
            [ConsoleView.Details]=ConsoleNavigationSurface.DetailsActions,[ConsoleView.Copies]=ConsoleNavigationSurface.CopiesFilters,
            [ConsoleView.Search]=ConsoleNavigationSurface.SearchKeyboard,[ConsoleView.Settings]=ConsoleNavigationSurface.SettingsTabs,
            [ConsoleView.QuickMenu]=ConsoleNavigationSurface.QuickMenu,[ConsoleView.Activity]=ConsoleNavigationSurface.ActivityList
        };
        foreach(var pair in expected){navigation.Reset(pair.Key,2);Assert.Equal(pair.Value,navigation.Surface);}
    }

    [Fact] public void DetailsCopiesAndCloudNavigationStayBounded()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Details);
        Assert.True(navigation.Move(ConsoleAction.Right,3));Assert.Equal(1,navigation.Index);
        navigation.Reset(ConsoleView.Copies);navigation.Move(ConsoleAction.Down,2,2);navigation.Move(ConsoleAction.Down,2,2);navigation.Move(ConsoleAction.Down,2,2);
        Assert.Equal(ConsoleNavigationSurface.CopiesBack,navigation.Surface);navigation.Move(ConsoleAction.Up,2,2);
        Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);Assert.Equal(1,navigation.Index);
        navigation.OpenCloud();for(var i=0;i<9;i++)navigation.Move(ConsoleAction.Down,5);
        Assert.Equal(4,navigation.Index);
    }

    [Fact] public void SettingsTabsOptionsAndContextActionsAreReachable()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Settings,1);
        navigation.Move(ConsoleAction.Down,10,6,tertiaryCount:4);Assert.Equal(2,navigation.Index);
        navigation.Move(ConsoleAction.Right,10,6,tertiaryCount:4);Assert.Equal(ConsoleNavigationSurface.SettingsOptions,navigation.Surface);
        for(var i=0;i<6;i++)navigation.Move(ConsoleAction.Down,10,6,tertiaryCount:4);navigation.Move(ConsoleAction.Right,10,6,tertiaryCount:4);
        Assert.Equal(ConsoleNavigationSurface.SettingsActions,navigation.Surface);
        navigation.Move(ConsoleAction.Left,10,6,tertiaryCount:4);Assert.Equal(ConsoleNavigationSurface.SettingsOptions,navigation.Surface);
    }

    [Fact] public void SearchMovesBetweenVirtualKeyboardAndResults()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Search);
        for(var i=0;i<30;i++)navigation.Move(ConsoleAction.Right,28,3);
        Assert.Equal(ConsoleNavigationSurface.SearchResults,navigation.Surface);
        navigation.Move(ConsoleAction.Down,28,3);Assert.Equal(1,navigation.Index);
        navigation.Move(ConsoleAction.Left,28,3);Assert.Equal(ConsoleNavigationSurface.SearchKeyboard,navigation.Surface);
    }

    [Fact] public void NavigationStateCanBeRestoredAfterQuickMenu()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Details);navigation.Move(ConsoleAction.Right,3);
        var surface=navigation.Surface;var index=navigation.Index;navigation.Reset(ConsoleView.QuickMenu);navigation.Restore(surface,index);
        Assert.Equal(ConsoleNavigationSurface.DetailsActions,navigation.Surface);Assert.Equal(1,navigation.Index);
    }

    [Fact] public async Task MissingAudioKeysMigrateWithoutOverwritingExplicitChoices()
    {
        var settings=new MemorySettings();settings.Put(ConsolePreferencesService.Key,"{\"SchemaVersion\":4,\"ShowClock\":false}");
        var migrated=await new ConsolePreferencesService(settings).LoadAsync();
        Assert.True(migrated.AmbientMusic);Assert.True(migrated.InterfaceSounds);Assert.Equal(25,migrated.MusicVolume);Assert.Equal(65,migrated.InterfaceVolume);
        settings.Put(ConsolePreferencesService.Key,JsonSerializer.Serialize(new ConsolePreferences{AmbientMusic=false,InterfaceSounds=false,MusicVolume=11,InterfaceVolume=12}));
        var explicitValue=await new ConsolePreferencesService(settings).LoadAsync();
        Assert.False(explicitValue.AmbientMusic);Assert.False(explicitValue.InterfaceSounds);Assert.Equal(11,explicitValue.MusicVolume);Assert.Equal(12,explicitValue.InterfaceVolume);
    }

    [Fact] public void PublishedAudioUsesPersistentPlayersVerifiedCacheAndDiagnostics()
    {
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        foreach(var token in new[]{"Dictionary<ConsoleUiSound,ConsoleSoundPool>","WaveOutEvent","MoveVoiceCount=5","ActionVoiceCount=2","SHA256.HashData","Path.GetFullPath","console-audio.log"})Assert.Contains(token,service);
        foreach(var name in new[]{"ambient-loop.wav","navigation.wav","accept.wav","back.wav","error.wav","notification.wav"})Assert.True(new FileInfo(Path.Combine(Codigo,"Assets","Console","Audio",name)).Length>100);
    }

    

    

    [Fact] public void MissingGameArtworkUsesEmbeddedConsoleCover()
    {
        var asset=Path.Combine(Codigo,"Assets","Branding","SynCore","syncore-app-icon-1024.png");Assert.True(new FileInfo(asset).Length>1000);
        var resolver=AppFile(Path.Combine("Services","LibraryImageResolver.cs"));var project=AppFile("SynCore.App.csproj");
        Assert.Contains("syncore-app-icon-1024.png",resolver);Assert.Contains(@"Assets\Branding\SynCore\*.*",project);
    }

    [Fact] public void DialogsSelectTheSafeActionAndAcceptUnifiedConsoleActions()
    {
        var dialog=AppFile("ThemedDialogWindow.xaml.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("confirmation&&!focusAccept?CancelButton:AcceptButton",dialog);Assert.Contains("HandleConsoleAction(ConsoleAction action)",dialog);
        Assert.Contains("OwnedWindows.OfType<ThemedDialogWindow>()",window);
    }

    [Theory][InlineData(false,null,false)][InlineData(true,93,false)][InlineData(true,18,true)]
    public void BatteryProviderPreservesUnavailableNormalAndChargingStates(bool available,int? percent,bool charging)
    {
        var provider=new SimulatedSystemPowerStatusProvider(new(available,percent,charging));var value=provider.Read();
        Assert.Equal(available,value.HasBattery);Assert.Equal(percent,value.Percent);Assert.Equal(charging,value.IsCharging);
    }

    private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public void Put(string key,string value)=>values[key]=value;
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
