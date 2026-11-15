using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryLifecycleCleanupV056Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void UserInterfacesExposeOnlyUnifiedLifecycleActions()
    {
        var codigo=FindCodigo();var desktop=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));var console=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellView.xaml"));var viewModel=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainViewModel.cs"));var combined=desktop+console+viewModel;
        Assert.Contains("Ver detalles",desktop);Assert.Contains("Editar",desktop);Assert.Contains("Localizar instalación",desktop);Assert.Contains("Configurar protección de partidas",desktop);Assert.Contains("Quitar de la biblioteca",combined);foreach(var removed in new[]{"Quitar instalación de este equipo","Volver a enlazar","ArchiveAction","ToggleArchiveCommand","RemoveInstallationCommand"})Assert.DoesNotContain(removed,combined);
        Assert.Contains("¿Quitar este juego de la biblioteca?",viewModel);Assert.Contains("no se borrarán el juego instalado, tus partidas locales ni las copias guardadas en Google Drive",viewModel);
    }

    [Fact]
    public async Task LegacyArchivedMigratesToPendingRemovalAndStaysOutOfLibrary()
    {
        var context=await CreateAsync("legacy");var game=new Game{Name="Legacy",IsArchived=true,ArchivedUtc=DateTimeOffset.UtcNow.AddDays(-2)};await context.Games.UpsertAsync(game);
        var migrated=Assert.IsType<Game>(await context.Games.GetAsync(game.Id));Assert.True(migrated.IsRemovedFromLibrary);Assert.True(migrated.LibraryStateSyncPending);Assert.Empty(await context.Games.QueryAsync(new GameQuery()));context.Store.Catalog=new RemoteLibraryCatalog{UpdatedUtc=DateTimeOffset.UtcNow,Games=[new(){GameId=game.Id,Name="Legacy"}]};
        await context.Remote.SynchronizeAsync();var remote=Assert.Single(context.Store.Catalog!.Games);Assert.True(remote.IsRemovedFromLibrary);Assert.False((await context.Games.GetAsync(game.Id))!.LibraryStateSyncPending);
    }

    [Fact]
    public async Task RemovalPublishesTombstoneWithoutDeletingPackagesAndOfflineRemainsPending()
    {
        var context=await CreateAsync("remove");var game=new Game{Name="Con partidas"};await context.Library.SaveAsync(game,null);var package=Path.Combine(root,"remove-drive","Juegos","Con partidas","Datos","history.gshpack");Directory.CreateDirectory(Path.GetDirectoryName(package)!);await File.WriteAllTextAsync(package,"preserved");
        await context.Library.RemoveFromLibraryAsync(game.Id);context.Store.Discovery=new RemoteLibraryDiscovery(new RemoteLibraryCatalog{Games=[new(){GameId=game.Id,Name=game.Name}]},[new("remote",game.Name,RemoteDataClassification.ValidGame,"Juego recuperable.",game.Id)],Guid.NewGuid());await context.Remote.SynchronizeAsync();Assert.True(File.Exists(package));Assert.True(Assert.Single(context.Store.Catalog!.Games).IsRemovedFromLibrary);Assert.False((await context.Games.GetAsync(game.Id))!.LibraryStateSyncPending);
        var offline=await CreateAsync("offline",failPublish:true);var local=new Game{Name="Offline"};await offline.Library.SaveAsync(local,null);await offline.Library.RemoveFromLibraryAsync(local.Id);await Assert.ThrowsAsync<IOException>(()=>offline.Remote.SynchronizeAsync());Assert.True((await offline.Games.GetAsync(local.Id))!.LibraryStateSyncPending);
    }

    [Fact]
    public async Task TombstonesAreNotRecoveredOrCountedWhileNormalGamesStillRecover()
    {
        var context=await CreateAsync("recovery");var removedId=Guid.NewGuid();var activeId=Guid.NewGuid();context.Store.Catalog=new RemoteLibraryCatalog{UpdatedUtc=DateTimeOffset.UtcNow,Games=[new(){GameId=removedId,Name="Retirado",IsRemovedFromLibrary=true,LibraryStateUpdatedUtc=DateTimeOffset.UtcNow},new(){GameId=activeId,Name="Activo"}]};
        var result=await context.Remote.SynchronizeAsync();Assert.Equal(1,result.Imported);Assert.Equal(0,result.Existing);var restored=await context.Games.GetAllAsync();Assert.Equal(2,restored.Count);Assert.Contains(restored,value=>value.Id==activeId&&!value.IsRemovedFromLibrary);Assert.Contains(restored,value=>value.Id==removedId&&value.IsRemovedFromLibrary);
    }

    [Fact]
    public async Task ConfirmedDriveDeletionHidesAnExistingGameWithoutTouchingItsLocalFiles()
    {
        var receiver=await CreateAsync("remote-delete-receiver");
        var game=new Game{Name="Partida local",LibraryStateSyncPending=true};
        var unrelated=new Game{Name="Solo en este equipo"};
        await receiver.Games.UpsertAsync(game);
        await receiver.Games.UpsertAsync(unrelated);
        var localFile=Path.Combine(receiver.Paths.Root,"preserved.gshpack");
        await File.WriteAllBytesAsync(localFile,[1,2,3,4]);
        var when=DateTimeOffset.UtcNow;
        receiver.Store.Catalog=new RemoteLibraryCatalog
        {
            DeletedGames=new(){[game.Id]=when},
            Games=[new(){GameId=game.Id,Name=game.Name,LibraryStateUpdatedUtc=when.AddHours(2)}]
        };

        Assert.Equal(game.Id,Assert.Single(await receiver.Remote.ApplyRemoteDeletionsAsync()));
        Assert.Empty(await receiver.Remote.ApplyRemoteDeletionsAsync());
        var saved=Assert.IsType<Game>(await receiver.Games.GetAsync(game.Id));
        Assert.True(saved.IsRemovedFromLibrary);
        Assert.Equal(when,saved.RemoteContentDeletedUtc);
        Assert.False(saved.LibraryStateSyncPending);
        await receiver.Games.UpsertAsync(game);
        Assert.True((await receiver.Games.GetAsync(game.Id))!.IsRemovedFromLibrary);
        Assert.Equal(new byte[]{1,2,3,4},await File.ReadAllBytesAsync(localFile));
        await receiver.Remote.SynchronizeAsync();
        Assert.Equal(unrelated.Id,Assert.Single(receiver.Store.Catalog!.Games).GameId);
        Assert.Equal(when,receiver.Store.Catalog.DeletedGames![game.Id]);
    }

    [Fact]
    public async Task ExistingConfirmedDeletionPublishesItsMissingMarker()
    {
        var origin=await CreateAsync("remote-delete-origin");
        var game=new Game{Name="Borrado antes de actualizar",IsRemovedFromLibrary=true,RemoteContentDeletedUtc=DateTimeOffset.UtcNow};
        var unrelated=new Game{Name="Otro juego"};
        await origin.Games.UpsertAsync(game);
        origin.Store.Catalog=new RemoteLibraryCatalog{Games=[new(){GameId=unrelated.Id,Name=unrelated.Name}]};

        await origin.Remote.SynchronizeAsync();

        Assert.Equal(game.RemoteContentDeletedUtc,origin.Store.Catalog!.DeletedGames![game.Id]);
        Assert.Equal(unrelated.Id,Assert.Single(origin.Store.Catalog.Games).GameId);
    }

    [Fact]
    public async Task ReaddingByAppIdReusesGameIdHistoryAndDoesNotDuplicate()
    {
        var context=await CreateAsync("readd");var id=Guid.NewGuid();var removed=new Game{Id=id,Name="Juego anterior",MetadataProviderId="steam-public",MetadataExternalId="958400",TrackedPlayTime=TimeSpan.FromHours(8),Description="Ficha anterior",IsRemovedFromLibrary=true,LibraryStateUpdatedUtc=DateTimeOffset.UtcNow.AddDays(-1)};await context.Games.UpsertAsync(removed);
        var exe=Path.Combine(root,"readd","game.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);await File.WriteAllBytesAsync(exe,[0x4d,0x5a]);var incoming=new Game{Name="Project CARS 3",MetadataProviderId="steam-public",MetadataExternalId="958400"};var saved=await context.Library.SaveAsync(incoming,new GameInstallation{ExecutablePath=exe,IsInstalled=true});
        Assert.Equal(id,saved.Id);Assert.False(saved.IsRemovedFromLibrary);Assert.Equal(TimeSpan.FromHours(8),saved.TrackedPlayTime);Assert.Equal("Ficha anterior",saved.Description);Assert.Single(await context.Games.GetAllAsync());Assert.Equal(id,(await context.Installations.GetAsync(id,context.Paths.CurrentDeviceId))!.GameId);
    }

    [Fact]
    public async Task InstallationStateFollowsExecutableAndRelocationRestoresIt()
    {
        var context=await CreateAsync("installation");var game=new Game{Name="Local"};await context.Games.UpsertAsync(game);var first=Path.Combine(root,"installation","old.exe");Directory.CreateDirectory(Path.GetDirectoryName(first)!);await File.WriteAllBytesAsync(first,[1]);await context.Installations.UpsertAsync(new GameInstallation{GameId=game.Id,DeviceId=context.Paths.CurrentDeviceId,ExecutablePath=first,IsInstalled=true});Assert.True((await context.Installations.GetAsync(game.Id,context.Paths.CurrentDeviceId))!.IsInstalled);
        File.Delete(first);Assert.False((await context.Installations.GetAsync(game.Id,context.Paths.CurrentDeviceId))!.IsInstalled);var relocated=Path.Combine(root,"installation","new.exe");await File.WriteAllBytesAsync(relocated,[2]);await context.Installations.UpsertAsync(new GameInstallation{GameId=game.Id,DeviceId=context.Paths.CurrentDeviceId,ExecutablePath=relocated,IsInstalled=true});Assert.True((await context.Installations.GetAsync(game.Id,context.Paths.CurrentDeviceId))!.IsInstalled);
    }

    private async Task<Context> CreateAsync(string name,bool failPublish=false)
    {
        var paths=new AppPaths(false,Path.Combine(root,name,"local"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var store=new MemoryStore{FailPublish=failPublish};var audit=new AuditTrailService(paths,database);var library=new LibraryService(games,installations,new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),audit,database,paths);var remote=new RemoteLibraryService(store,games,installations,new CloudStateRepository(database),paths,audit);return new(paths,games,installations,library,remote,store);
    }
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private sealed record Context(AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,LibraryService Library,RemoteLibraryService Remote,MemoryStore Store);
    private sealed class MemoryStore:IRemoteLibraryCatalogStore
    {
        public RemoteLibraryCatalog? Catalog { get; set; }public bool FailPublish { get; set; }public RemoteLibraryDiscovery? Discovery { get; set; }
        public Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct=default)=>Task.FromResult(Catalog);
        public Task PublishAsync(RemoteLibraryCatalog catalog,CancellationToken ct=default){if(FailPublish)throw new IOException("offline");Catalog=catalog;return Task.CompletedTask;}
        public Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct=default)=>Task.FromResult(Discovery??new RemoteLibraryDiscovery(new RemoteLibraryCatalog(),[],Guid.NewGuid()));
    }
}
