using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteCatalogRebuildV0420Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0420-"+Guid.NewGuid().ToString("N"));
    private static readonly Guid GameId=Guid.Parse("e44f0754-d4a3-4671-b61e-b416e6c783c2");
    private static readonly Guid SaveSetId=Guid.Parse("0e7932be-95db-ca16-6c7c-29377c2a5247");
    private const string CurrentCommit="932e2f7526b72f1fb79e2e50c776def3";
    private const string CurrentPackage="dcdf3344f2f9fc7ccfdf30069ca2f927";
    private const string PreviousCommit="6fadde652f1faec2bf1acf02484d9534";
    private const string PreviousPackage="37dad40ef0f6d5ab3105cc02f31a3268";

    [Fact]
    public async Task MissingCatalogDiscoversRealShapeWithoutMutatingAndRequiresConfirmation()
    {
        await SeedAsync();var before=TreeHash(root);var fixture=await CreateAsync();
        var preview=await fixture.Library.SynchronizeAsync();
        Assert.True(preview.RequiresRecoveryConfirmation);Assert.Equal("Hemos encontrado 1 juego recuperable.",preview.Message);
        var game=Assert.Single(preview.Catalog!.Games);Assert.Equal(GameId,game.GameId);
        var set=Assert.Single(game.SaveSets);Assert.Equal(SaveSetId,set.SaveSetId);Assert.True(set.CurrentAvailable);Assert.False(set.PreviousAvailable);Assert.Equal(RemoteHistoryStatus.PreviousPackageMissing,set.HistoryStatus);Assert.Equal(RemoteSessionStatus.Stale,set.SessionStatus);
        Assert.Equal(before,TreeHash(root));Assert.Empty(await fixture.Games.GetAllAsync());
    }

    [Fact]
    public async Task ConfirmPublishesVerifiedCatalogImportsOnceAndSecondRunIsIdempotent()
    {
        await SeedAsync();var fixture=await CreateAsync();var preview=await fixture.Library.SynchronizeAsync();
        var confirmed=await fixture.Library.ConfirmRecoveryAsync(preview.Discovery!.OperationId);
        Assert.True(confirmed.Success);Assert.Equal(GameId,Assert.Single(await fixture.Games.GetAllAsync()).Id);
        var catalog=await fixture.Store.ReadAsync();Assert.Equal(4,catalog!.SchemaVersion);Assert.Equal(preview.Discovery.OperationId,catalog.OperationId);
        var second=await fixture.Library.SynchronizeAsync();Assert.False(second.RequiresRecoveryConfirmation);Assert.Single(await fixture.Games.GetAllAsync());Assert.Single(second.Catalog!.Games);
    }

    [Fact]
    public async Task ResidualFoldersAreClassifiedAndNeverAdoptedOrDeleted()
    {
        await SeedAsync();var games=Path.Combine(root,"Juegos");
        Directory.CreateDirectory(Path.Combine(games,"vacía"));
        Directory.CreateDirectory(Path.Combine(games,"Juego deadbeef"));
        Directory.CreateDirectory(Path.Combine(games,"incompleto","Datos"));
        Directory.CreateDirectory(Path.Combine(games,"estado-sin-paquete","Estado"));
        await File.WriteAllTextAsync(Path.Combine(games,"estado-sin-paquete","Estado","Estado de la partida.json"),"{}");
        Directory.CreateDirectory(Path.Combine(games,"paquete-sin-estado","Datos"));
        await File.WriteAllBytesAsync(Path.Combine(games,"paquete-sin-estado","Datos","x.gshpack"),[1]);
        Directory.CreateDirectory(Path.Combine(games,"json-inválido","Estado"));
        await File.WriteAllTextAsync(Path.Combine(games,"json-inválido","Estado","Estado de la partida.json"),"{");
        Directory.CreateDirectory(Path.Combine(games,"sonda"));
        await File.WriteAllTextAsync(Path.Combine(games,"sonda","probe.json"),"{\"probeId\":\"known\"}");
        var before=TreeHash(root);var result=await new FileRemoteLibraryCatalogStore(root).DiscoverAsync();
        Assert.Equal(1,result.ValidGames);Assert.True(result.Incomplete>=4);Assert.Contains(result.Items,value=>value.Classification==RemoteDataClassification.ConfirmedProbe);Assert.Contains(result.Items,value=>value.Classification==RemoteDataClassification.Unknown);
        Assert.Single(result.Catalog.Games);Assert.Equal(before,TreeHash(root));
    }

    [Fact]
    public async Task GoogleFakeDriveReproducesIndexlessRealLayoutReadOnly()
    {
        var paths=new AppPaths(false,Path.Combine(root,"google-local"));var credentials=new MemoryCredentialStore();var api=new FakeGoogleDriveApi();
        var remoteRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",Props("root"));
        var games=await api.CreateFolderAsync(remoteRoot.Id,"Juegos",Props("games"));var system=await api.CreateFolderAsync(remoteRoot.Id,"Sistema - no modificar",Props("system"));
        await api.CreateFolderAsync(system.Id,"indices",Props("indices"));await api.CreateFolderAsync(system.Id,"Legacy - profiles v1",Props("legacy"));
        var game=await api.CreateFolderAsync(games.Id,"Juego de prueba GameSync",new Dictionary<string,string>{{"gshType","game-v12"},{"gshGame",GameId.ToString("N")}});
        var data=await api.CreateFolderAsync(game.Id,"Datos",Props("data"));var stateFolder=await api.CreateFolderAsync(game.Id,"Estado",Props("state"));var commits=await api.CreateFolderAsync(stateFolder.Id,"Commits",Props("commits"));
        await api.CreateFolderAsync(game.Id,"Conflictos",Props("conflicts"));await api.CreateFolderAsync(game.Id,"Partida principal",Props("profile"));
        var state=new RemoteCloudState{SchemaVersion=2,GameId=GameId,SaveSetId=SaveSetId,CurrentCommitId=CurrentCommit,CurrentPackageId=CurrentPackage,PreviousCommitId=PreviousCommit,PreviousPackageId=PreviousPackage,Sequence=6};
        await Upload(api,data.Id,CurrentPackage+".gshpack",[1,2,3],new Dictionary<string,string>{{"gshType","package"},{"gshPackage",CurrentPackage}});
        await UploadJson(api,stateFolder.Id,"Estado de la partida.json",state,new Dictionary<string,string>{{"gshType","cloud-state"}});
        await UploadJson(api,commits.Id,CurrentCommit+".json",new RemoteCommit{CommitId=CurrentCommit,PackageId=CurrentPackage,GameId=GameId,SaveSetId=SaveSetId},new Dictionary<string,string>{{"gshType","commit"},{"gshCommit",CurrentCommit}});
        await UploadJson(api,commits.Id,PreviousCommit+".json",new RemoteCommit{CommitId=PreviousCommit,PackageId=PreviousPackage,GameId=GameId,SaveSetId=SaveSetId},new Dictionary<string,string>{{"gshType","commit"},{"gshCommit",PreviousCommit}});
        for(var i=0;i<4;i++)await UploadJson(api,commits.Id,$"other{i}.json",new RemoteCommit{CommitId=$"other{i}",PackageId="old",GameId=GameId,SaveSetId=SaveSetId},new Dictionary<string,string>{{"gshType","commit"},{"gshCommit",$"other{i}"}});
        await UploadJson(api,stateFolder.Id,"Sesión activa.json",new SessionLease{SessionId=Guid.NewGuid(),GameId=GameId,SaveSetId=SaveSetId,DeviceId=Guid.NewGuid(),StartedUtc=DateTimeOffset.Parse("2026-07-24T18:00:00Z"),ExpiresUtc=DateTimeOffset.Parse("2026-07-24T20:00:00Z")},new Dictionary<string,string>{{"gshType","session-lease"}});
        foreach(var id in new[]{"2461e814","3eaf6037","51cc6d3e","896f45a6","a97e0be6","f6f1225f"})await SeedSyntheticProbeAsync(api,games.Id,id);
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=remoteRoot.Id,Scopes=[GoogleOAuthService.DriveFileScope]});
        var before=await DriveHash(api);var discovered=await new GoogleDriveRemoteLibraryCatalogStore(api,credentials,paths).DiscoverAsync();
        Assert.Equal(1,discovered.ValidGames);Assert.Equal(6,discovered.PossibleProbeResidues);Assert.All(discovered.Items.Where(value=>value.Classification==RemoteDataClassification.ConfirmedProbe),value=>Assert.Contains("histórica",value.Message));Assert.Equal(GameId,Assert.Single(discovered.Catalog.Games).GameId);Assert.Equal(RemoteHistoryStatus.PreviousPackageMissing,Assert.Single(discovered.Catalog.Games[0].SaveSets).HistoryStatus);Assert.Equal(before,await DriveHash(api));
    }

    private async Task SeedSyntheticProbeAsync(FakeGoogleDriveApi api,string gamesId,string prefix)
    {
        var gameId=Guid.Parse(prefix+"-1111-4222-8333-123456789abc");var setId=CloudIdentity.SaveSetId(gameId);var commitId=prefix+"c";var packageId=prefix+"p";
        var game=await api.CreateFolderAsync(gamesId,"Juego "+prefix,new Dictionary<string,string>{{"gshType","game-v12"},{"gshGame",gameId.ToString("N")}});
        var data=await api.CreateFolderAsync(game.Id,"Datos",Props("data"));var stateFolder=await api.CreateFolderAsync(game.Id,"Estado",Props("state"));var commits=await api.CreateFolderAsync(stateFolder.Id,"Commits",Props("commits"));await api.CreateFolderAsync(game.Id,"Conflictos",Props("conflicts"));
        await Upload(api,data.Id,packageId+".gshpack",[1],new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId}});
        await UploadJson(api,stateFolder.Id,"Estado de la partida.json",new RemoteCloudState{SchemaVersion=2,GameId=gameId,SaveSetId=setId,CurrentCommitId=commitId,CurrentPackageId=packageId},new Dictionary<string,string>{{"gshType","cloud-state"}});
        await UploadJson(api,commits.Id,commitId+".json",new RemoteCommit{CommitId=commitId,PackageId=packageId,GameId=gameId,SaveSetId=setId},new Dictionary<string,string>{{"gshType","commit"},{"gshCommit",commitId}});
    }

    [Fact]
    public async Task CleanProfileLoadsIntegratedOAuthWithoutExternalFile()
    {
        if(!OperatingSystem.IsWindows())return;
        var paths=new AppPaths(false,Path.Combine(root,"oauth-clean"));var configuration=await new GoogleCredentialStore(paths).LoadClientConfigurationAsync();
        Assert.NotNull(configuration);Assert.NotEmpty(configuration!.ClientId);Assert.StartsWith("https://accounts.google.com/",configuration.AuthorizationEndpoint);Assert.Equal("https://oauth2.googleapis.com/token",configuration.TokenEndpoint);Assert.False(File.Exists(Path.Combine(paths.GoogleCredentialsDirectory,"oauth-client.dat")));
    }

    private async Task SeedAsync()
    {
        var system=Path.Combine(root,"Sistema - no modificar");Directory.CreateDirectory(Path.Combine(system,"indices"));Directory.CreateDirectory(Path.Combine(system,"Legacy - profiles v1"));
        var game=Path.Combine(root,"Juegos","Juego de prueba GameSync");var data=Path.Combine(game,"Datos");var stateFolder=Path.Combine(game,"Estado");var commits=Path.Combine(stateFolder,"Commits");
        Directory.CreateDirectory(Path.Combine(game,"Conflictos"));Directory.CreateDirectory(data);Directory.CreateDirectory(commits);Directory.CreateDirectory(Path.Combine(game,"Partida principal"));
        await File.WriteAllBytesAsync(Path.Combine(data,CurrentPackage+".gshpack"),[1,2,3,4]);
        var state=new RemoteCloudState{SchemaVersion=2,GameId=GameId,SaveSetId=SaveSetId,CurrentCommitId=CurrentCommit,CurrentPackageId=CurrentPackage,PreviousCommitId=PreviousCommit,PreviousPackageId=PreviousPackage,OperationId=Guid.Parse("8a7046bd-e973-4b0c-be5d-a23640e441e2"),Sequence=6,UpdatedUtc=DateTimeOffset.Parse("2026-07-24T19:24:22.6627778+00:00")};
        await Json(Path.Combine(stateFolder,"Estado de la partida.json"),state);
        await Json(Path.Combine(commits,CurrentCommit+".json"),new RemoteCommit{CommitId=CurrentCommit,PackageId=CurrentPackage,GameId=GameId,SaveSetId=SaveSetId});
        await Json(Path.Combine(commits,PreviousCommit+".json"),new RemoteCommit{CommitId=PreviousCommit,PackageId=PreviousPackage,GameId=GameId,SaveSetId=SaveSetId});
        for(var i=0;i<4;i++)await Json(Path.Combine(commits,$"other{i}.json"),new RemoteCommit{CommitId=$"other{i}",PackageId="old",GameId=GameId,SaveSetId=SaveSetId});
        await Json(Path.Combine(stateFolder,"Sesión activa.json"),new SessionLease{SessionId=Guid.NewGuid(),GameId=GameId,SaveSetId=SaveSetId,DeviceId=Guid.NewGuid(),StartedUtc=DateTimeOffset.Parse("2026-07-24T18:00:00Z"),ExpiresUtc=DateTimeOffset.Parse("2026-07-24T20:00:00Z")});
    }
    private async Task<Fixture> CreateAsync()
    {
        var paths=new AppPaths(false,Path.Combine(root,"local"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var store=new FileRemoteLibraryCatalogStore(root);
        return new(games,store,new RemoteLibraryService(store,games,new GameInstallationRepository(db),new CloudStateRepository(db),paths,new AuditTrailService(paths,db)));
    }
    private static Task Json<T>(string path,T value)=>File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(value));
    private static Dictionary<string,string> Props(string type)=>new(){{"gshType",type}};
    private async Task UploadJson<T>(FakeGoogleDriveApi api,string parent,string name,T value,IReadOnlyDictionary<string,string> props)=>await Upload(api,parent,name,JsonSerializer.SerializeToUtf8Bytes(value),props);
    private async Task Upload(FakeGoogleDriveApi api,string parent,string name,byte[] bytes,IReadOnlyDictionary<string,string> props){Directory.CreateDirectory(root);var path=Path.Combine(root,Guid.NewGuid().ToString("N"));await File.WriteAllBytesAsync(path,bytes);try{await api.UploadAsync(new(Guid.NewGuid(),parent,name,path,"application/octet-stream",props));}finally{File.Delete(path);}}
    private static async Task<string> DriveHash(FakeGoogleDriveApi api){using var sha=SHA256.Create();foreach(var item in api.Items.OrderBy(value=>value.Id)){var meta=System.Text.Encoding.UTF8.GetBytes($"{item.Id}|{item.Name}|{item.MimeType}|{string.Join(",",item.Parents)}|{string.Join(",",item.AppProperties.OrderBy(value=>value.Key).Select(value=>$"{value.Key}={value.Value}"))}");sha.TransformBlock(meta,0,meta.Length,null,0);if(item.MimeType!="application/vnd.google-apps.folder"){var bytes=await api.DownloadAsync(item.Id);sha.TransformBlock(bytes,0,bytes.Length,null,0);}}sha.TransformFinalBlock([],0,0);return Convert.ToHexString(sha.Hash!);}
    private static string TreeHash(string path)
    {
        using var sha=SHA256.Create();foreach(var file in Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Where(value=>!value.Contains($"{Path.DirectorySeparatorChar}local{Path.DirectorySeparatorChar}",StringComparison.OrdinalIgnoreCase)).OrderBy(value=>value,StringComparer.OrdinalIgnoreCase)){var name=System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(path,file));sha.TransformBlock(name,0,name.Length,null,0);var bytes=File.ReadAllBytes(file);sha.TransformBlock(bytes,0,bytes.Length,null,0);}sha.TransformFinalBlock([],0,0);return Convert.ToHexString(sha.Hash!);
    }
    public void Dispose(){try{Directory.Delete(root,true);}catch{}}
    private sealed record Fixture(GameRepository Games,FileRemoteLibraryCatalogStore Store,RemoteLibraryService Library);
}
