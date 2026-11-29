using System.Windows;
using System.Windows.Controls;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RememberedGameSetupTests
{
    private static Game Known(string name,string? external=null,bool removed=false)=>new(){Name=name,MetadataProviderId=external is null?null:"steam",MetadataExternalId=external,IsRemovedFromLibrary=removed};
    private static Func<Guid,Task<RemoteGameCatalogEntry?>> Catalog(params (Game Game,RemoteGameCatalogEntry Entry)[] values)=>
        id=>Task.FromResult(values.Where(value=>value.Game.Id==id).Select(value=>value.Entry).FirstOrDefault());
    private static RemoteGameCatalogEntry Saved(string portable,string? executable=null,int day=1)=>new()
        {LastKnownSavePathPortable=portable,LastKnownExecutablePathHint=executable,LastKnownSavePathConfirmedUtc=new DateTimeOffset(2026,1,day,0,0,0,TimeSpan.Zero)};
    private static Task<RememberedGameSetup?> Find(Game[] games,Func<Guid,Task<RemoteGameCatalogEntry?>> catalog,string name,string? external=null,Func<string,bool>? exists=null)=>
        RememberedGameSetupFinder.FindAsync(games,catalog,name,external is null?null:"steam",external,portable=>portable.Replace("%LOCALAPPDATA%",@"C:\Users\Otro\AppData\Local"),exists??(_=>false));

    private sealed class NoTheme:SynCore.App.Services.IWindowThemeService{public void Attach(Window window){}}

    [Fact] public async Task RemovedGameIsRememberedAndItsSavePathIsAdaptedToThisUser()
    {
        var game=Known("Juego Ficticio","100",removed:true);
        var found=await Find([game],Catalog((game,Saved(@"%LOCALAPPDATA%\Ficticio\Saves"))),"Otro título","100");
        Assert.NotNull(found);Assert.Equal(@"C:\Users\Otro\AppData\Local\Ficticio\Saves",found.SavePath);Assert.Null(found.ExecutablePath);
    }
    [Fact] public async Task NameIsTheFallbackButADifferentStoreEditionIsNeverOffered()
    {
        var byName=Known("Juego Ficticio");var otherEdition=Known("Juego Ficticio","200");
        var catalog=Catalog((byName,Saved(@"%LOCALAPPDATA%\PorNombre")),(otherEdition,Saved(@"%LOCALAPPDATA%\OtraEdicion",day:9)));
        Assert.EndsWith("PorNombre",(await Find([byName,otherEdition],catalog,"juego ficticio","100"))!.SavePath);
        Assert.Null(await Find([otherEdition],catalog,"Juego Ficticio","100"));
        Assert.Null(await Find([byName],catalog,"Un juego distinto"));
    }
    [Fact] public async Task ExecutableIsOfferedOnlyWhenThatFileExistsHere()
    {
        var game=Known("Juego Ficticio","100");var catalog=Catalog((game,new RemoteGameCatalogEntry{LastKnownExecutablePathHint=@"D:\Juegos\ficticio.exe"}));
        Assert.Null(await Find([game],catalog,"Juego Ficticio","100"));
        Assert.Equal(@"D:\Juegos\ficticio.exe",(await Find([game],catalog,"Juego Ficticio","100",_=>true))!.ExecutablePath);
    }
    [Fact] public async Task UnsafeStoredTextIsIgnoredAndTheLatestConfirmationWins()
    {
        var old=Known("Juego Ficticio","100");var recent=Known("Juego Ficticio","100");
        var catalog=Catalog((old,Saved(@"%LOCALAPPDATA%\Antigua",day:1)),(recent,Saved(@"%LOCALAPPDATA%\Reciente",day:5)));
        Assert.EndsWith("Reciente",(await Find([old,recent],catalog,"Juego Ficticio","100"))!.SavePath);
        var bad=Known("Roto","300");
        Assert.Null(await Find([bad],Catalog((bad,new RemoteGameCatalogEntry{LastKnownSavePathPortable=@"..\fuera",LastKnownSavePathHint=@"relativa\sin-raiz"})),"Roto","300"));
    }
    [Fact] public void WizardOnlySuggestsAndFillsTheFolderWhenAsked()=>WpfTestHost.Run(()=>
    {
        var game=new Game{Name="Juego Ficticio"};var executable=Path.Combine(Path.GetTempPath(),"syncore-remembered-"+Guid.NewGuid().ToString("N")+".exe");File.WriteAllText(executable,"");
        var window=new AddGameWizardWindow(game,new GameInstallation{GameId=game.Id,LaunchPath=@"C:\Accesos ficticios\Juego.lnk"},new NoTheme());
        try
        {
            ((TextBox)window.FindName("NameBox")).Text=game.Name;var calls=0;
            window.RememberedSetupLookup=(name,_,_)=>{calls++;return Task.FromResult<RememberedGameSetup?>(new(name,@"C:\Partidas ficticias\Juego",null,executable));};
            window.RefreshRememberedSetupAsync().GetAwaiter().GetResult();window.RefreshRememberedSetupAsync().GetAwaiter().GetResult();
            Assert.Equal(1,calls);var save=(TextBox)window.FindName("SavePathBox");
            Assert.Equal(Visibility.Visible,((Border)window.FindName("RememberedSetupPanel")).Visibility);Assert.Equal("",save.Text);Assert.Null(window.Installation.ExecutablePath);
            Assert.Contains("todavía no existe",((TextBlock)window.FindName("RememberedSaveStatus")).Text);
            ((Button)window.FindName("UseRememberedSaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(@"C:\Partidas ficticias\Juego",save.Text);
            ((Button)window.FindName("UseRememberedExecutableButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(executable,window.Installation.ExecutablePath);Assert.Equal(executable,window.Installation.ResolvedExecutablePath);
        }
        finally{window.Close();File.Delete(executable);}
    });
}
