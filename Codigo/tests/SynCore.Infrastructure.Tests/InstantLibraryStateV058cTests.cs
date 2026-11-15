using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class InstantLibraryStateV058cTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v058c-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void NormalRemoveAndRestoreRefreshLocallyBeforeStartingRemoteWork()
    {
        var vm=AppFile("MainViewModel.cs");var remove=Slice(vm,"private async Task RemoveNormallyAsync","private async Task RemoveFromLibraryAsync");AssertOrder(remove,"await library.RemoveFromLibraryAsync(gameId)","await RefreshLocalLibraryStateAsync()","SynchronizeLibraryStateInBackgroundAsync");Assert.DoesNotContain("await remoteLibrary.SynchronizeAsync",remove);
        var restore=Slice(vm,"private async Task SaveGameCoreAsync","private async Task CompleteRestorationInBackgroundAsync");AssertOrder(restore,"var saved=await library.SaveAsync","await RefreshGameHealthAsync(saved.Id)","CompleteRestorationInBackgroundAsync");Assert.DoesNotContain("await remoteLibrary.RestoreGameProfileAsync",restore);Assert.Contains("Sincronización pendiente",vm);
    }

    [Fact]
    public async Task LocalTombstoneAndReactivationSurviveRestartAndReconnectPublishesLatestState()
    {
        var data=Path.Combine(root,"local");var drive=Path.Combine(root,"drive");var first=await Context.CreateAsync(data,drive);var id=Guid.NewGuid();var game=new Game{Id=id,Name="ACE COMBAT 7"};await first.Games.UpsertAsync(game);await first.Library.RemoveFromLibraryAsync(id);Assert.True((await first.Games.GetAsync(id))!.LibraryStateSyncPending);var restarted=await Context.CreateAsync(data,drive);Assert.True((await restarted.Games.GetAsync(id))!.IsRemovedFromLibrary);
        var restored=new Game{Id=id,Name=game.Name};await restarted.Library.SaveAsync(restored,null);var local=(await restarted.Games.GetAsync(id))!;Assert.False(local.IsRemovedFromLibrary);Assert.True(local.LibraryStateSyncPending);await restarted.Remote.SynchronizeAsync();var published=Assert.Single((await restarted.Store.ReadAsync())!.Games);Assert.False(published.IsRemovedFromLibrary);Assert.False((await restarted.Games.GetAsync(id))!.LibraryStateSyncPending);
    }

    [Fact]
    public void DestructiveRemoteDeletionStillRequiresExplicitConfirmationAndDefersSuccessState()
    {
        var vm=AppFile("MainViewModel.cs");var flow=Slice(vm,"internal async Task RemoveFromLibraryWithOptionsAsync","private async Task ExecuteRemoteDeleteInBackgroundAsync");AssertOrder(flow,"await googleDrive.TestConnectionAsync()","await library.RemoveFromLibraryAsync(item.Game.Id)","ExecuteRemoteDeleteInBackgroundAsync(item.Game.Id)");Assert.DoesNotContain("MarkRemoteContentDeletedAsync",flow);Assert.Contains("¿Eliminar también los datos de Google Drive?",flow);var background=Slice(vm,"private async Task ExecuteRemoteDeleteInBackgroundAsync","private async Task RetryRemoteDeleteAsync");AssertOrder(background,"remoteGameDeletion.DeleteAsync(gameId)","if(deletion.Success)","MarkRemoteContentDeletedAsync(gameId)");
    }

    private static void AssertOrder(string text,params string[] values){var previous=-1;foreach(var value in values){var index=text.IndexOf(value,StringComparison.Ordinal);Assert.True(index>previous,$"'{value}' debe aparecer en orden.");previous=index;}}
    private static string Slice(string text,string start,string end)=>text[text.IndexOf(start,StringComparison.Ordinal)..text.IndexOf(end,text.IndexOf(start,StringComparison.Ordinal)+start.Length,StringComparison.Ordinal)];
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private sealed record Context(AppPaths Paths,GameRepository Games,LibraryService Library,RemoteLibraryService Remote,FileRemoteLibraryCatalogStore Store)
    {
        public static async Task<Context> CreateAsync(string data,string drive){var paths=new AppPaths(false,data);paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var audit=new AuditTrailService(paths,database);var library=new LibraryService(games,installations,new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),audit,database,paths);var store=new FileRemoteLibraryCatalogStore(drive);return new(paths,games,library,new RemoteLibraryService(store,games,installations,new CloudStateRepository(database),paths,audit),store);}
    }
}
