using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleUxV044Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact] public void ConsoleCarouselHoldsLibraryGamesAndASingleAddCard()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");
        Assert.Contains("foreach(var game in values)carousel.Add(new(game,false,false,Preferences.HiddenGameIds.Contains(game.Game.Id)))",viewModel);
        Assert.Contains("if(Preferences.LibrarySort!=\"Favoritos\")carousel.Add(new(null,true,false));",viewModel);
        Assert.DoesNotContain("Espacio disponible",AppFile("ConsoleShellView.xaml"));
    }

    [Fact] public void FocusMovesBetweenCarouselActionsAndTopBar()
    {
        var view=AppFile("ConsoleShellView.xaml.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");
        foreach(var value in new[]{"ApplyFocus","CloudButton","PlayAction","MoreAction","FocusGameAction"})Assert.Contains(value,view);
        Assert.Contains("viewModel.NavigateFocus(action)",window);Assert.Contains("viewModel.ActivateFocused()",window);
    }

    

    

    [Fact] public async Task AudioAndDisplayPreferencesPersistAndNormalize()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();
        value.MusicTrack="Horizonte";value.UseGameLogo=false;await service.SaveAsync(value);
        var loaded=await service.LoadAsync();Assert.Equal(14,loaded.SchemaVersion);Assert.Equal("Nova",loaded.MusicTrack);Assert.False(loaded.UseGameLogo);
    }

    [Fact] public void OriginalAmbientTrackAndUiSoundsArePackaged()
    {
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");
        foreach(var file in new[]{"ambient-loop.wav","navigation.wav","accept.wav","back.wav","error.wav","notification.wav"})Assert.True(new FileInfo(Path.Combine(audio,file)).Length>100,file);
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));Assert.Contains("uiPools",service);Assert.Contains("ConsoleUiSoundGate",service);
    }

    [Fact] public void SimulatedControllerCoversConnectionDisconnectionAndEveryRequiredButton()
    {
        var provider=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};var states=new List<bool>();var actions=new List<ConsoleAction>();
        provider.ConnectionChanged+=(_,value)=>states.Add(value);provider.ActionPressed+=(_,value)=>actions.Add(value);
        provider.SetConnected(true);foreach(var action in new[]{ConsoleAction.Left,ConsoleAction.Right,ConsoleAction.Up,ConsoleAction.Down,ConsoleAction.Accept,ConsoleAction.Back,ConsoleAction.Copies,ConsoleAction.Search,ConsoleAction.Menu,ConsoleAction.PreviousPage,ConsoleAction.NextPage})provider.Press(action);
        provider.SetConnected(false);provider.Press(ConsoleAction.Accept);
        Assert.Equal([true,false],states);Assert.Equal(11,actions.Count);
    }

    [Fact] public void RealDriveValidationCredentialsRemainIsolated()
    {
        var environment=new Dictionary<string,string?>{{"GAMESYNCHUB_TEST_MODE","1"},{"GAMESYNCHUB_DATA_ROOT",@"C:\GameSyncHub_Test\v044-drive"},{"GSH_GOOGLE_CREDENTIALS_DIR",@"C:\GameSyncHub_Test\v044-drive\Credentials"}};
        var paths=new AppPaths(false,environmentReader:key=>environment.GetValueOrDefault(key));Assert.Equal(@"C:\GameSyncHub_Test\v044-drive\Credentials",paths.GoogleCredentialsDirectory);
        environment["GSH_GOOGLE_CREDENTIALS_DIR"]=@"C:\Users\public\Credentials";Assert.Throws<InvalidOperationException>(()=>new AppPaths(false,environmentReader:key=>environment.GetValueOrDefault(key)));
    }

    private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
