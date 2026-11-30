using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleInstalledLibraryAndSaveFolderTests
{
    [Theory][InlineData("Nombre A–Z")][InlineData("Nombre Z–A")][InlineData("Jugados recientemente")][InlineData("Favoritos")]
    public void NormalViewsOnlyIncludeInstalledGames(string order)
    {
        var local=Item("Local",true);var remote=Item("Remoto",false);var result=ConsoleShellViewModel.SortLibrary([local,remote],order).ToArray();
        Assert.Equal(new[]{local},result);Assert.True(remote.Game.IsFavorite);
    }
    [Fact] public void AllGamesIncludesUninstalledAndKeepsTheirRealInstallationState()
    {
        var local=Item("Zulu",true);var remote=Item("Alpha",false);
        Assert.Equal(new[]{remote,local},ConsoleShellViewModel.SortLibrary([local,remote],"Todos los juegos"));
        Assert.False(remote.IsInstalled);Assert.False(remote.HasPlayableInstallation);
    }
    [Fact] public void AllGamesCanBeReachedEvenWhenThereAreNoInstalledGames()=>WpfTestHost.Run(async()=>
    {
        var settings=new Settings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();
        shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;shell.Preferences.ShowStartupAnimation=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();source.LibraryGames.Add(Item("Sin instalar",false));
        using var model=new ConsoleShellViewModel(source,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCoreLibraryFilterTests",Guid.NewGuid().ToString("N"))));
        await model.EnterAsync();model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.TopSettings);Assert.True(Assert.Single(model.CarouselItems).IsAdd);
        Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));
        Assert.Equal("Todos los juegos",shell.Preferences.LibrarySort);Assert.Equal("Sin instalar",Assert.Single(model.CarouselItems,item=>!item.IsAdd).Name);
        await shell.SavePreferencesAsync();var restarted=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restarted.InitializeAsync();Assert.Equal("Todos los juegos",restarted.Preferences.LibrarySort);
    });
    [Fact] public void TheCarouselEndsWithAnAddCardThatStartsAddingAGame()=>WpfTestHost.Run(async()=>
    {
        var settings=new Settings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();
        shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;shell.Preferences.ShowStartupAnimation=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();source.LibraryGames.Add(Item("Instalado",true));
        using var model=new ConsoleShellViewModel(source,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"console-add-card-"+Guid.NewGuid().ToString("N"))));var requests=0;model.AddGameRequested+=()=>requests++;var played=0;model.PlayRequested+=_=>played++;
        await model.EnterAsync();model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.GameCarousel);
        // A game is selected on entry, never the add card.
        Assert.Equal("Instalado",model.SelectedItem!.Name);Assert.True(model.CarouselItems.Last().IsAdd);Assert.Equal(2,model.CarouselItems.Count);Assert.Equal("Jugar",model.PlayActionText);
        model.SelectedItem=model.CarouselItems.Last();await Task.Delay(300);
        Assert.Equal("Añadir",model.PlayActionText);Assert.True(model.CanPlayDisplayed);Assert.False(model.IsDisplayedGameCard);
        model.SetFocus(FocusedConsoleElement.ActionPlay);model.NavigateFocus(ConsoleAction.Right);Assert.NotEqual(FocusedConsoleElement.ActionMore,model.FocusedConsoleElement);
        model.SetFocus(FocusedConsoleElement.ActionPlay);model.ActivateFocused();model.PlayCommand.Execute(null);
        Assert.Equal(2,requests);Assert.Equal(0,played);
        await model.RefreshLibraryAsync(false);Assert.True(model.SelectedItem!.IsAdd);
    });

    [Fact] public void CurrentSaveFolderBelongsToThisGameAndThisDevice()
    {
        var game=Guid.NewGuid();var pc=Guid.NewGuid();var other=Guid.NewGuid();
        var current=new SaveProfile{GameId=game,DeviceId=pc,NormalizedPath=@"C:\Ficticio\Partidas"};
        SaveProfile[] profiles=[new(){GameId=game,DeviceId=other,NormalizedPath=@"D:\OtroPC"},current];
        Assert.Equal(current.NormalizedPath,SaveFolderChangeWorkflow.CurrentPath(profiles,game,pc));
        Assert.Null(SaveFolderChangeWorkflow.CurrentPath(profiles,Guid.NewGuid(),pc));
    }
    [Fact] public void DesktopEditorShowsCurrentPathAndUsesTheConfiguredChangeAction()=>WpfTestHost.Run(async()=>
    {
        var original=@"C:\Ficticio\Partidas";var calls=0;
        var editor=new GameEditorWindow(new Game{Name="Ficticio"},new GameInstallation(),new Assets(),new Theme());
        try
        {
            editor.ConfigureSaveFolder(original,()=>{calls++;return Task.FromResult<string?>(original);});
            var path=(TextBox)editor.FindName("SaveFolderPathText");Assert.True(path.IsReadOnly);Assert.Equal(original,path.Text);
            ((Button)editor.FindName("ChangeSaveFolderButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();Assert.Equal(1,calls);Assert.Equal(original,path.Text);
        }
        finally{editor.Close();}
    });
    [Fact] public void ConsoleEditorExposesFullPathWithoutChangingItOnFocus()=>WpfTestHost.Run(()=>
    {
        var editor=new ConsoleGameEditorOverlay();var calls=0;
        editor.ConfigureSaveFolder(@"C:\Ficticio\Partidas",Path.GetTempPath(),path=>{calls++;return Task.FromResult<string?>(path);});
        Assert.Equal(Visibility.Visible,((Button)editor.FindName("SaveFolderButton")).Visibility);
        Assert.Equal(@"C:\Ficticio\Partidas",((TextBlock)editor.FindName("SaveFolderValue")).Text);
        Assert.Equal(0,calls);editor.ReleaseResources();return Task.CompletedTask;
    });
    [Theory]
    [InlineData("Ratchet & Clank: Rift Apart","%DOCUMENTS%\\Ratchet & Clank - Rift Apart")]
    [InlineData("Ratchet & Clank: Una dimensión aparte","%DOCUMENTS%\\Ratchet & Clank - Rift Apart")]
    [InlineData("Starfield","%DOCUMENTS%\\My Games\\Starfield")]
    [InlineData("Metal Gear V Phantom Pain","%DOCUMENTS%\\CPY_SAVES\\CPY\\287700")]
    [InlineData("Metal Gear Solid Delta Snake Eater","%LOCALAPPDATA%\\MGSDelta")]
    [InlineData("Project Cars 3","%LOCALAPPDATA%\\Slightly Mad Studios")]
    [InlineData("Howarts Legacy","%LOCALAPPDATA%\\Phoenix")]
    [InlineData("The Precinct","%LOCALLOW%\\Fallen Tree Games Ltd")]
    [InlineData("Aviassembly","%LOCALLOW%\\Aviassembly")]
    [InlineData("Ready Or Not","%LOCALAPPDATA%\\ReadyOrNot")]
    public void KnownFoldersArePortableAndRecognizeRequestedNames(string name,string template)
    {
        var results=new LocalSavePathKnowledgeBase(_=>true).FindExisting(new Game{Name=name});
        Assert.Contains(results,result=>result.PortableTemplate==template);Assert.All(results,result=>Assert.True(PortableSavePath.IsSafe(result.PortableTemplate)));
    }
    private static LibraryGameItem Item(string name,bool installed)=>new(new Game{Name=name,IsFavorite=true},new GameInstallation{IsInstalled=installed,ExecutablePath=installed?@"C:\Ficticio\Juego.exe":null});
    private sealed class Assets:ILibraryAssetService{public Task<string> CopyAsync(Guid id,string path,string kind,CancellationToken ct=default)=>Task.FromResult(path);}
    private sealed class Theme:IWindowThemeService{public void Attach(Window window){}}
    private sealed class Settings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
        public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
