using System.Collections.ObjectModel;
using System.Text.Json;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class KnownSavePathsLocalFirstV1013Rc3Tests
{
    [Fact]
    public async Task LocalCommitReturnsAndIsVisibleWhileDrivePublishIsStillBlocked()
    {
        await using var context=await Context.CreateAsync(blockPublish:true);
        var update=context.Service.UpdateKnownSavePathsAsync(context.GameId,[new(){PortablePath=@"%APPDATA%\Studio\Game"}]);
        await update.WaitAsync(TimeSpan.FromSeconds(2));await context.Store.PublishStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(context.Store.Published.Task.IsCompleted);var visible=await context.Service.GetRemoteGameAsync(context.GameId);Assert.Equal(@"%APPDATA%\Studio\Game",Assert.Single(visible!.KnownSavePaths).PortablePath);
        context.Store.AllowPublish.TrySetResult();await context.Store.Published.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task OfflineDriveKeepsLocalEditAndLaterSynchronizationPublishesIt()
    {
        await using var context=await Context.CreateAsync();context.Store.Offline=true;
        await context.Service.UpdateKnownSavePathsAsync(context.GameId,[new(){PortablePath=@"%LOCALAPPDATA%\Studio\Edited"}]);
        await Task.Delay(50);var local=await context.Service.GetRemoteGameAsync(context.GameId);Assert.Equal(@"%LOCALAPPDATA%\Studio\Edited",Assert.Single(local!.KnownSavePaths).PortablePath);
        context.Store.Offline=false;await context.Service.SynchronizeAsync();Assert.Equal(@"%LOCALAPPDATA%\Studio\Edited",Assert.Single(context.Store.Catalog.Games.Single().KnownSavePaths).PortablePath);
    }

    [Fact]
    public async Task StaleRemoteCatalogCannotRestoreADeletedLocalPath()
    {
        await using var context=await Context.CreateAsync(initialPath:@"%APPDATA%\Old");context.Store.Offline=true;await context.Service.UpdateKnownSavePathsAsync(context.GameId,[]);await Task.Delay(50);
        Assert.Empty((await context.Service.GetRemoteGameAsync(context.GameId))!.KnownSavePaths);Assert.Single(context.Store.Catalog.Games.Single().KnownSavePaths);
        context.Store.Offline=false;await context.Service.SynchronizeAsync();Assert.Empty(context.Store.Catalog.Games.Single().KnownSavePaths);Assert.Empty((await context.Service.GetRemoteGameAsync(context.GameId))!.KnownSavePaths);
    }

    [Fact]
    public void CreateEditAndDeleteMutateOnlyTheBoundPathCollection()
    {
        var retained=new KnownSavePathLibraryPath(@"%LOCALAPPDATA%\Keep",@"C:\Keep");var paths=new ObservableCollection<KnownSavePathLibraryPath>{new(@"%APPDATA%\Old",@"C:\Old"),retained};
        KnownSavePathsWindow.UpdatePathsInPlace(paths,[@"%LOCALAPPDATA%\Keep",@"%DOCUMENTS%\New"]);Assert.Equal(2,paths.Count);Assert.Same(retained,paths[1].PortablePath==retained.PortablePath?paths[1]:paths[0]);Assert.Contains(paths,value=>value.PortablePath==@"%DOCUMENTS%\New");
        KnownSavePathsWindow.UpdatePathsInPlace(paths,[@"%DOCUMENTS%\Edited"]);Assert.Equal(@"%DOCUMENTS%\Edited",Assert.Single(paths).PortablePath);KnownSavePathsWindow.UpdatePathsInPlace(paths,[]);Assert.Empty(paths);
    }

    [Fact]
    public async Task LocalPersistenceFailureLeavesRemoteStateUntouched()
    {
        await using var context=await Context.CreateAsync(initialPath:@"%APPDATA%\Original");Directory.Delete(context.Paths.RemoteLibraryDirectory,true);await File.WriteAllTextAsync(context.Paths.RemoteLibraryDirectory,"not-a-directory");
        await Assert.ThrowsAnyAsync<IOException>(()=>context.Service.UpdateKnownSavePathsAsync(context.GameId,[new(){PortablePath=@"%APPDATA%\Replacement"}]));Assert.Equal(@"%APPDATA%\Original",Assert.Single(context.Store.Catalog.Games.Single().KnownSavePaths).PortablePath);
    }

    [Fact]
    public void ViewModelDoesNotRefreshTheWholeAboutPageAfterTheLocalCommit()
    {
        var source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","MainViewModel.cs"));var start=source.IndexOf("public async Task UpdateKnownSavePathsAsync",StringComparison.Ordinal);var end=source.IndexOf("public async Task<GoogleDriveAccountStatus> TestGoogleDriveAsync",start,StringComparison.Ordinal);var method=source[start..end];Assert.Contains("ApplyKnownSavePathKnowledgeDelta",method);Assert.DoesNotContain("RefreshAsync()",method);
    }

    private sealed class ControlledStore(RemoteLibraryCatalog catalog,bool blockPublish):IRemoteLibraryCatalogStore
    {
        private static readonly JsonSerializerOptions Json=new();
        public RemoteLibraryCatalog Catalog{get;private set;}=Clone(catalog);
        public bool Offline{get;set;}
        public TaskCompletionSource PublishStarted{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowPublish{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Published{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct=default){if(Offline)throw new IOException("Drive offline");return Task.FromResult<RemoteLibraryCatalog?>(Clone(Catalog));}
        public async Task PublishAsync(RemoteLibraryCatalog value,CancellationToken ct=default){if(Offline)throw new IOException("Drive offline");PublishStarted.TrySetResult();if(blockPublish)await AllowPublish.Task.WaitAsync(ct);Catalog=Clone(value);Published.TrySetResult();}
        public Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct=default)=>Task.FromResult(new RemoteLibraryDiscovery(new(),[],Guid.NewGuid()));
        private static RemoteLibraryCatalog Clone(RemoteLibraryCatalog value)=>JsonSerializer.Deserialize<RemoteLibraryCatalog>(JsonSerializer.SerializeToUtf8Bytes(value,Json),Json)!;
    }

    private sealed class Context: IAsyncDisposable
    {
        private readonly string root;
        private Context(string root,AppPaths paths,Guid gameId,ControlledStore store,RemoteLibraryService service){this.root=root;Paths=paths;GameId=gameId;Store=store;Service=service;}
        public AppPaths Paths{get;}public Guid GameId{get;}public ControlledStore Store{get;}public RemoteLibraryService Service{get;}
        public static async Task<Context> CreateAsync(bool blockPublish=false,string? initialPath=null)
        {
            var root=Path.Combine(Path.GetTempPath(),"gsh-known-local-first-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,Path.Combine(root,"local"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var game=new Game{Name="Synthetic"};await games.UpsertAsync(game);var catalog=new RemoteLibraryCatalog{Games=[new(){GameId=game.Id,Name=game.Name,KnownSavePaths=initialPath is null?[]:[new(){PortablePath=initialPath}]}]};var store=new ControlledStore(catalog,blockPublish);var service=new RemoteLibraryService(store,games,new GameInstallationRepository(database),new CloudStateRepository(database),paths,lifecycle:new RemoteLifecycleCoordinator());return new(root,paths,game.Id,store,service);
        }
        public ValueTask DisposeAsync(){try{if(Directory.Exists(root))Directory.Delete(root,true);else if(File.Exists(root))File.Delete(root);}catch{}return ValueTask.CompletedTask;}
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
