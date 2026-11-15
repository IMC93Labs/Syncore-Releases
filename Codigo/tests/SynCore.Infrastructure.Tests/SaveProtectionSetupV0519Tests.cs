using SynCore.Core;
using SynCore.Infrastructure;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveProtectionSetupV0519Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0519-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task InitialLocalSaveCreatesVerifiedPackageCommitAndCurrent()
    {
        var paths=new AppPaths(false,Path.Combine(root,"profile"));paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var gameId=Guid.NewGuid();var profileId=Guid.NewGuid();var cache=Directory.CreateDirectory(Path.Combine(paths.SaveCacheDirectory,gameId.ToString("N"),profileId.ToString("N"))).FullName;await File.WriteAllTextAsync(Path.Combine(cache,"slot.sav"),"RDR2-SYNTHETIC-SAVE");var saveSetId=CloudIdentity.SaveSetId(gameId);
        await repository.UpsertSaveSetAsync(new GameSaveSet{Id=saveSetId,GameId=gameId,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,HasLocalChanges=true,Sources=[new SaveSource{SaveSetId=saveSetId,LegacySaveProfileId=profileId,OriginalPath=Path.Combine(root,"synthetic-save"),ActivePath=cache,Verified=true}]});
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"FakeDrive"),codec);var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,remote,paths,new AuditTrailService(paths,database));

        var result=await engine.ProtectInitialAsync(gameId);

        Assert.True(result.Success,result.Message);Assert.Equal(CloudEngineState.Synced,result.State);var state=await remote.ReadStateAsync(gameId);Assert.NotNull(state?.CurrentCommitId);Assert.NotNull(state?.CurrentPackageId);Assert.Single(await remote.ListCommitsAsync(gameId));await using var package=await remote.OpenPackageAsync(gameId,state!.CurrentPackageId!);Assert.True(package.Length>0);var persisted=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId);Assert.Equal(state.CurrentCommitId,persisted!.CurrentCommitId);Assert.Equal(profileId,Assert.Single(persisted.Sources).LegacySaveProfileId);
    }

    [Fact]
    public async Task ProfileIdentityAndLocalPathsSurviveRepositoryReopen()
    {
        var paths=new AppPaths(false,Path.Combine(root,"reopen"));paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var gameId=Guid.NewGuid();var profile=new SaveProfile{Id=Guid.NewGuid(),GameId=gameId,DeviceId=paths.CurrentDeviceId,OriginalPathTemplate=@"%APPDATA%\SyntheticGame",NormalizedPath=Path.Combine(root,"save"),LocalCachePath=Path.Combine(root,"cache"),JunctionTarget=Path.Combine(root,"cache"),JunctionStatus="Active",UserConfirmed=true};await new SaveProfileRepository(database).UpsertAsync(profile);

        var reopened=new SaveProfileRepository(new SqliteDatabase(paths));var actual=Assert.Single(await reopened.GetByGameAsync(gameId));

        Assert.Equal(profile.Id,actual.Id);Assert.Equal(paths.CurrentDeviceId,actual.DeviceId);Assert.Equal(profile.NormalizedPath,actual.NormalizedPath);Assert.Equal(profile.LocalCachePath,actual.LocalCachePath);Assert.Equal(profile.JunctionTarget,actual.JunctionTarget);
    }

    [Fact]
    public void SaveSuggestionAndQuickLocationUiExposeOnlyReadablePaths()
    {
        var suggestion=new SavePathSuggestion(@"C:\Users\Test\AppData\Roaming\Game",@"%APPDATA%\Game","Goldberg","fixture");Assert.Equal(suggestion.DisplayText,suggestion.ToString());Assert.DoesNotContain(nameof(SavePathSuggestion),suggestion.ToString());var codigo=FindCodigo();var wizard=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var configure=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConfigureThisDeviceWindow.xaml.cs"));Assert.Contains("InitialDirectory=initialDirectory",wizard);Assert.Contains("InitialDirectory=initialDirectory",configure);Assert.DoesNotContain("SavePathBox.Text=PortableSavePath.Expand(token)",wizard);Assert.DoesNotContain("SavePathText.Text=PortableSavePath.Expand(token)",configure);
    }

    [Fact][Trait("Category","RealGoogleDrive")]
    public async Task OptionalRealDriveInitialCurrentProbeLeavesNoResidue()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0519_REAL_SAVE_SETUP")!="1")return;Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_V0519_REAL_SAVE_SETUP_APPROVED"));Assert.Equal("1",Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE"));var paths=new AppPaths(false);paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var audit=new AuditTrailService(paths,database);using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta credencial aislada para la prueba real.");var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official,TimeSpan.FromMinutes(5));var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth,audit),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));var marker=new Dictionary<string,string>{{"gshType","save-protection-setup-test"},{"gshApp","game-sync-hub"},{"IsSyntheticProbe","true"}};foreach(var stale in await api.ListAsync(credential.RootFolderId!,marker))await api.DeleteAsync(stale.Id);GoogleDriveItem? folder=null;
        try
        {
            folder=await api.CreateFolderAsync(credential.RootFolderId!,"_TEST_SaveProtectionSetup_v0519",marker);var operation=Guid.NewGuid();var game=Guid.NewGuid();var packageBytes=Enumerable.Range(0,32768).Select(value=>(byte)(value*17+3)).ToArray();var packagePath=Path.Combine(root,"initial.gshpack");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(packagePath,packageBytes);var package=await api.UploadAsync(new(operation,folder.Id,"initial.gshpack",packagePath,"application/octet-stream",marker));var packageHash=Convert.ToHexString(SHA256.HashData(packageBytes));var commitPath=Path.Combine(root,"commit.json");await File.WriteAllBytesAsync(commitPath,JsonSerializer.SerializeToUtf8Bytes(new{GameId=game,CommitId="initial-"+operation.ToString("N"),PackageId=package.Id,PackageHash=packageHash}));await api.UploadAsync(new(operation,folder.Id,"commit.json",commitPath,"application/json",marker));var currentPath=Path.Combine(root,"Current.json");await File.WriteAllBytesAsync(currentPath,JsonSerializer.SerializeToUtf8Bytes(new{GameId=game,CurrentPackageId=package.Id,OperationId=operation}));var current=await api.UploadAsync(new(operation,folder.Id,"Current.json",currentPath,"application/json",marker));Assert.Equal(SHA256.HashData(packageBytes),SHA256.HashData(await api.DownloadAsync(package.Id)));var currentState=JsonDocument.Parse(await api.DownloadAsync(current.Id));Assert.Equal(package.Id,currentState.RootElement.GetProperty("CurrentPackageId").GetString());Assert.Equal(3,(await api.ListAsync(folder.Id,marker)).Count);
        }
        finally{if(folder is not null)await api.DeleteAsync(folder.Id);}Assert.Empty(await api.ListAsync(credential.RootFolderId!,marker));
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"VERSION")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}GC.SuppressFinalize(this);}
}
