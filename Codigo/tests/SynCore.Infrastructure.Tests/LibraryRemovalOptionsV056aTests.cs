using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryRemovalOptionsV056aTests:IDisposable
{
    private const string Folder="application/vnd.google-apps.folder";
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056a-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void RemovalUiRequiresUncheckedOptionAndIndependentDangerConfirmation()
    {
        var codigo=FindCodigo();var view=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ThemedDialogWindow.xaml"));var vm=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainViewModel.cs"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("IsChecked=\"False\"",view);Assert.Contains("Eliminar también todo el contenido de este juego en Google Drive",vm);Assert.Contains("¿Eliminar también los datos de Google Drive?",vm);Assert.Contains("Esta acción no se puede deshacer desde SYNCORE.",vm);Assert.Contains("Eliminar también de Drive",vm);Assert.Contains("acceptDanger:true",vm);
        Assert.True(vm.IndexOf("¿Eliminar también los datos",StringComparison.Ordinal)<vm.IndexOf("remoteGameDeletion.DeleteAsync",StringComparison.Ordinal));Assert.DoesNotContain("PendingRemoteDeletion",vm);Assert.Contains("No se puede eliminar de Google Drive mientras no haya conexión.",vm);
        Assert.Contains("Este juego ya estuvo en tu biblioteca y conserva datos anteriores.",main);Assert.Contains("Restaurar juego",main);
    }

    [Fact]
    public async Task ConfirmedDeletionRemovesOnlyValidatedGameFolder()
    {
        var gameId=Guid.NewGuid();var otherId=Guid.NewGuid();var api=CreateDrive(gameId,otherId);var service=CreateService(api);
        var result=await service.DeleteAsync(gameId);
        Assert.True(result.Success);Assert.Equal(["game"],api.DeleteCalls);Assert.DoesNotContain(api.Items,value=>value.Id is "game" or "data" or "package");Assert.Contains(api.Items,value=>value.Id=="root");Assert.Contains(api.Items,value=>value.Id=="games");Assert.Contains(api.Items,value=>value.Id=="other-game");Assert.Contains(api.Items,value=>value.Id=="probe");
    }

    [Fact]
    public async Task InvalidScopeOfflineAndCancellationNeverPartiallyDelete()
    {
        var gameId=Guid.NewGuid();var api=CreateDrive(gameId,Guid.NewGuid());api.Add(Item("foreign","Otro",Folder,["game"],new Dictionary<string,string>{{"gshGame",Guid.NewGuid().ToString("N")}}));var invalid=await CreateService(api).DeleteAsync(gameId);Assert.False(invalid.Success);Assert.Empty(api.DeleteCalls);Assert.Contains(api.Items,value=>value.Id=="package");
        var offline=CreateDrive(gameId,Guid.NewGuid());offline.Offline=true;var failed=await CreateService(offline).DeleteAsync(gameId);Assert.False(failed.Success);Assert.Empty(offline.DeleteCalls);
        var cancelled=CreateDrive(gameId,Guid.NewGuid());using var cts=new CancellationTokenSource();cts.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>CreateService(cancelled).DeleteAsync(gameId,cts.Token));Assert.Empty(cancelled.DeleteCalls);
    }

    [Fact]
    public async Task NormalRemovalRestoresSameIdButRemoteDeletionCreatesNewIdentity()
    {
        var context=await CreateLibraryAsync();var normal=new Game{Name="Conservado",MetadataProviderId="steam-public",MetadataExternalId="10"};await context.Library.SaveAsync(normal,null);await context.Library.RemoveFromLibraryAsync(normal.Id);Assert.Equal(normal.Id,(await context.Library.FindRestorableAsync(new Game{Name="Conservado",MetadataProviderId="steam-public",MetadataExternalId="10"}))!.Id);
        var restored=await context.Library.SaveAsync(new Game{Name="Conservado",MetadataProviderId="steam-public",MetadataExternalId="10"},null);Assert.Equal(normal.Id,restored.Id);
        await context.Library.RemoveFromLibraryAsync(restored.Id);await context.Library.MarkRemoteContentDeletedAsync(restored.Id);Assert.Null(await context.Library.FindRestorableAsync(new Game{Name="Conservado",MetadataProviderId="steam-public",MetadataExternalId="10"}));var added=await context.Library.SaveAsync(new Game{Name="Conservado",MetadataProviderId="steam-public",MetadataExternalId="10"},null);Assert.NotEqual(restored.Id,added.Id);Assert.Single(await context.Games.GetAllAsync(),value=>!value.IsRemovedFromLibrary);
    }

    [Fact]
    public async Task RemovalMarkersDoNotTouchExecutableSavesOrCache()
    {
        var context=await CreateLibraryAsync();var exe=Path.Combine(root,"installed","game.exe");var save=Path.Combine(root,"saves","slot.dat");var cache=Path.Combine(root,"SaveCache","snapshot.gshpack");foreach(var file in new[]{exe,save,cache}){Directory.CreateDirectory(Path.GetDirectoryName(file)!);await File.WriteAllTextAsync(file,"kept");}var game=new Game{Name="Local",ExecutablePath=exe};await context.Library.SaveAsync(game,new GameInstallation{ExecutablePath=exe,IsInstalled=true});await context.Library.RemoveFromLibraryAsync(game.Id);await context.Library.MarkRemoteContentDeletedAsync(game.Id);Assert.All(new[]{exe,save,cache},file=>Assert.True(File.Exists(file)));
    }

    private GoogleDriveRemoteGameDeletionService CreateService(DriveFake api)=>new(api,new CredentialFake{Credential=new GoogleCredentialRecord{AccountId="account",RootFolderId="root"}});
    private static DriveFake CreateDrive(Guid gameId,Guid otherId)
    {
        var account=GoogleDriveRemoteLocator.AccountNamespace("account");var api=new DriveFake();api.Add(Item("root","Game Sync Hub Server",Folder,[],new Dictionary<string,string>{{"gshType","root"},{"gshApp","game-sync-hub"},{"gshAccount",account}}));api.Add(Item("games","Juegos",Folder,["root"],new Dictionary<string,string>{{"gshType","games"}}));api.Add(Item("game","Juego",Folder,["games"],new Dictionary<string,string>{{"gshGame",gameId.ToString("N")},{"gshType","game-v12"}}));api.Add(Item("data","Datos",Folder,["game"],new Dictionary<string,string>{{"gshGame",gameId.ToString("N")}}));api.Add(Item("package","slot.gshpack","application/octet-stream",["data"],new Dictionary<string,string>{{"gshGame",gameId.ToString("N")}}));api.Add(Item("other-game","Otro",Folder,["games"],new Dictionary<string,string>{{"gshGame",otherId.ToString("N")}}));api.Add(Item("probe","Sonda",Folder,["root"],new Dictionary<string,string>{{"gshType","probe"}}));return api;
    }
    private static GoogleDriveItem Item(string id,string name,string mime,IReadOnlyList<string> parents,IReadOnlyDictionary<string,string> properties)=>new(id,name,mime,parents,properties,false,null,null,"etag-1",1);

    private async Task<LibraryContext> CreateLibraryAsync()
    {
        var paths=new AppPaths(false,Path.Combine(root,"library"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var library=new LibraryService(games,new GameInstallationRepository(database),new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),new AuditTrailService(paths,database),database,paths);return new(games,library);
    }
    private sealed record LibraryContext(GameRepository Games,LibraryService Library);
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class CredentialFake:IGoogleCredentialStore
    {
        public GoogleCredentialRecord? Credential { get; init; }
        public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(Credential);}public Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteCredentialAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)=>Task.FromResult<GoogleOAuthClientConfiguration?>(null);public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteClientConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
    private sealed class DriveFake:IGoogleDriveApi
    {
        private readonly Dictionary<string,GoogleDriveItem> items=[];public bool Offline;public List<string> DeleteCalls { get; }=[];public IReadOnlyCollection<GoogleDriveItem> Items=>items.Values;
        public void Add(GoogleDriveItem item)=>items[item.Id]=item;
        private void Check(CancellationToken ct){ct.ThrowIfCancellationRequested();if(Offline)throw new HttpRequestException("offline");}
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default){Check(ct);return Task.FromResult(items.GetValueOrDefault(id));}
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default){Check(ct);return Task.FromResult<IReadOnlyList<GoogleDriveItem>>(items.Values.Where(value=>!value.Trashed&&(parent is null||value.Parents.Contains(parent))&&properties.All(pair=>value.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)).ToArray());}
        public Task DeleteAsync(string id,CancellationToken ct=default){Check(ct);DeleteCalls.Add(id);var remove=new HashSet<string>{id};bool changed;do{changed=false;foreach(var child in items.Values.Where(value=>value.Parents.Any(remove.Contains)).ToArray())changed|=remove.Add(child.Id);}while(changed);foreach(var value in remove)items.Remove(value);return Task.CompletedTask;}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotImplementedException();public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotImplementedException();
    }
}
