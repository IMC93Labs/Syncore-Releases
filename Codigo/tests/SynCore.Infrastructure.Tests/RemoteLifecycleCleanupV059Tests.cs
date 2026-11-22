using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteLifecycleCleanupV059Tests:IDisposable
{
    private const string Folder="application/vnd.google-apps.folder";
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v059-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DefinitiveDeletionRemovesGameProfileCatalogAndLooseReferencesOnlyForGameId()
    {
        var api=new LifecycleDrive();var gameId=Guid.NewGuid();var otherId=Guid.NewGuid();api.Initialize();api.AddGame(gameId,"Juego");api.AddGame(otherId,"Otro");api.AddLooseReference(gameId);api.AddGlobalReference(gameId);
        var result=await Service(api).DeleteAsync(gameId);
        Assert.True(result.Success,result.Message);Assert.False(api.ContainsIdentity(gameId));Assert.True(api.ContainsIdentity(otherId));Assert.Contains(api.AllItems,value=>value.Id=="system");Assert.Equal("",api.AllItems.Single(value=>value.Id=="system").AppProperties.GetValueOrDefault("gshGame"));Assert.DoesNotContain(ReadCatalog(api).Games,value=>value.GameId==gameId);Assert.Contains(ReadCatalog(api).Games,value=>value.GameId==otherId);
        Assert.Single(api.Children("games"));Assert.Single(api.Children("profiles"));
    }

    [Fact]
    public async Task DuplicateContainersForSameGameIdAreAllRemovedWithoutTouchingAnotherGame()
    {
        var api=new LifecycleDrive();var gameId=Guid.NewGuid();var otherId=Guid.NewGuid();api.Initialize();api.AddGame(gameId,"Uno");api.AddDuplicateGameFolder(gameId);api.AddGame(otherId,"Otro");
        var result=await Service(api).DeleteAsync(gameId);
        Assert.True(result.Success,result.Message);Assert.False(api.ContainsIdentity(gameId));Assert.True(api.ContainsIdentity(otherId));Assert.Single(api.Children("games"));
    }

    [Fact]
    public async Task RetryRevalidatesChangedVersionByImmutableGameIdAndNeverTouchesNewSameNameGame()
    {
        var api=new LifecycleDrive();var oldId=Guid.NewGuid();var newId=Guid.NewGuid();api.Initialize();api.AddGame(oldId,"Metal Gear");api.AddGame(newId,"Metal Gear");api.ChangeVersionDuringValidationFor=oldId;
        var result=await Service(api).DeleteAsync(oldId);
        Assert.True(result.Success,result.Message);Assert.False(api.ContainsIdentity(oldId));Assert.True(api.ContainsIdentity(newId));Assert.Contains(ReadCatalog(api).Games,value=>value.GameId==newId);Assert.DoesNotContain(ReadCatalog(api).Games,value=>value.GameId==oldId);
    }

    [Fact]
    public async Task RetryTreatsAlreadyDeletedTargetAsReconciledAndKeepsSiblingGame()
    {
        var api=new LifecycleDrive();var oldId=Guid.NewGuid();var siblingId=Guid.NewGuid();api.Initialize();api.AddGame(oldId,"Metal Gear");api.AddGame(siblingId,"Metal Gear");api.RemoveDuringValidationFor=oldId;
        var result=await Service(api).DeleteAsync(oldId);
        Assert.True(result.Success,result.Message);Assert.False(api.ContainsIdentity(oldId));Assert.True(api.ContainsIdentity(siblingId));
    }

    [Fact]
    public async Task PendingDeleteCannotRepublishProfileAndSuccessfulDeletePurgesLocalPendingState()
    {
        var drive=Path.Combine(root,"file-drive");var local=Path.Combine(root,"local");var context=await LocalContext.CreateAsync(local,drive);var game=new Game{Name="Pendiente",RemoteDeletePending=true};await context.Games.UpsertAsync(game);await context.Remote.SaveGameProfileAsync(game);
        await context.Remote.SynchronizeAsync();Assert.False(File.Exists(Path.Combine(drive,"Library","GameProfiles",game.Id.ToString("N"),"metadata.json")));
        var restarted=await LocalContext.CreateAsync(local,drive);await restarted.Remote.SynchronizeAsync();Assert.False(File.Exists(Path.Combine(drive,"Library","GameProfiles",game.Id.ToString("N"),"metadata.json")));
        await restarted.Remote.ForgetDeletedGameAsync(game.Id);Assert.False(Directory.Exists(Path.Combine(restarted.Paths.RemoteLibraryDirectory,"GameProfiles",game.Id.ToString("N"))));
    }

    [Fact]
    public async Task TwentyAddRemoveRestoreDeleteReaddCyclesDoNotGrowRemoteIdentity()
    {
        var api=new LifecycleDrive();api.Initialize();var local=await CreateLibraryAsync();Guid? priorDeleted=null;
        for(var cycle=1;cycle<=20;cycle++)
        {
            var added=await local.Library.SaveAsync(new Game{Name="Juego cÃ­clico",MetadataProviderId="fake",MetadataExternalId="same"},null);if(priorDeleted.HasValue)Assert.NotEqual(priorDeleted.Value,added.Id);api.AddGame(added.Id,"Juego cÃ­clico");
            await local.Library.RemoveFromLibraryAsync(added.Id);var restorable=await local.Library.FindRestorableAsync(new Game{Name=added.Name,MetadataProviderId="fake",MetadataExternalId="same"});Assert.Equal(added.Id,restorable!.Id);
            var restored=await local.Library.SaveAsync(new Game{Name=added.Name,MetadataProviderId="fake",MetadataExternalId="same"},null);Assert.Equal(added.Id,restored.Id);Assert.Equal(1,api.GameFolderCount(added.Id));Assert.Equal(1,api.ProfileFolderCount(added.Id));
            await local.Library.RemoveFromLibraryAsync(restored.Id);var pending=await local.Games.GetAsync(restored.Id)??throw new InvalidOperationException();pending.RemoteDeletePending=true;await local.Games.UpsertAsync(pending);var deleted=await Service(api).DeleteAsync(restored.Id);Assert.True(deleted.Success,deleted.Message);await local.Library.MarkRemoteContentDeletedAsync(restored.Id);Assert.False(api.ContainsIdentity(restored.Id));Assert.DoesNotContain(ReadCatalog(api).Games,value=>value.GameId==restored.Id);priorDeleted=restored.Id;
            if(cycle%5==0)local=await CreateLibraryAsync();
        }
        var final=await local.Library.SaveAsync(new Game{Name="Juego cÃ­clico",MetadataProviderId="fake",MetadataExternalId="same"},null);api.AddGame(final.Id,"Juego cÃ­clico");await Task.Delay(50);Assert.Equal(1,api.GameFolderCount(final.Id));Assert.Equal(1,api.ProfileFolderCount(final.Id));Assert.Single(ReadCatalog(api).Games);Assert.DoesNotContain(api.AllItems,value=>value.Name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase));
    }

    private static RemoteLibraryCatalog ReadCatalog(LifecycleDrive api)=>JsonSerializer.Deserialize<RemoteLibraryCatalog>(api.Content("catalog"),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
    private static GoogleDriveRemoteGameDeletionService Service(LifecycleDrive api)=>new(api,new Credentials(),lifecycle:new RemoteLifecycleCoordinator());
    private async Task<LibraryContext> CreateLibraryAsync(){var paths=new AppPaths(false,Path.Combine(root,"library"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);return new(games,new LibraryService(games,new GameInstallationRepository(database),new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),new AuditTrailService(paths,database),database,paths));}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private sealed record LibraryContext(GameRepository Games,LibraryService Library);
    private sealed record LocalContext(AppPaths Paths,GameRepository Games,RemoteLibraryService Remote)
    {public static async Task<LocalContext> CreateAsync(string local,string drive){var paths=new AppPaths(false,local);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);return new(paths,games,new RemoteLibraryService(new FileRemoteLibraryCatalogStore(drive),games,new GameInstallationRepository(db),new CloudStateRepository(db),paths,lifecycle:new RemoteLifecycleCoordinator()));}}

    private sealed class Credentials:IGoogleCredentialStore
    {public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default)=>Task.FromResult<GoogleCredentialRecord?>(new(){AccountId="account",RootFolderId="root"});public Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteCredentialAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)=>Task.FromResult<GoogleOAuthClientConfiguration?>(null);public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteClientConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;}

    private sealed class LifecycleDrive:IGoogleDriveApi
    {
        private readonly Dictionary<string,GoogleDriveItem> items=[];private readonly Dictionary<string,byte[]> contents=[];private long sequence;private readonly HashSet<string> validationTouched=[];
        public Guid? ChangeVersionDuringValidationFor{get;set;} public Guid? RemoveDuringValidationFor{get;set;}
        public IReadOnlyCollection<GoogleDriveItem> AllItems=>items.Values;
        public void Initialize(){var account=GoogleDriveRemoteLocator.AccountNamespace("account");Add(Item("root","Game Sync Hub Server",Folder,[],new(){{"gshType","root"},{"gshApp","game-sync-hub"},{"gshAccount",account}}));Add(Item("games","Juegos",Folder,["root"],new(){{"gshType","games"}}));Add(Item("profiles","Fichas de juegos",Folder,["root"],new(){{"gshType","game-profiles"}}));Add(Item("system","Sistema - no modificar",Folder,["root"],new(){{"gshType","system"}}));Add(Item("catalog","library-catalog.json","application/json",["root"],new(){{"gshType","library-catalog"},{"gshCatalog","canonical"}}),JsonSerializer.SerializeToUtf8Bytes(new RemoteLibraryCatalog{OperationId=Guid.NewGuid()}));}
        public void AddGame(Guid id,string name){var suffix=(++sequence).ToString();Add(Item("game-"+suffix,name,Folder,["games"],new(){{"gshType","game-v12"},{"gshGame",id.ToString("N")}}));Add(Item("data-"+suffix,"Datos",Folder,["game-"+suffix],new(){{"gshType","data"},{"gshGame",id.ToString("N")}}));Add(Item("profile-"+suffix,id.ToString("N"),Folder,["profiles"],new(){{"gshType","game-profile"},{"gshGameId",id.ToString("N")}}));Add(Item("metadata-"+suffix,"metadata.json","application/json",["profile-"+suffix],new(){{"gshType","game-profile-metadata"},{"gshGameId",id.ToString("N")}}),JsonSerializer.SerializeToUtf8Bytes(new RemoteGameProfile{GameId=id,Name=name}));var catalog=ReadCatalog(this);catalog.Games.RemoveAll(value=>value.GameId==id);catalog.Games.Add(new(){GameId=id,Name=name});contents["catalog"]=JsonSerializer.SerializeToUtf8Bytes(catalog);}
        public void AddDuplicateGameFolder(Guid id)=>Add(Item("duplicate-"+(++sequence),"Duplicado",Folder,["games"],new(){{"gshType","game-v12"},{"gshGame",id.ToString("N")}}));
        public void AddLooseReference(Guid id)=>Add(Item("loose-"+(++sequence),"pending.json","application/json",["system"],new()),JsonSerializer.SerializeToUtf8Bytes(new{GameId=id,State="pending"}));
        public void AddGlobalReference(Guid id){var current=items["system"];items["system"]=current with{AppProperties=new Dictionary<string,string>(current.AppProperties){{"gshGame",id.ToString("N")}}};}
        public bool ContainsIdentity(Guid id)=>items.Values.Any(value=>value.AppProperties.Values.Any(text=>Guid.TryParse(text,out var parsed)&&parsed==id))||contents.Where(pair=>items.GetValueOrDefault(pair.Key)?.Name.EndsWith(".json")==true).Any(pair=>WithoutTombstones(JsonDocument.Parse(pair.Value).RootElement).Contains(id.ToString(),StringComparison.OrdinalIgnoreCase));
        // The canonical catalog deliberately keeps a DeletedGames tombstone so other PCs learn about the deletion.
        private static string WithoutTombstones(JsonElement root)=>root.ValueKind==JsonValueKind.Object?string.Concat(root.EnumerateObject().Where(property=>!property.NameEquals("DeletedGames")&&!property.Name.Equals("deletedGames",StringComparison.OrdinalIgnoreCase)).Select(property=>property.Value.ToString())):root.ToString();
        public int GameFolderCount(Guid id)=>items.Values.Count(value=>value.Parents.Contains("games")&&value.AppProperties.GetValueOrDefault("gshGame")==id.ToString("N"));public int ProfileFolderCount(Guid id)=>items.Values.Count(value=>value.Parents.Contains("profiles")&&value.AppProperties.GetValueOrDefault("gshGameId")==id.ToString("N"));public IReadOnlyList<GoogleDriveItem> Children(string id)=>items.Values.Where(value=>value.Parents.Contains(id)).ToArray();public byte[] Content(string id)=>contents[id];
        private void Add(GoogleDriveItem item,byte[]? content=null){items[item.Id]=item;if(content is not null)contents[item.Id]=content;}
        private static GoogleDriveItem Item(string id,string name,string mime,IReadOnlyList<string> parents,Dictionary<string,string> props)=>new(id,name,mime,parents,props,false,null,null,"etag-1",1);
        private static GoogleDriveItem Item(string id,string name,string mime,IReadOnlyList<string> parents,Dictionary<string,string> props,byte[] content)=>new(id,name,mime,parents,props,false,content.Length,null,"etag-1",1);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();var item=items.GetValueOrDefault(id);if(item is null)return Task.FromResult<GoogleDriveItem?>(null);
            if(item.AppProperties.TryGetValue("gshGame",out var text)&&Guid.TryParse(text,out var game)&&validationTouched.Add(id))
            {
                if(RemoveDuringValidationFor==game){DeleteTree(id);return Task.FromResult<GoogleDriveItem?>(null);}
                if(ChangeVersionDuringValidationFor==game){item=item with{ETag="etag-drift",Version=(item.Version??0)+1};items[id]=item;}
            }
            return Task.FromResult<GoogleDriveItem?>(item);
        }
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult<IReadOnlyList<GoogleDriveItem>>(items.Values.Where(value=>(parent is null||value.Parents.Contains(parent))&&props.All(pair=>value.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)).ToArray());}
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(contents[id]);}
        public Task DeleteAsync(string id,CancellationToken ct=default){ct.ThrowIfCancellationRequested();DeleteTree(id);return Task.CompletedTask;}
        private void DeleteTree(string id){var remove=new HashSet<string>{id};bool changed;do{changed=false;foreach(var child in items.Values.Where(value=>value.Parents.Any(remove.Contains)).ToArray())changed|=remove.Add(child.Id);}while(changed);foreach(var value in remove){items.Remove(value);contents.Remove(value);}}
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default){ct.ThrowIfCancellationRequested();contents[id]=content.ToArray();var old=items[id];var updated=old with{Size=content.Length,ETag="etag-"+(++sequence),Version=(old.Version??0)+1};items[id]=updated;return Task.FromResult(updated);}
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){ct.ThrowIfCancellationRequested();var updated=items[id] with{AppProperties=new Dictionary<string,string>(props),Version=(items[id].Version??0)+1};items[id]=updated;return Task.FromResult(updated);}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Task.FromResult(new GoogleDriveIdentity("account","Test"));public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotImplementedException();
    }
}
