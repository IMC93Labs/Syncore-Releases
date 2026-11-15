using System.Text.Json;
using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PersistentCloudKnowledgeV0518Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0518-"+Guid.NewGuid().ToString("N"));

    [Fact] public async Task PortableKnowledgeStatsHistoryAndRemovedGameRoundTripToCleanPc()
    {
        var drive=Path.Combine(root,"drive");var id=Guid.NewGuid();var pc1=await Context.CreateAsync(Path.Combine(root,"pc1"),drive);var game=new Game{Id=id,Name="Project CARS 3",Description="Ficha",Developer="Slightly Mad Studios",TrackedPlayTime=TimeSpan.FromHours(4),TotalSessionCount=2,LastPlayedUtc=DateTimeOffset.Parse("2026-08-01T12:00:00Z")};await pc1.Games.UpsertAsync(game);
        var absolute=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Slightly Mad Studios","Project CARS 3");await pc1.Profiles.UpsertAsync(new SaveProfile{GameId=id,DeviceId=pc1.Paths.CurrentDeviceId,OriginalPathTemplate=absolute,NormalizedPath=absolute,UserConfirmed=true,DetectionSource="Manual"});await pc1.Cloud.UpsertSaveSetAsync(new GameSaveSet{GameId=id,DeviceId=pc1.Paths.CurrentDeviceId,CurrentCommitId="commit-a",CurrentPackageId="package-a",PreviousPackageId="package-z"});await pc1.Service.SynchronizeAsync();
        var json=JsonSerializer.Serialize((await pc1.Store.ReadAsync())!);Assert.Contains("%LOCALAPPDATA%",json);Assert.DoesNotContain(Environment.UserName,json,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain(absolute,json,StringComparison.OrdinalIgnoreCase);
        game.IsRemovedFromLibrary=true;game.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;await pc1.Games.UpsertAsync(game);await pc1.Service.SynchronizeAsync();var pc2=await Context.CreateAsync(Path.Combine(root,"pc2"),drive);await pc2.Service.SynchronizeAsync();var remembered=Assert.Single(await pc2.Games.GetAllAsync());Assert.Equal(id,remembered.Id);Assert.True(remembered.IsRemovedFromLibrary);Assert.False(remembered.IsInstalled);Assert.Equal(TimeSpan.FromHours(4),remembered.TrackedPlayTime+remembered.ImportedPlayTime);var remote=await pc2.Service.GetRemoteGameAsync(id);Assert.Contains(remote!.KnownSavePaths,value=>value.PortablePath.StartsWith("%LOCALAPPDATA%",StringComparison.OrdinalIgnoreCase));Assert.Empty(await pc2.Installations.GetAllAsync());Assert.Empty(await pc2.Profiles.GetAllAsync());
    }

    [Fact] public void NormalizerAcceptsOnlyCurrentPcStandardFoldersAndRemoteSuggestionsNeedExistence()
    {
        var local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Vendor","Game");var portable=PortableSavePath.TryNormalize(local);Assert.Equal(@"%LOCALAPPDATA%\Vendor\Game",portable);Assert.Null(PortableSavePath.TryNormalize(@"D:\Private\Game"));Assert.True(PortableSavePath.IsSafe(@"%LOCALLOW%\Studio\Game"));Assert.False(PortableSavePath.IsSafe(@"C:\Users\someone\Game"));var game=new Game{Name="Synthetic"};var values=PortableSavePath.FindExisting(game,[new(){PortablePath=@"%APPDATA%\Synthetic",Source="Drive"}],path=>path.EndsWith("Synthetic"));Assert.Single(values);Assert.Equal("Drive",values[0].Source);
    }

    [Fact] public async Task DefinitivelyDeletedGameIsNotPublishedOrRecoverable()
    {
        var drive=Path.Combine(root,"deleted-drive");var pc=await Context.CreateAsync(Path.Combine(root,"deleted-pc"),drive);await pc.Games.UpsertAsync(new Game{Id=Guid.NewGuid(),Name="Borrado",RemoteContentDeletedUtc=DateTimeOffset.UtcNow});await pc.Service.SynchronizeAsync();Assert.True((await pc.Store.ReadAsync())?.Games.Count is null or 0);var clean=await Context.CreateAsync(Path.Combine(root,"deleted-clean"),drive);await clean.Service.SynchronizeAsync();Assert.Empty(await clean.Games.GetAllAsync());
    }

    [Fact] public async Task UnchangedCatalogIsNotRepublishedOrReverifiedRepeatedly()
    {
        var drive=Path.Combine(root,"no-op-drive");var pc=await Context.CreateAsync(Path.Combine(root,"no-op-pc"),drive);await pc.Games.UpsertAsync(new Game{Id=Guid.NewGuid(),Name="Sin cambios"});await pc.Service.SynchronizeAsync();var first=(await pc.Store.ReadAsync())!;await Task.Delay(20);await pc.Service.SynchronizeAsync();var second=(await pc.Store.ReadAsync())!;Assert.Equal(first.OperationId,second.OperationId);Assert.Equal(first.Revision,second.Revision);
    }

    [Fact] public async Task UnconfirmedVariantSeedsAreNotPublishedAndHistoricalOnesAreRemoved()
    {
        var drive=Path.Combine(root,"variant-drive");var id=Guid.NewGuid();var pc=await Context.CreateAsync(Path.Combine(root,"variant-pc"),drive);await pc.Games.UpsertAsync(new Game{Id=id,Name="Red Dead Redemption 2"});
        await pc.Store.PublishAsync(new RemoteLibraryCatalog{Games=[new(){GameId=id,Name="Red Dead Redemption 2",KnownSavePaths=[new(){PortablePath=@"%APPDATA%\Goldberg SocialClub Emu Saves",Variant="Goldberg",Source="1 Direcciones.txt"}]}]});
        var confirmed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),".1911");await pc.Profiles.UpsertAsync(new SaveProfile{GameId=id,DeviceId=pc.Paths.CurrentDeviceId,OriginalPathTemplate=confirmed,NormalizedPath=confirmed,UserConfirmed=true,DetectionSource="Manual"});await pc.Service.SynchronizeAsync();
        var paths=Assert.Single((await pc.Store.ReadAsync())!.Games).KnownSavePaths;var path=Assert.Single(paths);Assert.Equal(@"%APPDATA%\.1911",path.PortablePath);Assert.DoesNotContain(paths,value=>value.Variant=="Goldberg");
    }

    [Fact] public void AboutAndSelectorsExposePortableKnowledgeWithoutLocalPathRecovery()
    {
        var codigo=FindCodigo();var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml"));var library=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","KnownSavePathsWindow.xaml"));var configure=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConfigureThisDeviceWindow.xaml"));Assert.Contains("Rutas conocidas de partidas",main);Assert.DoesNotContain("ItemsSource=\"{Binding KnownSavePathKnowledge",main);Assert.Contains("PortablePath",library);Assert.Contains("ResolvedPath",library);Assert.Contains("<Expander",library);Assert.Contains("Ruta de partidas detectada",configure);Assert.Contains("%APPDATA%",configure);Assert.Contains("%LOCALAPPDATA%",configure);Assert.Contains("%LOCALLOW%",configure);Assert.Contains("%DOCUMENTS%",configure);
    }

    [Fact] public async Task ForeignJunctionMigrationCopiesVerifiesAndPreservesOldTarget()
    {
        if(!OperatingSystem.IsWindows())return;var area=Path.Combine(root,"junction");var old=Path.Combine(area,"old-target");var link=Path.Combine(area,"game-save");var managed=Path.Combine(area,"SaveCache");Directory.CreateDirectory(old);await File.WriteAllTextAsync(Path.Combine(old,"slot.dat"),"SAVE-IDENTIFIABLE");var before=await ForeignJunctionMigration.TreeHashAsync(old);WindowsJunctionApi.Create(link,old);try{await ForeignJunctionMigration.MigrateAsync(link,old,managed,new StableSnapshotService());Assert.Equal(before,await ForeignJunctionMigration.TreeHashAsync(old));Assert.Equal(before,await ForeignJunctionMigration.TreeHashAsync(managed));Assert.Equal(before,await ForeignJunctionMigration.TreeHashAsync(link));Assert.True(Directory.Exists(old));Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(managed)),WindowsJunctionApi.Read(link).Target,StringComparer.OrdinalIgnoreCase);}finally{if(Directory.Exists(link)&&(File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0)WindowsJunctionApi.DeleteExpected(link,managed);}
    }

    [Fact][Trait("Category","RealGoogleDrive")] public async Task OptionalRealDrivePortableKnowledgeProbeLeavesNoResidue()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0518_REAL_KNOWLEDGE")!="1")return;Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_V0518_REAL_KNOWLEDGE_APPROVED"));Assert.Equal("1",Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var audit=new AuditTrailService(paths,db);using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta credencial aislada.");var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official,TimeSpan.FromMinutes(5));var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth,audit),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));var marker=new Dictionary<string,string>{{"gshType","persistent-knowledge-test"},{"gshApp","game-sync-hub"},{"IsSyntheticProbe","true"}};foreach(var stale in await api.ListAsync(credential.RootFolderId!,marker))await api.DeleteAsync(stale.Id);GoogleDriveItem? folder=null;try{folder=await api.CreateFolderAsync(credential.RootFolderId!,"_TEST_PersistentCloudKnowledge_v0518",marker);var fixture=new RemoteLibraryCatalog{Games=[new(){GameId=Guid.NewGuid(),Name="Synthetic",KnownSavePaths=[new(){PortablePath=@"%LOCALAPPDATA%\Synthetic"}],TotalPlayTimeTicks=TimeSpan.FromHours(2).Ticks,TotalSessionCount=1,SaveSets=[new(){SaveSetId=Guid.NewGuid(),CurrentCommitId="a",PreviousCommitId="z"}]}]};var file=Path.Combine(root,"real-catalog.json");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(file,JsonSerializer.SerializeToUtf8Bytes(fixture));var uploaded=await api.UploadAsync(new(Guid.NewGuid(),folder.Id,"library-catalog.json",file,"application/json",marker));var downloaded=await api.DownloadAsync(uploaded.Id);Assert.Equal(SHA256.HashData(await File.ReadAllBytesAsync(file)),SHA256.HashData(downloaded));var text=System.Text.Encoding.UTF8.GetString(downloaded);Assert.Contains("%LOCALAPPDATA%",text);Assert.DoesNotContain(Environment.UserName,text,StringComparison.OrdinalIgnoreCase);}finally{if(folder is not null)await api.DeleteAsync(folder.Id);}Assert.Empty(await api.ListAsync(credential.RootFolderId!,marker));
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d!.FullName;}
    private sealed record Context(AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,SaveProfileRepository Profiles,CloudStateRepository Cloud,FileRemoteLibraryCatalogStore Store,RemoteLibraryService Service)
    {
        public static async Task<Context> CreateAsync(string local,string drive){var paths=new AppPaths(false,local,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var profiles=new SaveProfileRepository(db);var cloud=new CloudStateRepository(db);var store=new FileRemoteLibraryCatalogStore(drive);var service=new RemoteLibraryService(store,games,installations,cloud,paths,profiles:profiles);return new(paths,games,installations,profiles,cloud,store,service);}
    }
}
