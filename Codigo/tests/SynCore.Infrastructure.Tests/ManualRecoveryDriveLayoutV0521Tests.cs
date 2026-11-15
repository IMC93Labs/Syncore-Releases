using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryDriveLayoutV0521Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0521",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task DeepManualRecoveryPathFitsDrivePropertiesAndResumesWithoutDuplicates()
    {
        var paths=new AppPaths(false,Path.Combine(root,"deep-path"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var source=Path.Combine(root,"deep-source");var previous=Path.Combine(root,"deep-previous");
        var relative="Goldberg SteamEmu Saves/2163330/leaderboard/history/gameplayscene_abandonedcity_endless_difficulty3_0.8.0_all";
        var file=Path.Combine(source,relative.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(file)!);await File.WriteAllTextAsync(file,"verified-save");
        var previousFile=Path.Combine(previous,relative.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(previousFile)!);await File.WriteAllTextAsync(previousFile,"previous-save");
        var snapshot=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",source,previous,"2163330","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-deep","pkg-previous");
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        api.LoseNextUploadResponse=true;await Assert.ThrowsAsync<HttpRequestException>(()=>store.PrepareManualRecoveryAsync(snapshot));
        store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var prepared=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(snapshot));
        store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PromoteManualRecoveryAsync(snapshot,prepared);
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-deep","pkg-previous",snapshot.PortablePath));
        var count=api.Items.Count;await store.PublishManualRecoveryAsync(snapshot);Assert.Equal(count,api.Items.Count);
        Assert.All(api.Items.SelectMany(item=>item.AppProperties),property=>Assert.True(System.Text.Encoding.UTF8.GetByteCount(property.Key)+System.Text.Encoding.UTF8.GetByteCount(property.Value)<=124,property.Key));
        var saves=Saves(api,game);var manual=Assert.Single(Children(api,saves.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.Equal("verified-save",await DriveText(api,manual.Id,"2163330/"+relative));
        Assert.Equal("previous-save",await DriveText(api,manual.Id,"Anterior/2163330/"+relative));
        Assert.StartsWith("sha256:",GoogleDriveImmutableCloudStore.ManualRelativeProperty("2163330/"+relative));
        Assert.DoesNotContain(Children(api,saves.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact] public async Task ManagedManualRecoveryFilesAndFoldersKeepIdsAcrossRefreshes()
    {
        var paths=new AppPaths(false,Path.Combine(root,"stable-managed-files"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var set=Guid.NewGuid();var first=Save("stable-files-first","A");var second=Save("stable-files-second","B");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME A","pkg-a",null));var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var rootId=manual.Id;var saveId=FolderId(api,manual.Id,"Save");var profileId=FolderId(api,manual.Id,"Save/profiles");var readmeId=FileId(api,manual.Id,"LEEME - Recuperación manual.txt");var shortcutId=FileId(api,manual.Id,"Abrir ubicación de restauración.lnk");var payloadId=FileId(api,manual.Id,"Save/profiles/slot/save.dat");
        var refresh=new ManualRecoverySnapshot(game,set,"Juego",second,first,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME B","pkg-b","pkg-a");await store.PublishManualRecoveryAsync(refresh);manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(rootId,manual.Id);Assert.Equal(saveId,FolderId(api,manual.Id,"Save"));Assert.Equal(profileId,FolderId(api,manual.Id,"Save/profiles"));Assert.Equal(readmeId,FileId(api,manual.Id,"LEEME - Recuperación manual.txt"));Assert.Equal(shortcutId,FileId(api,manual.Id,"Abrir ubicación de restauración.lnk"));Assert.Equal(payloadId,FileId(api,manual.Id,"Save/profiles/slot/save.dat"));
        var uploads=api.UploadRequests.Count;await store.PublishManualRecoveryAsync(refresh);Assert.Equal(uploads,api.UploadRequests.Count);
    }

    [Fact] public async Task SavePathMigrationRepublishesManualRecoveryWithPortableRoamingRoot()
    {
        var paths=new AppPaths(false,Path.Combine(root,"path-migration"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Save("path-migration-source","same-data");var saveSet=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\.1911",ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(saveSet);var remoteRoot=Path.Combine(root,"path-migration-drive");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));Assert.True((await engine.ProtectInitialAsync(game)).Success);
        var protectedSet=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;protectedSet.Sources.Single().OriginalPath=@"%APPDATA%\.1911\Red Dead Redemption 2";await repository.UpsertSaveSetAsync(protectedSet);await engine.RefreshManualRecoveryAsync(game);
        var manual=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Recuperación manual");Assert.True(Directory.Exists(Path.Combine(manual,"Roaming",".1911","Red Dead Redemption 2")));Assert.False(Directory.Exists(Path.Combine(manual,".1911")));Assert.False((await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("absolute")]
    [InlineData("local")]
    public async Task Completed_route_change_rebuilds_manual_tree_readme_and_shortcut_without_new_Current(string kind)
    {
        var paths=new AppPaths(false,Path.Combine(root,"route-"+kind));var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Save("route-source-"+kind,"progress");
        var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,
            Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\OldStudio\Saves",ActivePath=active,Verified=true}]};
        await repository.UpsertSaveSetAsync(set);var remoteRoot=Path.Combine(root,"route-store-"+kind);var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        Assert.True((await engine.ProtectInitialAsync(game)).Success);await engine.BackfillManualRecoveryAsync();
        var before=(await store.ReadStateAsync(game))!;
        if(kind=="public")File.Delete(Path.Combine(remoteRoot,"Games",game.ToString("N"),"Packages",before.CurrentPackageId+".gshpack"));
        var parent=kind switch
        {
            "public"=>Path.Combine(Environment.GetEnvironmentVariable("PUBLIC")??Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments))!,"Documents","Steam","RUNE"),
            "absolute"=>Path.Combine(Path.GetPathRoot(root)!,"SyntheticRecovery",game.ToString("N"),"Nested"),
            _=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SyntheticRecovery",game.ToString("N"))
        };
        var current=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;current.Sources.Single().OriginalPath=Path.Combine(parent,"2163330");await repository.UpsertSaveSetAsync(current);
        await engine.BackfillManualRecoveryAsync();
        var updated=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;Assert.False(updated.ManualRecoveryPending,updated.ManualRecoveryMessage);
        var manual=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Recuperación manual");
        var relative=kind=="public"?Path.Combine("Public","Documents","Steam","RUNE","2163330"):
            kind=="absolute"?Path.Combine("Drive_"+Path.GetPathRoot(parent)![0],"SyntheticRecovery",game.ToString("N"),"Nested","2163330"):
            Path.Combine("LocalAppData","SyntheticRecovery",game.ToString("N"),"2163330");
        Assert.True(File.Exists(Path.Combine(manual,relative,"profiles","slot","save.dat")));
        Assert.False(Directory.Exists(Path.Combine(manual,"Roaming","OldStudio","Saves")));
        var readme=await File.ReadAllTextAsync(Path.Combine(manual,"LEEME - Recuperación manual.txt"));
        Assert.Contains(kind=="public"?"%PUBLIC%":kind=="local"?"%LOCALAPPDATA%":parent,readme,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("OldStudio",readme,StringComparison.OrdinalIgnoreCase);
        var shortcut=Path.Combine(manual,"Abrir ubicación de restauración.lnk");var shellType=Type.GetTypeFromProgID("WScript.Shell",true)!;
        var shell=Activator.CreateInstance(shellType)!;var link=shellType.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,[shortcut])!;
        var argument=(string)link.GetType().InvokeMember("Arguments",System.Reflection.BindingFlags.GetProperty,null,link,null)!;
        var target=(string)link.GetType().InvokeMember("TargetPath",System.Reflection.BindingFlags.GetProperty,null,link,null)!;
        Assert.Equal("cmd.exe",Path.GetFileName(target),StringComparer.OrdinalIgnoreCase);
        Assert.Contains(kind=="public"?"%PUBLIC%":kind=="local"?"%LOCALAPPDATA%":"SyntheticRecovery",argument,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("explorer.exe",argument,StringComparison.OrdinalIgnoreCase);
        if(System.Runtime.InteropServices.Marshal.IsComObject(link))System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
        if(System.Runtime.InteropServices.Marshal.IsComObject(shell))System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        await new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db)).RefreshManualRecoveryAsync(game);
        Assert.Equal(before.CurrentCommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);
        Assert.Single(await store.ListCommitsAsync(game));
    }

    [Theory]
    [InlineData(@"C:\Users\German",@"C:\Users\Public",@"C:\Users\German\AppData\Roaming\Juego",@"%APPDATA%\Juego")]
    [InlineData(@"D:\Profiles\Alex",@"D:\Users\Public",@"D:\Profiles\Alex\AppData\Local\Juego",@"%LOCALAPPDATA%\Juego")]
    [InlineData(@"C:\Users\German",@"C:\Users\Public",@"C:\Users\German\Documents\Juego",@"%USERPROFILE%\Documents\Juego")]
    [InlineData(@"D:\Profiles\Alex",@"D:\Users\Public",@"D:\Users\Public\Documents\Steam\RUNE\2163330",@"%PUBLIC%\Documents\Steam\RUNE\2163330")]
    [InlineData(@"C:\Users\German",@"C:\Users\Public",@"E:\Standalone\Saves",@"E:\Standalone\Saves")]
    [InlineData(@"C:\Users\German",@"C:\Users\Public",@"C:\Users\Other\Documents\Juego",@"C:\Users\Other\Documents\Juego")]
    public void Recovery_path_mapping_distinguishes_users_public_and_drives(string home,string publicRoot,string source,string expected)
    {
        var roots=new ManualRecoveryDestination.Roots(Path.Combine(home,"AppData","Roaming"),Path.Combine(home,"AppData","Local"),
            Path.Combine(home,"AppData","LocalLow"),Path.Combine(home,"Documents"),home,publicRoot);
        Assert.Equal(expected,ManualRecoveryDestination.Normalize(source,roots));
        var parent=expected[..expected.LastIndexOf('\\')];var arguments=ManualRecoveryDestination.ShortcutArguments(parent);
        Assert.Contains("explorer.exe",arguments);Assert.Contains(parent,arguments);
    }

    [Theory]
    [InlineData("APPDATA",@"%APPDATA%\Juego",@"D:\Profiles\Other\AppData\Roaming")]
    [InlineData("LOCALAPPDATA",@"%LOCALAPPDATA%\Juego",@"E:\Users\Another\AppData\Local")]
    [InlineData("USERPROFILE",@"%USERPROFILE%\Documents\Juego",@"D:\Users\Other")]
    [InlineData("PUBLIC",@"%PUBLIC%\Documents\Steam\RUNE",@"E:\Users\Public")]
    public async Task Shortcut_command_resolves_destination_variables_on_another_computer(string variable,string portable,string otherRoot)
    {
        Assert.Contains(portable,ManualRecoveryDestination.ShortcutArguments(portable));
        var start=new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")!,"/d /c echo \""+portable+"\"")
        {UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        start.Environment[variable]=otherRoot;
        using var process=System.Diagnostics.Process.Start(start)!;var output=await process.StandardOutput.ReadToEndAsync();await process.WaitForExitAsync();
        Assert.Equal(0,process.ExitCode);Assert.Contains(otherRoot+portable[(variable.Length+2)..],output,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Restart_backfill_retries_after_unavailable_package_and_upgrades_legacy_layout_once()
    {
        var paths=new AppPaths(false,Path.Combine(root,"backfill-retry"));var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Save("backfill-retry-save","protected");
        await repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,
            State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\Studio\Game",ActivePath=active,Verified=true}]});
        var remoteRoot=Path.Combine(root,"backfill-retry-store");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        ResilientCloudEngine Engine()=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        Assert.True((await Engine().ProtectInitialAsync(game)).Success);await Engine().BackfillManualRecoveryAsync();var state=(await store.ReadStateAsync(game))!;
        var marker=Path.Combine(remoteRoot,"Games",game.ToString("N"),"ManualRecovery.state");var lines=await File.ReadAllLinesAsync(marker);lines[3]="2";await File.WriteAllLinesAsync(marker,lines);
        var package=(await repository.GetPackageAsync(state.CurrentPackageId!))!;var remotePackage=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Packages",state.CurrentPackageId+".gshpack");
        File.Move(package.LocalPath,package.LocalPath+".hold");File.Move(remotePackage,remotePackage+".hold");
        var restarted=Engine();await restarted.BackfillManualRecoveryAsync();
        Assert.True((await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ManualRecoveryPending);
        File.Move(package.LocalPath+".hold",package.LocalPath);File.Move(remotePackage+".hold",remotePackage);
        await restarted.BackfillManualRecoveryAsync();Assert.Equal("3",(await File.ReadAllLinesAsync(marker))[3]);
        Assert.False((await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ManualRecoveryPending);
        var stamp=File.GetLastWriteTimeUtc(marker);await restarted.BackfillManualRecoveryAsync();Assert.Equal(stamp,File.GetLastWriteTimeUtc(marker));
        Assert.Equal(state.CurrentCommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);Assert.Single(await store.ListCommitsAsync(game));
    }

    [Fact]
    public async Task Startup_backfill_regularizes_every_existing_protected_SaveSet_and_then_idles()
    {
        var paths=new AppPaths(false,Path.Combine(root,"all-existing-games"));var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var remoteRoot=Path.Combine(root,"all-existing-drive");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        ResilientCloudEngine Engine()=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        var cases=new[]{(Old:@"%APPDATA%\OldStudio\Game",New:@"%PUBLIC%\Documents\Studio\Game",Relative:Path.Combine("Public","Documents","Studio","Game")),
            (Old:@"%APPDATA%\OtherStudio\Game",New:@"%LOCALAPPDATA%\NewStudio\Game",Relative:Path.Combine("LocalAppData","NewStudio","Game"))};
        var games=new List<Guid>();
        foreach(var item in cases)
        {
            var game=Guid.NewGuid();games.Add(game);var active=Save("existing-"+game.ToString("N"),"save-"+game.ToString("N"));
            await repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,
                Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=item.Old,ActivePath=active,Verified=true}]});
            Assert.True((await Engine().ProtectInitialAsync(game)).Success);
            var saveSet=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;saveSet.Sources.Single().OriginalPath=item.New;
            saveSet.ResilientActivationVerified=false;await repository.UpsertSaveSetAsync(saveSet);
        }
        await Engine().BackfillManualRecoveryAsync();
        for(var index=0;index<games.Count;index++)
        {
            var game=games[index];var manual=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Recuperación manual");
            Assert.True(File.Exists(Path.Combine(manual,cases[index].Relative,"profiles","slot","save.dat")));
            Assert.False(Directory.Exists(Path.Combine(manual,"Roaming")));
            Assert.False((await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ManualRecoveryPending);
        }
        var markers=games.Select(game=>Path.Combine(remoteRoot,"Games",game.ToString("N"),"ManualRecovery.state")).ToArray();
        var stamps=markers.Select(File.GetLastWriteTimeUtc).ToArray();await Engine().BackfillManualRecoveryAsync();
        Assert.Equal(stamps,markers.Select(File.GetLastWriteTimeUtc).ToArray());
    }

    [Fact]
    public async Task Backfill_waits_for_a_durable_manual_recovery_operation_before_reconciling()
    {
        var paths=new AppPaths(false,Path.Combine(root,"pending-t3-journal"));var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var remoteRoot=Path.Combine(root,"pending-t3-drive");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        var game=Guid.NewGuid();var saveSetId=CloudIdentity.SaveSetId(game);var active=Save("pending-t3-save","protected");
        await repository.UpsertSaveSetAsync(new GameSaveSet{Id=saveSetId,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,
            Sources=[new SaveSource{SaveSetId=saveSetId,OriginalPath=@"%APPDATA%\Old\Game",ActivePath=active,Verified=true}]});
        ResilientCloudEngine Engine()=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        Assert.True((await Engine().ProtectInitialAsync(game)).Success);await Engine().BackfillManualRecoveryAsync();
        var saved=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;saved.Sources.Single().OriginalPath=@"%LOCALAPPDATA%\New\Game";await repository.UpsertSaveSetAsync(saved);
        var operation=new CloudSyncOperation{OperationId=Guid.NewGuid(),SaveSetId=saveSetId,GameId=game,Kind=CloudOperationKind.Upload,Stage=CloudOperationStage.Durable,
            TransactionManualRecoveryPrepared=true,TransactionManualRecoveryStageId="synthetic-stage"};
        await repository.UpsertOperationAsync(operation);var engine=Engine();await engine.BackfillManualRecoveryAsync();
        var manual=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Recuperación manual");
        Assert.True(Directory.Exists(Path.Combine(manual,"Roaming","Old","Game")));
        operation.Stage=CloudOperationStage.Completed;await repository.UpsertOperationAsync(operation);
        await engine.BackfillManualRecoveryAsync();
        Assert.True(Directory.Exists(Path.Combine(manual,"LocalAppData","New","Game")));
        Assert.False((await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Fact]
    public async Task Legacy_T3_layout_upgrades_in_place_without_reuploading_unchanged_saves()
    {
        var paths=new AppPaths(false,Path.Combine(root,"legacy-v2-upgrade"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var set=Guid.NewGuid();
        var snapshot=new ManualRecoverySnapshot(game,set,"Juego",Save("legacy-v2-content","A"),null,"Juego","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Destino %APPDATA%","pkg-a",null,null,@"%APPDATA%\Juego");
        await store.PublishManualRecoveryAsync(snapshot);var manual=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var oldProperties=new Dictionary<string,string>(manual.AppProperties){["gshRecoveryLayout"]="2"};await api.UpdateMetadataAsync(manual.Id,oldProperties);
        var uploads=api.UploadRequests.Count;var copies=api.CopyRequests.Count;api.DownloadRequests.Clear();
        Assert.True(await store.TryRepathManualRecoveryAsync(new(game,set,"Juego","Juego","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),snapshot.Readme,"pkg-a",null,snapshot.PortablePath!)));
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-a",null,snapshot.PortablePath));
        Assert.All(api.UploadRequests.Skip(uploads),request=>Assert.True(request.Name is "LEEME - Recuperación manual.txt" or "Abrir ubicación de restauración.lnk"));
        Assert.Equal(copies,api.CopyRequests.Count);Assert.Empty(api.DownloadRequests);
        var updatedUploads=api.UploadRequests.Count;await store.PublishManualRecoveryAsync(snapshot);Assert.Equal(updatedUploads,api.UploadRequests.Count);
        Assert.Equal(manual.Id,Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery").Id);
    }

    [Fact]
    public async Task Route_only_T3_uses_verified_Drive_copies_without_package_downloads()
    {
        var paths=new AppPaths(false,Path.Combine(root,"server-repath"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var set=Guid.NewGuid();
        var old=Save("server-repath-old","Goldberg");var previous=Save("server-repath-previous","Prior");
        var first=new ManualRecoverySnapshot(game,set,"Juego",old,previous,"Game",@"%APPDATA%\OldStudio",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Anterior","pkg-current","pkg-previous",null,@"%APPDATA%\OldStudio\Game");
        await store.PublishManualRecoveryAsync(first);api.DownloadRequests.Clear();api.CopyRequests.Clear();api.UploadRequests.Clear();
        var route=new ManualRecoveryRoute(game,set,"Juego","Game",@"%PUBLIC%\Documents\NewStudio",Path.Combine(Environment.GetEnvironmentVariable("PUBLIC")!,"Documents","NewStudio"),"Destino %PUBLIC%","pkg-current","pkg-previous",@"%PUBLIC%\Documents\NewStudio\Game");
        Assert.True(await store.TryRepathManualRecoveryAsync(route));
        Assert.Empty(api.DownloadRequests);Assert.NotEmpty(api.CopyRequests);
        Assert.All(api.UploadRequests,request=>Assert.True(request.Name is "LEEME - Recuperación manual.txt" or "Abrir ubicación de restauración.lnk"));
        var manual=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.Equal("Goldberg",await DriveText(api,manual.Id,"Public/Documents/NewStudio/Game/profiles/slot/save.dat"));
        Assert.Equal("Prior",await DriveText(api,manual.Id,"Anterior/Public/Documents/NewStudio/Game/profiles/slot/save.dat"));
        Assert.False(DirectoryExists(api,manual.Id,"Roaming/OldStudio/Game"));
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-current","pkg-previous",route.PortablePath));
        var copies=api.CopyRequests.Count;var uploads=api.UploadRequests.Count;
        Assert.False(await store.TryRepathManualRecoveryAsync(route));Assert.Equal(copies,api.CopyRequests.Count);Assert.Equal(uploads,api.UploadRequests.Count);
    }

    [Theory]
    [InlineData(@"%PUBLIC%\Documents\Studio",@"%APPDATA%\OldStudio",false,false)]
    [InlineData(@"%LOCALAPPDATA%\Studio",@"D:\OldSaves",false,false)]
    [InlineData(@"%PUBLIC%\Documents\Studio",@"%APPDATA%\OldStudio",true,false)]
    [InlineData(@"%PUBLIC%\Documents\Studio",@"%APPDATA%\OldStudio",false,true)]
    public async Task Completed_T3_removes_only_a_fully_recoverable_old_tree(string newParent,string oldParent,bool mismatched,bool interrupted)
    {
        var paths=new AppPaths(false,Path.Combine(root,"completed-residue-"+Guid.NewGuid().ToString("N")));
        var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var game=Guid.NewGuid();var set=Guid.NewGuid();var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var old=Save("completed-residue-old-"+Guid.NewGuid().ToString("N"),"old-save");
        var next=Save("completed-residue-new-"+Guid.NewGuid().ToString("N"),"new-save");
        var route=new ManualRecoveryRoute(game,set,"Juego","Game",newParent,root,"new","pkg-new","pkg-old",newParent+@"\Game");
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",next,old,"Game",newParent,root,"new","pkg-new","pkg-old",null,route.PortablePath));
        var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var oldBase=ManualRecoveryMaterializer.RecoveryRelativePath(oldParent,"Game").Replace('\\','/');
        var parent=manual.Id;var relative="";
        foreach(var part in oldBase.Split('/'))
        {
            relative=relative.Length==0?part:relative+"/"+part;
            parent=(await api.CreateFolderAsync(parent,part,new Dictionary<string,string>{{"gshType","manual-recovery-folder"},{"gshGame",game.ToString("N")},{"gshRelative",GoogleDriveImmutableCloudStore.ManualRelativeProperty(relative)}})).Id;
        }
        var rootData=Path.Combine(root,"residue-root-"+Guid.NewGuid().ToString("N"));await File.WriteAllBytesAsync(rootData,await File.ReadAllBytesAsync(Path.Combine(old,"root.bin")));
        await api.UploadAsync(new(Guid.NewGuid(),parent,"root.bin",rootData,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative",GoogleDriveImmutableCloudStore.ManualRelativeProperty(oldBase+"/root.bin")},{"gshSha256",Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(rootData)))}}));
        var data=Path.Combine(root,"residue-"+Guid.NewGuid().ToString("N"));await File.WriteAllTextAsync(data,mismatched?"different-save":"old-save");
        var fileRelative=oldBase+"/profiles/slot/save.dat";
        foreach(var part in new[]{"profiles","slot"})
        {
            relative+="/"+part;
            parent=(await api.CreateFolderAsync(parent,part,new Dictionary<string,string>{{"gshType","manual-recovery-folder"},{"gshGame",game.ToString("N")},{"gshRelative",GoogleDriveImmutableCloudStore.ManualRelativeProperty(relative)}})).Id;
        }
        await api.UploadAsync(new(Guid.NewGuid(),parent,"save.dat",data,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative",GoogleDriveImmutableCloudStore.ManualRelativeProperty(fileRelative)},{"gshSha256",Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(data)))}}));
        var oldProps=new Dictionary<string,string>(manual.AppProperties);oldProps.Remove("gshCleanLayoutVersion");await api.UpdateMetadataAsync(manual.Id,oldProps);
        Assert.False(await store.IsManualRecoveryCurrentAsync(game,"pkg-new","pkg-old",route.PortablePath));
        var uploads=api.UploadRequests.Count;var copies=api.CopyRequests.Count;
        if(mismatched)
        {
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.TryRepathManualRecoveryAsync(route));
            Assert.True(DirectoryExists(api,manual.Id,oldBase));
        }
        else
        {
            if(interrupted)
            {
                api.FailDeleteNumber=2;
                await Assert.ThrowsAsync<HttpRequestException>(()=>store.TryRepathManualRecoveryAsync(route));
                Assert.True(DirectoryExists(api,manual.Id,oldBase));
            }
            Assert.True(await store.TryRepathManualRecoveryAsync(route));
            Assert.False(DirectoryExists(api,manual.Id,oldBase));
            Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-new","pkg-old",route.PortablePath));
            Assert.False(await store.TryRepathManualRecoveryAsync(route));
        }
        Assert.Equal(uploads,api.UploadRequests.Count);Assert.Equal(copies,api.CopyRequests.Count);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task Completed_manual_recovery_reconciles_only_verified_staging_once(bool changedContent,bool interrupted)
    {
        var paths=new AppPaths(false,Path.Combine(root,"completed-stage-"+Guid.NewGuid().ToString("N")));
        var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var game=Guid.NewGuid();var set=Guid.NewGuid();var source=Save("completed-stage-source-"+Guid.NewGuid().ToString("N"),"save");
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var route=new ManualRecoveryRoute(game,set,"Juego","Game","%APPDATA%",root,"LEEME","pkg-a",null,@"%APPDATA%\Game");
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",source,null,"Game","%APPDATA%",root,"LEEME","pkg-a",null,null,route.PortablePath));
        var saves=Saves(api,game);var stage=await api.CreateFolderAsync(saves.Id,".Recuperación manual preparando",new Dictionary<string,string>{{"gshType","manual-recovery-staging"},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshOperation","legacy"}});
        var original=Path.Combine(source,"profiles","slot","save.dat");var staged=Path.Combine(root,"stage-content-"+Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(staged,changedContent?"altered":"save");
        await api.UploadAsync(new(Guid.NewGuid(),stage.Id,"save.dat",staged,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative","Game/profiles/slot/save.dat"},{"gshSha256",Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(original)))}}));
        Assert.False(await store.IsManualRecoveryCurrentAsync(game,"pkg-a",null,route.PortablePath));
        var uploads=api.UploadRequests.Count;var copies=api.CopyRequests.Count;
        if(changedContent)
        {
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.TryRepathManualRecoveryAsync(route));
            Assert.Contains(Children(api,saves.Id),item=>item.Id==stage.Id);
        }
        else
        {
            if(interrupted)
            {
                api.FailDeleteNumber=2;
                await Assert.ThrowsAsync<HttpRequestException>(()=>store.TryRepathManualRecoveryAsync(route));
                Assert.Contains(Children(api,saves.Id),item=>item.Id==stage.Id);
            }
            Assert.True(await store.TryRepathManualRecoveryAsync(route));
            Assert.DoesNotContain(Children(api,saves.Id),item=>item.Id==stage.Id);
            Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-a",null,route.PortablePath));
            Assert.False(await store.TryRepathManualRecoveryAsync(route));
        }
        Assert.Equal(uploads,api.UploadRequests.Count);Assert.Equal(copies,api.CopyRequests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_route_only_T3_resumes_its_verified_staging(bool duringPromotion)
    {
        var paths=new AppPaths(false,Path.Combine(root,"server-repath-resume"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var set=Guid.NewGuid();
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",Save("resume-old","A"),null,"Game","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"old","pkg-a",null,null,@"%APPDATA%\Game"));
        var route=new ManualRecoveryRoute(game,set,"Juego","Game",@"%PUBLIC%\Documents\Studio",Path.Combine(Environment.GetEnvironmentVariable("PUBLIC")!,"Documents","Studio"),"new","pkg-a",null,@"%PUBLIC%\Documents\Studio\Game");
        api.DownloadRequests.Clear();if(duringPromotion)api.FailNextMove();else api.FailMutationNumber=4;
        await Assert.ThrowsAsync<HttpRequestException>(()=>store.TryRepathManualRecoveryAsync(route));
        var manual=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.Equal("A",await DriveText(api,manual.Id,"Game/profiles/slot/save.dat"));
        api.DownloadRequests.Clear();
        Assert.True(await store.TryRepathManualRecoveryAsync(route));Assert.Empty(api.DownloadRequests);
        manual=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.Equal("A",await DriveText(api,manual.Id,"Public/Documents/Studio/Game/profiles/slot/save.dat"));
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-a",null,route.PortablePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T3_route_change_keeps_old_payload_under_Anterior_and_removes_verified_old_tree(bool unexpectedOldData)
    {
        var paths=new AppPaths(false,Path.Combine(root,"t3-route"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var game=Guid.NewGuid();var set=Guid.NewGuid();var old=Save("t3-old","Goldberg");var next=Save("t3-new","RUNE");
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",old,null,"2163330",@"%APPDATA%\Goldberg SteamEmu Saves",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Destino Goldberg","pkg-old",null,null,@"%APPDATA%\Goldberg SteamEmu Saves\2163330"));
        if(unexpectedOldData)
        {
            var manualBefore=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
            var folder=FolderId(api,manualBefore.Id,"Roaming/Goldberg SteamEmu Saves/2163330");var extra=Path.Combine(root,"unexpected-old.dat");await File.WriteAllTextAsync(extra,"unprotected-extra");
            await api.UploadAsync(new(Guid.NewGuid(),folder,"unexpected-old.dat",extra,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative","Roaming/Goldberg SteamEmu Saves/2163330/unexpected-old.dat"},{"gshSha256",Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(extra)))}}));
        }
        var publicRoot=Environment.GetEnvironmentVariable("PUBLIC")??Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments))!;
        var parent=Path.Combine(publicRoot,"Documents","Steam","RUNE");
        var updated=new ManualRecoverySnapshot(game,set,"Juego",next,old,"2163330",@"%PUBLIC%\Documents\Steam\RUNE",parent,"Destino "+parent,"pkg-new","pkg-old",null,@"%PUBLIC%\Documents\Steam\RUNE\2163330");
        if(unexpectedOldData)
        {
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.PublishManualRecoveryAsync(updated));
            var preserved=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
            Assert.True(DirectoryExists(api,preserved.Id,"Roaming/Goldberg SteamEmu Saves/2163330"));
            return;
        }
        await store.PublishManualRecoveryAsync(updated);
        var itemCountBeforeRouteRead=api.Items.Count;
        Assert.Equal(updated.PortablePath,await store.ReadManualRecoveryPortablePathAsync(game,set,"pkg-new"));
        Assert.Null(await store.ReadManualRecoveryPortablePathAsync(game,set,"pkg-old"));
        Assert.Equal(itemCountBeforeRouteRead,api.Items.Count);
        var manual=Children(api,Saves(api,game).Id).Single(item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.False(DirectoryExists(api,manual.Id,"Roaming/Goldberg SteamEmu Saves/2163330"));
        Assert.Equal("RUNE",await DriveText(api,manual.Id,"Public/Documents/Steam/RUNE/2163330/profiles/slot/save.dat"));
        Assert.Equal("Goldberg",await DriveText(api,manual.Id,"Anterior/Public/Documents/Steam/RUNE/2163330/profiles/slot/save.dat"));
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-new","pkg-old",updated.PortablePath));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task T3_preserves_unique_older_Anterior_files_outside_the_protected_SaveSet(bool corruptHistory,bool interrupted)
    {
        var paths=new AppPaths(false,Path.Combine(root,"partial-import-"+Guid.NewGuid().ToString("N")));
        var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var set=Guid.NewGuid();
        var protectedOld=Path.Combine(root,"protected-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(protectedOld);
        await File.WriteAllTextAsync(Path.Combine(protectedOld,"save.dat"),"shared-protected-save");
        var historical=Path.Combine(root,"historical-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(historical,"Wrapper","Game"));
        Directory.CreateDirectory(Path.Combine(historical,"Wrapper","settings"));
        await File.WriteAllTextAsync(Path.Combine(historical,"Wrapper","Game","save.dat"),"shared-protected-save");
        await File.WriteAllTextAsync(Path.Combine(historical,"Wrapper","settings","user-id.txt"),"historical-only-id");
        var oldParent=@"%APPDATA%\OldStudio";var oldBase="Roaming/OldStudio/Game";
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",protectedOld,historical,"Game",oldParent,root,"old","pkg-old","pkg-import",null,oldParent+@"\Game"));
        var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var historicalRelative="Anterior/"+oldBase+"/Wrapper/settings/user-id.txt";
        var historyId=FileId(api,manual.Id,historicalRelative);
        if(corruptHistory)await api.UpdateContentAsync(historyId,System.Text.Encoding.UTF8.GetBytes("changed-after-verification"),"application/octet-stream",null);
        var next=Path.Combine(root,"next-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(next);
        await File.WriteAllTextAsync(Path.Combine(next,"save.dat"),"new-distribution");
        var newParent=@"%PUBLIC%\Documents\Studio";
        var updated=new ManualRecoverySnapshot(game,set,"Juego",next,protectedOld,"Game",newParent,root,"new","pkg-new","pkg-old",null,newParent+@"\Game");
        if(corruptHistory)
        {
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.PublishManualRecoveryAsync(updated));
            Assert.True(DirectoryExists(api,manual.Id,oldBase));
            Assert.Contains(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
            return;
        }
        if(interrupted)
        {
            api.FailDeleteNumber=2;
            await Assert.ThrowsAsync<HttpRequestException>(()=>store.PublishManualRecoveryAsync(updated));
            Assert.Equal("historical-only-id",await DriveText(api,manual.Id,historicalRelative));
        }
        await store.PublishManualRecoveryAsync(updated);
        Assert.Equal("historical-only-id",await DriveText(api,manual.Id,historicalRelative));
        Assert.Equal(historyId,FileId(api,manual.Id,historicalRelative));
        Assert.Equal("shared-protected-save",await DriveText(api,manual.Id,"Anterior/Public/Documents/Studio/Game/save.dat"));
        Assert.Equal("new-distribution",await DriveText(api,manual.Id,"Public/Documents/Studio/Game/save.dat"));
        Assert.False(DirectoryExists(api,manual.Id,oldBase));
        Assert.DoesNotContain(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
        Assert.True(await store.IsManualRecoveryCurrentAsync(game,"pkg-new","pkg-old",updated.PortablePath));
        var uploads=api.UploadRequests.Count;var copies=api.CopyRequests.Count;
        await store.PublishManualRecoveryAsync(updated);
        Assert.Equal(uploads,api.UploadRequests.Count);Assert.Equal(copies,api.CopyRequests.Count);
    }

    [Fact] public async Task ExactIncrementalLayoutReusesTheFirstVerifiedRemoteWalk()
    {
        var paths=new AppPaths(false,Path.Combine(root,"exact-layout-verification"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var set=Guid.NewGuid();var first=Save("exact-layout-first","A");var second=Save("exact-layout-second","B");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null));var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");api.ListRequests.Clear();
        await store.PublishManualRecoveryAsync(new(game,set,"Juego",second,first,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a"));
        // Preparation derives layout, files and folders from one operation-scoped inventory.
        // Promotion re-reads history before moving files, then reconciles and verifies the result.
        Assert.Equal(4,api.ListRequests.Count(id=>id==manual.Id));
    }

    [Fact] public async Task PreparationBuildsOneOperationScopedInventoryOfTheCurrentTree()
    {
        var paths=new AppPaths(false,Path.Combine(root,"operation-inventory"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var set=Guid.NewGuid();var first=Save("operation-inventory-first","A");var second=Save("operation-inventory-second","B");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var a=new ManualRecoverySnapshot(game,set,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null);
        await store.PublishManualRecoveryAsync(a);var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");api.ListRequests.Clear();var b=a with{CurrentSource=second,PreviousSource=first,CurrentPackageId="pkg-b",PreviousPackageId="pkg-a"};
        var prepared=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(b));
        Assert.Equal(0,api.ListRequests.Count(id=>id==manual.Id));Assert.Equal(1,api.ListRequests.Count(id=>id is null));
        await store.AbortManualRecoveryPreparationAsync(b,prepared);
    }

    [Fact] public async Task GoogleProviderCreatesVisibleSiblingAndReplacesCurrentPreviousWithoutDuplicates()
    {
        var paths=new AppPaths(false,Path.Combine(root,"data"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id,Scopes=[GoogleOAuthService.DriveFileScope]});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("first","A");var second=Save("second","B");
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",first,null,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME", "pkg-a",null));var saves=Saves(api,game);Assert.Equal(new[]{"Conflictos","Datos","Estado","Recuperación manual"},Children(api,saves.Id).Select(value=>value.Name).Order().ToArray());var manual=Children(api,saves.Id).Single(value=>value.Name=="Recuperación manual");var manualId=manual.Id;Assert.Contains(Children(api,manual.Id),value=>value.Name==".1911");var readme=Children(api,manual.Id).Single(value=>value.Name=="LEEME - Recuperación manual.txt");var readmeId=readme.Id;var openLocationId=Children(api,manual.Id).Single(value=>value.Name=="Abrir ubicación de restauración.lnk").Id;
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",second,first,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME 2","pkg-b","pkg-a"));manual=Children(api,saves.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(manualId,manual.Id);readme=Children(api,manual.Id).Single(value=>value.Name=="LEEME - Recuperación manual.txt");Assert.Equal(readmeId,readme.Id);Assert.Equal(openLocationId,Children(api,manual.Id).Single(value=>value.Name=="Abrir ubicación de restauración.lnk").Id);Assert.Equal("LEEME 2",System.Text.Encoding.UTF8.GetString(await api.DownloadAsync(readme.Id)));Assert.Single(Children(api,manual.Id),value=>value.Name=="LEEME - Recuperación manual.txt");Assert.Equal("pkg-b",manual.AppProperties["gshCurrentPackage"]);Assert.Equal("pkg-a",manual.AppProperties["gshPreviousPackage"]);var main=Children(api,manual.Id).Single(value=>value.Name==".1911");var prior=Children(api,Children(api,manual.Id).Single(value=>value.Name=="Anterior").Id).Single(value=>value.Name==".1911");Assert.Equal("B",await DriveText(api,main.Id,"profiles/slot/save.dat"));Assert.Equal("A",await DriveText(api,prior.Id,"profiles/slot/save.dat"));var count=api.Items.Count;await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",second,first,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME 2","pkg-b","pkg-a"));Assert.Equal(count,api.Items.Count);Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
    }

    [Fact] public async Task LegacyManualRecoveryWithMatchingPayloadButWrongPortableTreeIsRebuiltInPlace()
    {
        var paths=new AppPaths(false,Path.Combine(root,"legacy-layout"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var legacy=Path.Combine(root,"legacy-layout-source");var protectedRoot=Path.Combine(root,"legacy-layout-protected");Directory.CreateDirectory(Path.Combine(legacy,"Red Dead Redemption 2","profile"));Directory.CreateDirectory(Path.Combine(protectedRoot,"profile"));await File.WriteAllTextAsync(Path.Combine(legacy,"Red Dead Redemption 2","profile","save.dat"),"same");await File.WriteAllTextAsync(Path.Combine(protectedRoot,"profile","save.dat"),"same");
        var oldSnapshot=new ManualRecoverySnapshot(game,saveSet,"Juego",legacy,null,"Red Dead Redemption 2",@"%APPDATA%\.1911",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,null,@"%APPDATA%\.1911\Red Dead Redemption 2");await store.PublishManualRecoveryAsync(oldSnapshot);var saves=Saves(api,game);var manual=Children(api,saves.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var manualId=manual.Id;Assert.True(DirectoryExists(api,manual.Id,"Roaming/.1911/Red Dead Redemption 2/Red Dead Redemption 2/profile"));
        var corrected=oldSnapshot with{CurrentSource=protectedRoot,VerifiedPayloadRoot=protectedRoot};await store.PublishManualRecoveryAsync(corrected);manual=Children(api,saves.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(manualId,manual.Id);Assert.True(DirectoryExists(api,manual.Id,"Roaming/.1911/Red Dead Redemption 2/profile"));Assert.False(DirectoryExists(api,manual.Id,"Roaming/.1911/Red Dead Redemption 2/Red Dead Redemption 2"));Assert.Equal("3",manual.AppProperties["gshRecoveryLayout"]);Assert.False(string.IsNullOrWhiteSpace(manual.AppProperties["gshRecoveryLayoutFingerprint"]));Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact] public async Task RecursivePromotionPreservesExistingFolderIdsAndOnlyCreatesNewMigrationSegments()
    {
        var paths=new AppPaths(false,Path.Combine(root,"recursive-ids"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("recursive-first","A");var second=Save("recursive-second","B");
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego",first,null,".1911",@"%APPDATA%\Cloud",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,null,@"%APPDATA%\Cloud\.1911"));var saves=Saves(api,game);var manual=Children(api,saves.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var manualId=manual.Id;var roamingId=FolderId(api,manual.Id,"Roaming");var cloudId=FolderId(api,manual.Id,"Roaming/Cloud");var parentId=FolderId(api,manual.Id,"Roaming/Cloud/.1911");
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego",second,null,"Red Dead Redemption 2",@"%APPDATA%\Cloud\.1911",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b",null,null,@"%APPDATA%\Cloud\.1911\Red Dead Redemption 2",second));manual=Children(api,saves.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(manualId,manual.Id);Assert.Equal(roamingId,FolderId(api,manual.Id,"Roaming"));Assert.Equal(cloudId,FolderId(api,manual.Id,"Roaming/Cloud"));Assert.Equal(parentId,FolderId(api,manual.Id,"Roaming/Cloud/.1911"));var gameFolderId=FolderId(api,manual.Id,"Roaming/Cloud/.1911/Red Dead Redemption 2");var profileId=FolderId(api,manual.Id,"Roaming/Cloud/.1911/Red Dead Redemption 2/profiles");
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego",second,null,"Red Dead Redemption 2",@"%APPDATA%\Cloud\.1911",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b",null,null,@"%APPDATA%\Cloud\.1911\Red Dead Redemption 2",second));Assert.Equal(manualId,manual.Id);Assert.Equal(roamingId,FolderId(api,manual.Id,"Roaming"));Assert.Equal(cloudId,FolderId(api,manual.Id,"Roaming/Cloud"));Assert.Equal(parentId,FolderId(api,manual.Id,"Roaming/Cloud/.1911"));Assert.Equal(gameFolderId,FolderId(api,manual.Id,"Roaming/Cloud/.1911/Red Dead Redemption 2"));Assert.Equal(profileId,FolderId(api,manual.Id,"Roaming/Cloud/.1911/Red Dead Redemption 2/profiles"));
    }

    [Fact] public async Task TwoEquivalentManualFoldersWithContentArePreservedAsAConflict()
    {
        var paths=new AppPaths(false,Path.Combine(root,"recursive-conflict"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("recursive-conflict-first","A");var second=Save("recursive-conflict-second","B");var initial=new ManualRecoverySnapshot(game,saveSet,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null);await store.PublishManualRecoveryAsync(initial);var manual=Children(api,Saves(api,game).Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var duplicate=await api.CreateFolderAsync(manual.Id,"Save duplicate",new Dictionary<string,string>{{"gshType","manual-recovery-folder"},{"gshGame",game.ToString("N")},{"gshRelative","Save"}});var foreign=Path.Combine(root,"recursive-conflict.bin");await File.WriteAllTextAsync(foreign,"different");await api.UploadAsync(new(Guid.NewGuid(),duplicate.Id,"different.bin",foreign,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative","Save/different.bin"},{"gshSha256","DIFFERENT"}}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.PublishManualRecoveryAsync(initial with{CurrentSource=second,CurrentPackageId="pkg-b"}));Assert.Contains(duplicate.Id,api.Items.Select(item=>item.Id));
    }

    [Fact] public async Task EmptyEquivalentFolderIsRemovedWithoutReplacingTheCanonicalFolder()
    {
        var paths=new AppPaths(false,Path.Combine(root,"recursive-empty-duplicate"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("recursive-empty-first","A");var second=Save("recursive-empty-second","B");var initial=new ManualRecoverySnapshot(game,saveSet,"Juego",first,null,"Save",@"%APPDATA%\Cloud",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,null,@"%APPDATA%\Cloud\Save");await store.PublishManualRecoveryAsync(initial);var manual=Children(api,Saves(api,game).Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var roaming=Children(api,manual.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshRelative")=="Roaming");var duplicate=await api.CreateFolderAsync(manual.Id,"Roaming duplicate",new Dictionary<string,string>{{"gshType","manual-recovery-folder"},{"gshGame",game.ToString("N")},{"gshRelative","Roaming"}});
        await store.PublishManualRecoveryAsync(initial with{CurrentSource=second,CurrentPackageId="pkg-b"});Assert.Equal(roaming.Id,FolderId(api,manual.Id,"Roaming"));Assert.DoesNotContain(duplicate.Id,api.Items.Select(item=>item.Id));Assert.Single(Children(api,manual.Id),value=>value.AppProperties.GetValueOrDefault("gshRelative")=="Roaming");
    }

    [Fact] public async Task MultiFileManualRecoveryUsesStableDistinctUploadOperationIdsAcrossRetries()
    {
        var paths=new AppPaths(false,Path.Combine(root,"operation-ids"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id,Scopes=[GoogleOAuthService.DriveFileScope]});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var source=Save("operation-id-source","P");var snapshot=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",source,null,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-operation",null);
        await new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths).PublishManualRecoveryAsync(snapshot);
        var uploads=api.UploadRequests.Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file").ToArray();Assert.True(uploads.Length>1);Assert.Equal(uploads.Length,uploads.Select(value=>value.OperationId).Distinct().Count());var first=uploads.Select(value=>(value.AppProperties["gshRelative"],value.OperationId)).OrderBy(value=>value.Item1,StringComparer.Ordinal).ToArray();var itemCount=api.Items.Count;
        await new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths).PublishManualRecoveryAsync(snapshot);
        Assert.Equal(itemCount,api.Items.Count);var retried=api.UploadRequests.Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file").Select(value=>(value.AppProperties["gshRelative"],value.OperationId)).OrderBy(value=>value.Item1,StringComparer.Ordinal).ToArray();Assert.Equal(first,retried);
    }

    [Fact] public async Task ChangedManualRecoveryUploadsOnlyChangedFilesAndReusesVerifiedRemoteContent()
    {
        var paths=new AppPaths(false,Path.Combine(root,"incremental"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Path.Combine(root,"incremental-first");var second=Path.Combine(root,"incremental-second");Directory.CreateDirectory(first);Directory.CreateDirectory(second);await File.WriteAllTextAsync(Path.Combine(first,"changed.sav"),"A");await File.WriteAllTextAsync(Path.Combine(first,"stable.sav"),"same");await File.WriteAllTextAsync(Path.Combine(second,"changed.sav"),"B");await File.WriteAllTextAsync(Path.Combine(second,"stable.sav"),"same");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var transfer=Guid.NewGuid();await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,transfer));var initialChanged=api.UploadRequests.Single(value=>value.AppProperties.GetValueOrDefault("gshRelative")=="Save/changed.sav").OperationId;var before=api.UploadRequests.Count;var copiesBefore=api.CopyRequests.Count;
        var changedSnapshot=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",second,first,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a",transfer);await store.PublishManualRecoveryAsync(changedSnapshot);var uploads=api.UploadRequests.Skip(before).Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file").ToArray();var changed=Assert.Single(uploads,value=>value.AppProperties.GetValueOrDefault("gshRelative")=="Save/changed.sav");Assert.NotEqual(initialChanged,changed.OperationId);Assert.Equal(transfer.ToString("D"),changed.AppProperties["gshTransferOperation"]);Assert.DoesNotContain(uploads,value=>value.AppProperties.GetValueOrDefault("gshRelative")=="Save/stable.sav");var copies=api.CopyRequests.Skip(copiesBefore).ToArray();Assert.DoesNotContain(copies,value=>value.Properties.GetValueOrDefault("gshRelative")=="Save/stable.sav");Assert.Contains(copies,value=>value.Properties.GetValueOrDefault("gshRelative")=="Anterior/Save/stable.sav");var after=api.UploadRequests.Count;await store.PublishManualRecoveryAsync(changedSnapshot);Assert.Equal(after,api.UploadRequests.Count);
    }

    [Fact] public async Task SmallSaveDeltaTransfersOnlyChangedBytesAndDoesNotRedownloadVerifiedManualTree()
    {
        var paths=new AppPaths(false,Path.Combine(root,"small-delta"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Path.Combine(root,"small-delta-a");var second=Path.Combine(root,"small-delta-b");Directory.CreateDirectory(first);Directory.CreateDirectory(second);
        for(var index=0;index<24;index++){var name=$"slot-{index:D2}.sav";await File.WriteAllTextAsync(Path.Combine(first,name),"stable-"+index);await File.WriteAllTextAsync(Path.Combine(second,name),index is 3 or 17?"changed-"+index:"stable-"+index);}var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null));var uploadStart=api.UploadRequests.Count;var copyStart=api.CopyRequests.Count;api.DownloadRequests.Clear();var started=System.Diagnostics.Stopwatch.StartNew();await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",second,first,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a"));started.Stop();var uploads=api.UploadRequests.Skip(uploadStart).Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file"&&value.AppProperties.GetValueOrDefault("gshRelative")!.StartsWith("Save/",StringComparison.OrdinalIgnoreCase)).ToArray();var uploadedBytes=uploads.Sum(value=>new FileInfo(Path.Combine(second,Path.GetFileName(value.AppProperties["gshRelative"]))).Length);var changedBytes=new[]{3,17}.Sum(index=>new FileInfo(Path.Combine(second,$"slot-{index:D2}.sav")).Length);
        var allUploads=api.UploadRequests.Skip(uploadStart).Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file").ToArray();var copies=api.CopyRequests.Skip(copyStart).ToArray();Assert.Equal(2,uploads.Length);Assert.Equal(changedBytes,uploadedBytes);Assert.Equal(allUploads.Length,api.DownloadRequests.Count);Assert.Equal(24,copies.Length);Assert.All(copies,value=>Assert.StartsWith("Anterior/Save/",value.Properties["gshRelative"],StringComparison.OrdinalIgnoreCase));Assert.True(started.Elapsed<TimeSpan.FromSeconds(3),$"La delta sintética tardó {started.Elapsed}.");
    }

    [Fact] public async Task EstablishedPreviousTreeRotatesAnteriorUsingOnlyThePToADelta()
    {
        var paths=new AppPaths(false,Path.Combine(root,"previous-delta"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var p=Path.Combine(root,"previous-delta-p");var a=Path.Combine(root,"previous-delta-a");var b=Path.Combine(root,"previous-delta-b");Directory.CreateDirectory(p);Directory.CreateDirectory(a);Directory.CreateDirectory(b);
        for(var index=0;index<24;index++){var name=$"slot-{index:D2}.sav";var pValue="P-"+index;var aValue=index is 3 or 17?"A-"+index:pValue;var bValue=index is 5 or 19?"B-"+index:aValue;await File.WriteAllTextAsync(Path.Combine(p,name),pValue);await File.WriteAllTextAsync(Path.Combine(a,name),aValue);await File.WriteAllTextAsync(Path.Combine(b,name),bValue);}var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var snapshotP=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",p,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-p",null);var snapshotA=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",a,p,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a","pkg-p");await store.PublishManualRecoveryAsync(snapshotP);await store.PublishManualRecoveryAsync(snapshotA);
        var manual=Assert.Single(Children(api,Saves(api,game).Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var anteriorIds=Enumerable.Range(0,24).ToDictionary(index=>index, index=>FileId(api,manual.Id,$"Anterior/Save/slot-{index:D2}.sav"));var uploadStart=api.UploadRequests.Count;var copyStart=api.CopyRequests.Count;api.DownloadRequests.Clear();var started=System.Diagnostics.Stopwatch.StartNew();var snapshotB=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",b,a,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a");await store.PublishManualRecoveryAsync(snapshotB);started.Stop();
        var uploads=api.UploadRequests.Skip(uploadStart).Where(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file").ToArray();var copies=api.CopyRequests.Skip(copyStart).ToArray();Assert.Equal(new[]{"Save/slot-05.sav","Save/slot-19.sav"},uploads.Select(value=>value.AppProperties["gshRelative"]).Order().ToArray());Assert.Equal(new[]{"Anterior/Save/slot-03.sav","Anterior/Save/slot-17.sav"},copies.Select(value=>value.Properties["gshRelative"]).Order().ToArray());Assert.Equal(2,api.DownloadRequests.Count);Assert.True(started.Elapsed<TimeSpan.FromSeconds(3),$"La rotación incremental tardó {started.Elapsed}.");foreach(var index in Enumerable.Range(0,24))Assert.Equal(anteriorIds[index],FileId(api,manual.Id,$"Anterior/Save/slot-{index:D2}.sav"));var requestCount=api.UploadRequests.Count+api.CopyRequests.Count+api.DownloadRequests.Count;await store.PublishManualRecoveryAsync(snapshotB);Assert.Equal(requestCount,api.UploadRequests.Count+api.CopyRequests.Count+api.DownloadRequests.Count);
    }

    [Fact] public async Task RetryReusesAlreadyConfirmedStagingFilesAfterTransientFailure()
    {
        var paths=new AppPaths(false,Path.Combine(root,"retry"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("retry-first","A");var second=Save("retry-second","B");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego sintético",first,null,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null));api.LoseNextUploadResponse=true;var request=new ManualRecoverySnapshot(game,saveSet,"Juego sintético",second,first,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a");await Assert.ThrowsAsync<HttpRequestException>(()=>store.PublishManualRecoveryAsync(request));var afterFailure=api.UploadRequests.Count;var confirmed=api.UploadRequests[^1].AppProperties["gshRelative"];await store.PublishManualRecoveryAsync(request);Assert.DoesNotContain(api.UploadRequests.Skip(afterFailure),value=>value.AppProperties.GetValueOrDefault("gshRelative")==confirmed);var saves=Saves(api,game);Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact] public async Task CompletedManualRecoveryRemovesLegacyRedundantStaging()
    {
        var paths=new AppPaths(false,Path.Combine(root,"legacy-staging"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var rootItem=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=rootItem.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var source=Save("legacy-stage-source","A");var snapshot=new ManualRecoverySnapshot(game,saveSet,"Juego",source,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null);var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(snapshot);var saves=Saves(api,game);var stage=await api.CreateFolderAsync(saves.Id,".Recuperación manual preparando",new Dictionary<string,string>{{"gshType","manual-recovery-staging"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.ToString("N")},{"gshSchema","12"},{"gshOperation","legacy"}});var file=Path.Combine(source,"profiles","slot","save.dat");var hash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));await api.UploadAsync(new(Guid.NewGuid(),stage.Id,"save.dat",file,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative","Save/profiles/slot/save.dat"},{"gshSha256",hash}}));
        await store.PublishManualRecoveryAsync(snapshot);Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
    }

    [Fact] public async Task EmptyPreparingStageFromSameDeviceIsAbandonedIntentAndDoesNotBlockNextRevision()
    {
        var paths=new AppPaths(false,Path.Combine(root,"empty-preparing-stage"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var rootItem=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=rootItem.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("empty-stage-first","A");var second=Save("empty-stage-second","B");var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,null,@"%APPDATA%\Save",null,"base-a","hash-a"));var saves=Saves(api,game);
        var abandoned=await api.CreateFolderAsync(saves.Id,".Recuperación manual preparando",new Dictionary<string,string>{{"gshType","manual-recovery-staging"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.ToString("N")},{"gshSchema","12"},{"gshManagedBy","GameSyncHub"},{"gshLogicalType","ManualRecoveryStaging"},{"gshRevision",Guid.NewGuid().ToString("N")},{"gshOperation",Guid.NewGuid().ToString("N")},{"gshStageState","Preparing"},{"gshDevice",paths.CurrentDeviceId.ToString("N")},{"gshCandidatePackage","pkg-interrupted"}});Assert.Empty(Children(api,abandoned.Id));
        await store.PublishManualRecoveryAsync(new(game,saveSet,"Juego",second,first,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-b","pkg-a",null,@"%APPDATA%\Save",null,"base-a","hash-b"));Assert.DoesNotContain(api.Items,value=>value.Id==abandoned.Id);Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");var current=Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal("pkg-b",current.AppProperties["gshCurrentPackage"]);
    }

    [Fact] public async Task AmbiguousLegacyStagingIsPreservedAndBlocksNewPromotion()
    {
        var paths=new AppPaths(false,Path.Combine(root,"ambiguous-staging"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var rootItem=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=rootItem.Id});var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var source=Save("ambiguous-stage-source","A");var snapshot=new ManualRecoverySnapshot(game,saveSet,"Juego",source,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null);var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(snapshot);var saves=Saves(api,game);var stage=await api.CreateFolderAsync(saves.Id,".Recuperación manual preparando",new Dictionary<string,string>{{"gshType","manual-recovery-staging"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.ToString("N")},{"gshSchema","12"},{"gshOperation","legacy-other"}});var file=Path.Combine(source,"profiles","slot","save.dat");await api.UploadAsync(new(Guid.NewGuid(),stage.Id,"unknown.sav",file,"application/octet-stream",new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",game.ToString("N")},{"gshRelative","Save/unknown.sav"},{"gshSha256","UNRELATED"}}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.PublishManualRecoveryAsync(snapshot));Assert.Contains(stage.Id,api.Items.Select(value=>value.Id));
    }

    [Fact] public async Task ConcurrentSameRevisionCreatesOneCanonicalManualRecovery()
    {
        var paths=new AppPaths(false,Path.Combine(root,"concurrent-staging"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var rootItem=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=rootItem.Id});var game=Guid.NewGuid();var source=Save("concurrent-stage-source","A");var snapshot=new ManualRecoverySnapshot(game,Guid.NewGuid(),"Juego",source,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null);var first=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var second=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        await Task.WhenAll(first.PublishManualRecoveryAsync(snapshot),second.PublishManualRecoveryAsync(snapshot));var saves=Saves(api,game);Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact] public async Task DurableTwoPhaseManualRecoveryStaysInvisibleUntilPromotionAndResumesByRevision()
    {
        var paths=new AppPaths(false,Path.Combine(root,"two-phase"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var game=Guid.NewGuid();var saveSet=Guid.NewGuid();var first=Save("two-phase-a","A");var second=Save("two-phase-b","B");var a=new ManualRecoverySnapshot(game,saveSet,"Juego",first,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME","pkg-a",null,null,"%APPDATA%\\Save",null,"A","hash-a");
        var prepared=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(a));var saves=Saves(api,game);Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var staging=Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");Assert.Equal("Prepared",staging.AppProperties["gshStageState"]);Assert.Equal("A",staging.AppProperties["gshBaseCommit"]);Assert.Equal("pkg-a",staging.AppProperties["gshCandidatePackage"]);await store.AbortManualRecoveryPreparationAsync(a,prepared);Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
        prepared=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(a));await store.PromoteManualRecoveryAsync(a,prepared);var manual=Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");var manualId=manual.Id;Assert.Equal("A",await DriveText(api,manual.Id,"Save/profiles/slot/save.dat"));var b=a with{CurrentSource=second,CurrentPackageId="pkg-b",PackageHash="hash-b",BaseCommitId="B"};var next=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(b));Assert.Equal(manualId,Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery").Id);Assert.Equal("A",await DriveText(api,manualId,"Save/profiles/slot/save.dat"));await store.PromoteManualRecoveryAsync(b,next);manual=Assert.Single(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(manualId,manual.Id);Assert.Equal("B",await DriveText(api,manual.Id,"Save/profiles/slot/save.dat"));Assert.DoesNotContain(Children(api,saves.Id),value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact] public async Task CrashAfterStatePromotionResumesThePreparedManualRevisionWithoutRepublishingCurrent()
    {
        var paths=new AppPaths(false,Path.Combine(root,"two-phase-resume"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Save("two-phase-resume-save","A");var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\TwoPhaseSave",ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(set);var remoteRoot=Path.Combine(root,"two-phase-resume-drive");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());ResilientCloudEngine Engine(ICloudFaultInjector? faults=null)=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db),faults);
        Assert.True((await Engine().ProtectInitialAsync(game)).Success);var before=(await store.ReadStateAsync(game))!;Assert.True((await Engine().PrepareForPlayLocalAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(active,"profiles","slot","save.dat"),"B");var session=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.False((await Engine(new ThrowOnce(CloudFaultPoint.AfterPublish)).CompleteSessionAsync(game,session)).Success);var interrupted=Assert.Single(await repository.GetIncompleteOperationsAsync());Assert.True(interrupted.TransactionPackageVerified);Assert.False(interrupted.TransactionManualRecoveryPrepared);Assert.True(interrupted.TransactionStatePublished);var promoted=(await store.ReadStateAsync(game))!;Assert.NotEqual(before.CurrentPackageId,promoted.CurrentPackageId);Assert.Equal(before.CurrentPackageId,promoted.PreviousPackageId);
        Assert.Contains(await Engine().RecoverAsync(),value=>value.Success&&value.State==CloudEngineState.Synced);await Engine().BackfillManualRecoveryAsync();var final=(await store.ReadStateAsync(game))!;Assert.Equal(promoted.CurrentPackageId,final.CurrentPackageId);Assert.Equal(before.CurrentPackageId,final.PreviousPackageId);var manual=Path.Combine(remoteRoot,"Games",game.ToString("N"),"Recuperación manual","TwoPhaseSave","profiles","slot","save.dat");Assert.Equal("B",await File.ReadAllTextAsync(manual));Assert.Empty(await repository.GetIncompleteOperationsAsync());
    }

    [Fact] public async Task ExistingValidatedCurrentIsBackfilledAndNextPromotionRotatesPrevious()
    {
        var paths=new AppPaths(false,Path.Combine(root,"engine"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Save("active","A");var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\.1911",ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(set);var remoteRoot=Path.Combine(root,"fake-drive");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var transfers=new TransferCenterService();ResilientCloudEngine Engine()=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db),transfers:transfers);var initial=await Engine().ProtectInitialAsync(game);Assert.True(initial.Success,initial.Message);await Engine().BackfillManualRecoveryAsync();var gameRoot=Path.Combine(remoteRoot,"Games",game.ToString("N"));var manual=Path.Combine(gameRoot,"Recuperación manual");Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(manual,".1911","profiles","slot","save.dat")));Assert.Empty(transfers.Current.Operations);
        Directory.Delete(manual,true);File.Delete(Path.Combine(gameRoot,"ManualRecovery.state"));await Engine().BackfillManualRecoveryAsync();Assert.True(Directory.Exists(manual));Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(manual,".1911","profiles","slot","save.dat")));
        var ready=await Engine().PrepareForPlayLocalAsync(game);Assert.True(ready.Success);await File.WriteAllTextAsync(Path.Combine(active,"profiles","slot","save.dat"),"B");var current=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;var completed=await Engine().CompleteSessionAsync(game,current.ActiveSessionId!.Value);Assert.True(completed.Success);await Engine().BackfillManualRecoveryAsync();Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(manual,".1911","profiles","slot","save.dat")));Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(manual,"Anterior",".1911","profiles","slot","save.dat")));Assert.Empty(transfers.Current.Operations);
    }

    [Fact][Trait("Category","RealGoogleDrive")] public async Task OptionalRealDrivePublishesPersistsRotatesAndCleansVisibleManualRecovery()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0521_REAL_MANUAL")!="1")return;var paths=new AppPaths(false);var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta credencial real de Google Drive.");using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official,TimeSpan.FromMinutes(5));var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));await CleanupStaleRealProbes(api,credential.RootFolderId!);var game=Guid.NewGuid();GoogleDriveItem? gameFolder=null;var first=Save("real-first","A-real");var second=Save("real-second","B-real");try
        {
            var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(new(game,Guid.NewGuid(),"_TEST Manual Recovery v0.5.21",first,null,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME sintético","real-pkg-a",null));var games=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>{{"gshType","games"}})).Single();gameFolder=(await api.ListAsync(games.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}})).Single();var saves=(await api.ListAsync(gameFolder.Id,new Dictionary<string,string>{{"gshType","game-saves"}})).Single();var manual=(await api.ListAsync(saves.Id,new Dictionary<string,string>{{"gshType","manual-recovery"}})).Single();var currentFolder=(await api.ListAsync(manual.Id,new Dictionary<string,string>())).Single(value=>value.Name==".1911");Assert.Equal(await LocalHash(first),await RemoteHash(api,currentFolder.Id));
            var timingLogger=new RecordingLogger<GoogleDriveImmutableCloudStore>();store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths,timingLogger);Assert.True(await store.IsManualRecoveryCurrentAsync(game,"real-pkg-a",null));var secondSnapshot=new ManualRecoverySnapshot(game,Guid.NewGuid(),"_TEST Manual Recovery v0.5.21",second,first,".1911","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LEEME sintético 2","real-pkg-b","real-pkg-a");var prepareWatch=System.Diagnostics.Stopwatch.StartNew();var preparation=Assert.IsType<ManualRecoveryPreparation>(await store.PrepareManualRecoveryAsync(secondSnapshot));prepareWatch.Stop();var promoteWatch=System.Diagnostics.Stopwatch.StartNew();await store.PromoteManualRecoveryAsync(secondSnapshot,preparation);promoteWatch.Stop();var timingOutput=Environment.GetEnvironmentVariable("GSH_RC42_PERF_OUTPUT");if(!string.IsNullOrWhiteSpace(timingOutput)){Directory.CreateDirectory(Path.GetDirectoryName(timingOutput)!);await File.WriteAllTextAsync(timingOutput,System.Text.Json.JsonSerializer.Serialize(new{PrepareManualRecoveryMs=prepareWatch.Elapsed.TotalMilliseconds,PromoteManualRecoveryMs=promoteWatch.Elapsed.TotalMilliseconds,TotalMs=(prepareWatch.Elapsed+promoteWatch.Elapsed).TotalMilliseconds,Stages=timingLogger.Messages}));}manual=(await api.ListAsync(saves.Id,new Dictionary<string,string>{{"gshType","manual-recovery"}})).Single();var children=await api.ListAsync(manual.Id,new Dictionary<string,string>());currentFolder=children.Single(value=>value.Name==".1911");var priorRoot=children.Single(value=>value.Name=="Anterior");var priorFolder=(await api.ListAsync(priorRoot.Id,new Dictionary<string,string>())).Single(value=>value.Name==".1911");Assert.Equal(await LocalHash(second),await RemoteHash(api,currentFolder.Id));Assert.Equal(await LocalHash(first),await RemoteHash(api,priorFolder.Id));Assert.Contains(children,value=>value.Name=="LEEME - Recuperación manual.txt");Assert.Contains(children,value=>value.Name=="Abrir ubicación de restauración.lnk");Assert.Empty(await api.ListAsync(saves.Id,new Dictionary<string,string>{{"gshType","manual-recovery-staging"}}));
        }
        finally{var games=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>{{"gshType","games"}})).Single();gameFolder??=(await api.ListAsync(games.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}})).SingleOrDefault();if(gameFolder is not null)await DeleteRemoteTree(api,gameFolder.Id);Assert.Empty(await api.ListAsync(games.Id,new Dictionary<string,string>{{"gshGame",game.ToString("N")}}));}
    }

    private string Save(string name,string value){var path=Path.Combine(root,name);Directory.CreateDirectory(Path.Combine(path,"profiles","slot"));File.WriteAllText(Path.Combine(path,"profiles","slot","save.dat"),value);File.WriteAllBytes(Path.Combine(path,"root.bin"),SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));return path;}
    private static GoogleDriveItem Saves(FakeGoogleDriveApi api,Guid game){var folder=api.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshGame")==game.ToString("N")&&value.AppProperties.GetValueOrDefault("gshType")=="game");return Children(api,folder.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="game-saves");}
    private static IReadOnlyList<GoogleDriveItem> Children(FakeGoogleDriveApi api,string parent)=>api.Items.Where(value=>value.Parents.Contains(parent)).ToArray();
    private static async Task<string> DriveText(FakeGoogleDriveApi api,string rootId,string relative){var current=rootId;foreach(var part in relative.Split('/')){var item=Children(api,current).Single(value=>value.Name==part);if(part==relative.Split('/')[^1])return System.Text.Encoding.UTF8.GetString(await api.DownloadAsync(item.Id));current=item.Id;}throw new InvalidOperationException();}
    private static bool DirectoryExists(FakeGoogleDriveApi api,string rootId,string relative){var current=rootId;foreach(var part in relative.Split('/')){var item=Children(api,current).SingleOrDefault(value=>value.Name==part);if(item is null)return false;current=item.Id;}return true;}
    private static string FolderId(FakeGoogleDriveApi api,string rootId,string relative){var current=rootId;foreach(var part in relative.Split('/'))current=Children(api,current).Single(value=>value.Name==part).Id;return current;}
    private static string FileId(FakeGoogleDriveApi api,string rootId,string relative){var current=rootId;var parts=relative.Split('/');foreach(var part in parts[..^1])current=Children(api,current).Single(value=>value.Name==part).Id;return Children(api,current).Single(value=>value.Name==parts[^1]).Id;}
    private static Task<string> LocalHash(string path){var files=Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Select(file=>(Path.GetRelativePath(path,file).Replace('\\','/'),File.ReadAllBytes(file))).ToArray();return Task.FromResult(TreeHash(files));}
    private static async Task<string> RemoteHash(IGoogleDriveApi api,string folderId){var files=new List<(string,byte[])>();async Task Walk(string id,string prefix){foreach(var item in await api.ListAsync(id,new Dictionary<string,string>())){var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;if(item.MimeType=="application/vnd.google-apps.folder")await Walk(item.Id,relative);else files.Add((relative,await api.DownloadAsync(item.Id)));}}await Walk(folderId,"");return TreeHash(files);}
    private static string TreeHash(IEnumerable<(string Path,byte[] Bytes)> files){using var aggregate=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var file in files.OrderBy(value=>value.Path,StringComparer.Ordinal)){aggregate.AppendData(System.Text.Encoding.UTF8.GetBytes(file.Path+"\n"));aggregate.AppendData(SHA256.HashData(file.Bytes));}return Convert.ToHexString(aggregate.GetHashAndReset());}
    private static async Task DeleteRemoteTree(IGoogleDriveApi api,string id){foreach(var child in await api.ListAsync(id,new Dictionary<string,string>()))if(child.MimeType=="application/vnd.google-apps.folder")await DeleteRemoteTree(api,child.Id);else await api.DeleteAsync(child.Id);await api.DeleteAsync(id);}
    private static async Task CleanupStaleRealProbes(IGoogleDriveApi api,string rootId){var games=(await api.ListAsync(rootId,new Dictionary<string,string>{{"gshType","games"}})).SingleOrDefault();if(games is null)return;foreach(var game in await api.ListAsync(games.Id,new Dictionary<string,string>())){var saves=(await api.ListAsync(game.Id,new Dictionary<string,string>{{"gshType","game-saves"}})).SingleOrDefault();if(saves is null)continue;var manual=(await api.ListAsync(saves.Id,new Dictionary<string,string>{{"gshType","manual-recovery"}})).SingleOrDefault();if(manual?.AppProperties.GetValueOrDefault("gshCurrentPackage") is "real-pkg-a" or "real-pkg-b")await DeleteRemoteTree(api,game.Id);}}
    private sealed class RecordingLogger<T>:ILogger<T>{public List<string> Messages{get;}=[];public IDisposable? BeginScope<TState>(TState state)where TState:notnull=>null;public bool IsEnabled(LogLevel level)=>true;public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)=>Messages.Add(formatter(state,exception));}
    private sealed class ThrowOnce(CloudFaultPoint target):ICloudFaultInjector{private bool fired;public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default){if(!fired&&point==target){fired=true;throw new IOException("Interrupción sintética "+point);}return Task.CompletedTask;}}
}
