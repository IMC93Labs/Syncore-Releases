using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RestoreGameFlowFixV058bTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v058b-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task OfflineRestorePersistsAcrossRestartWithSameGameIdAndCurrentLaunchPath()
    {
        var data=Path.Combine(root,"offline");var first=await Context.CreateAsync(data);var id=Guid.NewGuid();var old=new Game{Id=id,Name="ACE COMBAT 7",TrackedPlayTime=TimeSpan.FromHours(7),IsRemovedFromLibrary=true,LibraryStateUpdatedUtc=DateTimeOffset.UtcNow.AddMinutes(-2),LibraryStateSyncPending=true};await first.Games.UpsertAsync(old);var exe=CopyExecutable("ace7.exe");var incoming=new Game{Id=id,Name="ACE COMBAT 7",MetadataProviderId="steam-public",MetadataExternalId="502500"};var saved=await first.Library.SaveAsync(incoming,new GameInstallation{GameId=id,LaunchPath=exe,ExecutablePath=exe,ResolvedExecutablePath=exe,IsInstalled=true});Assert.Equal(id,saved.Id);Assert.False(saved.IsRemovedFromLibrary);Assert.True(saved.LibraryStateSyncPending);Assert.Equal(TimeSpan.FromHours(7),saved.TrackedPlayTime);Assert.Single(await first.Games.GetAllAsync());
        var restarted=await Context.CreateAsync(data);var after=Assert.Single(await restarted.Games.GetAllAsync(),value=>!value.IsRemovedFromLibrary);Assert.Equal(id,after.Id);var installation=await restarted.Installations.GetAsync(id,restarted.Paths.CurrentDeviceId);Assert.Equal(exe,installation!.LaunchPath);Assert.True(installation.IsInstalled);
    }

    [Fact]
    public async Task PendingReactivationReplacesRemoteTombstoneWhenConnectionReturns()
    {
        var context=await Context.CreateAsync(Path.Combine(root,"reconnect"));var id=Guid.NewGuid();var now=DateTimeOffset.UtcNow;var active=new Game{Id=id,Name="ACE COMBAT 7",IsRemovedFromLibrary=false,LibraryStateUpdatedUtc=now,LibraryStateSyncPending=true};await context.Games.UpsertAsync(active);context.Store.Catalog=new(){UpdatedUtc=now.AddMinutes(-5),Games=[new(){GameId=id,Name=active.Name,IsRemovedFromLibrary=true,LibraryStateUpdatedUtc=now.AddMinutes(-5)}]};await context.Remote.SynchronizeAsync();var local=Assert.Single(await context.Games.GetAllAsync());Assert.False(local.IsRemovedFromLibrary);Assert.False(local.LibraryStateSyncPending);var remote=Assert.Single(context.Store.Catalog!.Games);Assert.False(remote.IsRemovedFromLibrary);Assert.Equal(id,remote.GameId);
    }

    [Fact]
    public void RestoreFlowPersistsBeforeRemoteAccessAndNeverClosesApplication()
    {
        var vm=AppFile("MainViewModel.cs");var main=AppFile("MainWindow.xaml.cs");var save=vm.IndexOf("var saved=await library.SaveAsync",StringComparison.Ordinal);var remote=vm.IndexOf("remoteLibrary.RestoreGameProfileAsync(saved)",StringComparison.Ordinal);Assert.True(save>=0&&remote>save);Assert.Contains("catch{Status=\"Juego restaurado localmente · Sincronización pendiente.\";}",vm);Assert.Contains("RestoreGameAsync(wizard.Game,wizard.Installation)",main);Assert.Contains("ShowLibraryAndActivate();",main);Assert.Contains("SYNCORE puede continuar abierto",main);var flow=main[main.IndexOf("private async void AddManualFile_Click",StringComparison.Ordinal)..main.IndexOf("private async void AddManualInfo_Click",StringComparison.Ordinal)];Assert.DoesNotContain("Application.Current.Shutdown",flow);Assert.DoesNotContain("this.Close()",flow);
    }

    [Fact]
    public void ChoosingAnotherEditionLoopsBeforeAnyRestoreMutation()
    {
        var main=AppFile("MainWindow.xaml.cs");var choose=main.IndexOf("Elegir otra edición",StringComparison.Ordinal);var loop=main.IndexOf(")continue;restore=matched",choose,StringComparison.Ordinal);var mutate=main.IndexOf("wizard.Game.Id=restore.Id",choose,StringComparison.Ordinal);Assert.True(choose>=0&&loop>choose&&mutate>loop);
    }

    private string CopyExecutable(string name){var path=Path.Combine(root,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.Copy(Environment.ProcessPath!,path,true);return path;}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private sealed record Context(AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,LibraryService Library,RemoteLibraryService Remote,MemoryStore Store)
    {
        public static async Task<Context> CreateAsync(string data){var paths=new AppPaths(false,data);paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var audit=new AuditTrailService(paths,database);var library=new LibraryService(games,installations,new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),audit,database,paths);var store=new MemoryStore();var remote=new RemoteLibraryService(store,games,installations,new CloudStateRepository(database),paths,audit);return new(paths,games,installations,library,remote,store);}
    }
    private sealed class MemoryStore:IRemoteLibraryCatalogStore
    {
        public RemoteLibraryCatalog? Catalog{get;set;}public Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct=default)=>Task.FromResult(Catalog);public Task PublishAsync(RemoteLibraryCatalog catalog,CancellationToken ct=default){Catalog=catalog;return Task.CompletedTask;}public Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct=default)=>Task.FromResult(new RemoteLibraryDiscovery(Catalog??new(),[],Guid.NewGuid()));
    }
}
