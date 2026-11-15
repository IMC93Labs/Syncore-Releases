using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryAndLaunchV0520Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0520",Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task CurrentAndPreviousArePublishedWithExactRootAndHashes()
    {
        var current=CreateSave("current","A");var previous=CreateSave("previous","B");var game=Guid.NewGuid();var store=new FileImmutableCloudStore(Path.Combine(root,"drive"),new SavePackageCodec());var request=new ManualRecoverySnapshot(game,Guid.NewGuid(),"Juego sintético",current,previous,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Juego: Juego sintético\r\nCarpeta: .1911\r\nDestino: %APPDATA%");
        await store.PublishManualRecoveryAsync(request);var published=Path.Combine(root,"drive","Games",game.ToString("N"),"Recuperación manual");Assert.True(Directory.Exists(Path.Combine(published,".1911")));Assert.True(Directory.Exists(Path.Combine(published,"Anterior",".1911")));Assert.Equal(await HashAsync(current),await HashAsync(Path.Combine(published,".1911")));Assert.Equal(await HashAsync(previous),await HashAsync(Path.Combine(published,"Anterior",".1911")));Assert.True(File.Exists(Path.Combine(published,"Abrir ubicación de restauración.lnk")));Assert.Contains("%APPDATA%",await File.ReadAllTextAsync(Path.Combine(published,"LEEME - Recuperación manual.txt")));
    }

    [Fact] public async Task ManualRecoveryKeepsPortableHierarchyForNestedStandardPath()
    {
        var current=CreateSave("ace","slot");var game=Guid.NewGuid();var store=new FileImmutableCloudStore(Path.Combine(root,"drive-hierarchy"),new SavePackageCodec());var request=new ManualRecoverySnapshot(game,Guid.NewGuid(),"ACE COMBAT 7",current,null,"ACE COMBAT 7","%LOCALAPPDATA%\\BANDAI NAMCO Entertainment",Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Destino: %LOCALAPPDATA%\\BANDAI NAMCO Entertainment");
        await store.PublishManualRecoveryAsync(request);var published=Path.Combine(root,"drive-hierarchy","Games",game.ToString("N"),"Recuperación manual");var target=Path.Combine(published,"LocalAppData","BANDAI NAMCO Entertainment","ACE COMBAT 7");Assert.True(Directory.Exists(target));Assert.Equal(await HashAsync(current),await HashAsync(target));Assert.True(File.Exists(Path.Combine(published,"Abrir ubicación de restauración.lnk")));
    }

    [Fact] public async Task LegacyWrappedPayloadIsMaterializedRelativeToTheCurrentProtectedSavePath()
    {
        var current=Path.Combine(root,"rdr2-current");var wrapped=Path.Combine(root,"rdr2-legacy-package","Red Dead Redemption 2");Directory.CreateDirectory(Path.Combine(current,"profile"));Directory.CreateDirectory(Path.Combine(wrapped,"profile"));await File.WriteAllTextAsync(Path.Combine(current,"profile","save.dat"),"save");await File.WriteAllTextAsync(Path.Combine(wrapped,"profile","save.dat"),"save");var game=Guid.NewGuid();var store=new FileImmutableCloudStore(Path.Combine(root,"rdr2-drive"),new SavePackageCodec());
        await store.PublishManualRecoveryAsync(new(game,Guid.NewGuid(),"Red Dead Redemption 2",Path.GetDirectoryName(wrapped)!,null,"Red Dead Redemption 2",@"%APPDATA%\.1911",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg",null,null,@"%APPDATA%\.1911\Red Dead Redemption 2",current));
        var manual=Path.Combine(root,"rdr2-drive","Games",game.ToString("N"),"Recuperación manual","Roaming",".1911","Red Dead Redemption 2");Assert.True(File.Exists(Path.Combine(manual,"profile","save.dat")));Assert.False(Directory.Exists(Path.Combine(manual,"Red Dead Redemption 2")));
    }

    [Fact] public async Task UpdateIsAtomicAndCancellationKeepsLastValidatedCopy()
    {
        var first=CreateSave("first","one");var second=CreateSave("second","two");var game=Guid.NewGuid();var store=new FileImmutableCloudStore(Path.Combine(root,"drive2"),new SavePackageCodec());ManualRecoverySnapshot Request(string source)=>new(game,Guid.NewGuid(),"Juego",source,null,"SaveFolder","%DOCUMENTS%",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"readme");await store.PublishManualRecoveryAsync(Request(first));using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.PublishManualRecoveryAsync(Request(second),cancelled.Token));var gameRoot=Path.Combine(root,"drive2","Games",game.ToString("N"));var target=Path.Combine(gameRoot,"Recuperación manual","SaveFolder");Assert.Equal(await HashAsync(first),await HashAsync(target));Assert.Empty(Directory.EnumerateDirectories(gameRoot,"*.staging-*"));
    }

    [Fact] public async Task StaleRuleIsRepairableAndCannotRunAnotherBinary()
    {
        var paths=new AppPaths(false,Path.Combine(root,"anti"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var settings=new SettingsRepository(db);var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var platform=new FakeAntiUacTaskPlatform();var service=new AntiUacService(settings,installations,platform,new FixedElevation(true));await service.SetEnabledAsync(true);var source=Environment.ProcessPath!;var game=new Game{Name="Elevado"};await games.UpsertAsync(game);var installation=new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=source};await installations.UpsertAsync(installation);var launch=new GameLaunchPreparation(true,GameLaunchErrorCode.None,"ok",source,source,null,Path.GetDirectoryName(source),Path.GetFileNameWithoutExtension(source),"trusted",false,[]);await service.ConfigureAsync(installation,launch);var changed=launch with{TrustSignature="changed"};await Assert.ThrowsAsync<InvalidOperationException>(()=>service.LaunchAsync(installation,changed));Assert.Equal(0,platform.RunCalls);
    }

    [Fact] public async Task AntiUacOffFallsBackToNormalWindowsElevationInsteadOfBlocking()
    {
        var paths=new AppPaths(false,Path.Combine(root,"normal-uac"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var sessions=new GameSessionRepository(db);var settings=new SettingsRepository(db);var platform=new FakeAntiUacTaskPlatform();var anti=new AntiUacService(settings,installations,platform,new FixedElevation(true));await anti.SetEnabledAsync(false);var runtime=new ElevationRequiredRuntime();var launcher=new GameLauncherService(games,installations,sessions,new NoShortcut(),new ExecutableInspectionService(paths),new AuditTrailService(paths,db),runtime,paths,timing:new(TimeSpan.Zero,TimeSpan.FromMilliseconds(1),TimeSpan.FromMilliseconds(1),TimeSpan.FromMilliseconds(5)),antiUac:anti);var source=Environment.ProcessPath!;var game=new Game{Name="UAC normal",ExecutablePath=source};await games.UpsertAsync(game);var installation=new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=source,WorkingDirectory=Path.GetDirectoryName(source)};await installations.UpsertAsync(installation);var preparation=await launcher.PrepareAsync(game,installation);await launcher.ConfirmAsync(installation,preparation);var result=await launcher.LaunchAsync(game,installation);Assert.True(result.Success);Assert.Equal(1,platform.UacRunCalls);Assert.False(await anti.IsEnabledAsync());await launcher.PrepareForShutdownAsync();
    }

    [Fact][Trait("Category","RealGoogleDrive")] public async Task OptionalRealDriveManualRecoveryIsVerifiedAndRemoved()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0520_REAL_MANUAL")!="1")return;var paths=new AppPaths(false);var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta la credencial de Google Drive.");using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official,TimeSpan.FromMinutes(5));var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));var game=Guid.NewGuid();GoogleDriveItem? gameFolder=null;try{var current=CreateSave("real-current","drive-real");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(new(game,Guid.NewGuid(),"_TEST v0.5.21",current,null,"SaveTest","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Recuperación sintética"));var gamesFolder=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>{{"gshType","games"}})).Single();gameFolder=(await api.ListAsync(gamesFolder.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}})).Single();var gameData=await api.ListAsync(gameFolder.Id,new Dictionary<string,string>());var saves=gameData.Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="game-saves");var manual=(await api.ListAsync(saves.Id,new Dictionary<string,string>{{"gshType","manual-recovery"}})).Single();var children=await api.ListAsync(manual.Id,new Dictionary<string,string>());Assert.Contains(children,value=>value.Name=="SaveTest");Assert.Contains(children,value=>value.Name=="LEEME - Recuperación manual.txt");Assert.Contains(children,value=>value.Name=="Abrir ubicación de restauración.lnk");}finally{var gamesFolder=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>{{"gshType","games"}})).Single();if(gameFolder is null)gameFolder=(await api.ListAsync(gamesFolder.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}})).SingleOrDefault();if(gameFolder is not null)await api.DeleteAsync(gameFolder.Id);Assert.Empty(await api.ListAsync(gamesFolder.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}}));}
    }

    private string CreateSave(string name,string content){var path=Path.Combine(root,name);Directory.CreateDirectory(Path.Combine(path,"profiles","slot1"));File.WriteAllText(Path.Combine(path,"profiles","slot1","save.dat"),content);File.WriteAllBytes(Path.Combine(path,"config.bin"),[1,2,3]);return path;}
    private static async Task<string> HashAsync(string path){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var file in Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).OrderBy(value=>Path.GetRelativePath(path,value),StringComparer.Ordinal)){hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(path,file).Replace('\\','/')+"\n"));await using var stream=File.OpenRead(file);hash.AppendData(await SHA256.HashDataAsync(stream));}return Convert.ToHexString(hash.GetHashAndReset());}
    private sealed class FixedElevation(bool value):IAntiUacElevationDetector{public bool RequiresElevation(string executable)=>value;}
    private sealed class NoShortcut:IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(new ShortcutInspectionResult(false,path,null,null,null,null,null,LaunchTargetKind.Shortcut,true,[]));}
    private sealed class ElevationRequiredRuntime:IProcessRuntime
    {
        public ProcessSnapshot Start(string executable,string? arguments,string workingDirectory)=>throw new System.ComponentModel.Win32Exception(740);
        public ProcessSnapshot? TryGet(int processId)=>new(processId,"elevated",DateTimeOffset.UtcNow,Environment.ProcessPath);
        public IReadOnlyList<ProcessSnapshot> FindCandidates(ProcessDetectionQuery query)=>[];
    }
}
