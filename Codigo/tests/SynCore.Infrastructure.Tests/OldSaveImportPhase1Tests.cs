using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class OldSaveImportPhase1Tests
{
    [Fact] public async Task Rejects_corrupt_rar_before_staging()
    {
        using var f=new Fixture();var rar=Path.Combine(f.Root,"corrupt.rar");await File.WriteAllTextAsync(rar,"not a rar archive");
        await Assert.ThrowsAnyAsync<Exception>(()=>f.Service.PreviewAsync(rar));
        Assert.Empty(Directory.Exists(f.Paths.CloudGamesDirectory)?Directory.EnumerateDirectories(f.Paths.CloudGamesDirectory):[]);
    }
    [Fact] public void Rar_validation_accepts_explicit_and_implicit_directories_with_mixed_separators()
    {
        var entries=new[]
        {
            new ArchiveImportEntry("MGSDelta\\",true,false,0),
            new ArchiveImportEntry("MGSDelta/Saved/",true,false,0),
            new ArchiveImportEntry("MGSDelta\\Saved\\Config\\settings.ini",false,false,12),
            new ArchiveImportEntry("MGSDelta/Saved/Logs/game.log",false,false,8),
            new ArchiveImportEntry("MGSDelta\\Saved\\SaveGames\\slot.sav",false,false,24)
        };
        OldSaveImportService.ValidateArchiveEntries(entries,"RAR");
        Assert.Equal("MGSDelta/Saved/SaveGames/slot.sav",OldSaveImportService.NormalizeArchiveKey(entries[^1].Key));
    }
    [Theory]
    [InlineData("MGSDelta/Saved/slot.sav","MGSDelta\\Saved\\slot.sav")]
    [InlineData("MGSDelta/../../Windows/slot.sav",null)]
    [InlineData("C:\\Windows\\slot.sav",null)]
    public void Rar_validation_rejects_real_duplicate_or_malicious_file_paths(string first,string? second)
    {
        ArchiveImportEntry[] entries=second is null?[new ArchiveImportEntry(first,false,false,1)]:[new ArchiveImportEntry(first,false,false,1),new ArchiveImportEntry(second,false,false,1)];
        Assert.Throws<InvalidDataException>((Action)(()=>OldSaveImportService.ValidateArchiveEntries(entries,"RAR")));
    }
    [Fact] public void Rar_validation_rejects_link_and_file_directory_collision()
    {
        Assert.Throws<InvalidDataException>((Action)(()=>OldSaveImportService.ValidateArchiveEntries([new("MGSDelta/Saved",true,false,0),new("MGSDelta/Saved",false,false,1)],"RAR")));
        Assert.Throws<InvalidDataException>((Action)(()=>OldSaveImportService.ValidateArchiveEntries([new("MGSDelta/Saved/link",false,false,1,true)],"RAR")));
    }
    [Fact] public void Batch_confirmation_rejects_duplicate_names_and_game_associations()
    {
        var existing=new Game{Name="Known"};
        var source=new OldSaveCandidate("Source","synthetic",null,[]);
        Assert.Throws<InvalidOperationException>(()=>OldSaveImportBatchValidation.Confirm([new(source,"Known",null)], [existing]));
        Assert.Throws<InvalidOperationException>(()=>OldSaveImportBatchValidation.Confirm([new(source,"A",null),new(source,"a",null)],[]));
        Assert.Throws<InvalidOperationException>(()=>OldSaveImportBatchValidation.Confirm([new(source,"A",existing.Id),new(source,"B",existing.Id)],[existing]));
        Assert.Equal(2,OldSaveImportBatchValidation.Confirm([new(source,"A",existing.Id),new(source,"B",null)],[existing]).Count);
    }

    [Fact] public async Task Confirmed_names_mass_zip_progress_and_library_state_survive_restart()
    {
        using var f=new Fixture();var zip=Path.Combine(f.Root,"two.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            foreach(var name in new[]{"Folder One","Folder Two"})
            await using(var stream=archive.CreateEntry(name+"/slot.sav").Open())await stream.WriteAsync(new byte[]{1,2,3});
        }
        var candidates=await f.Service.PreviewAsync(zip);Assert.Equal(2,candidates.Count);
        foreach(var (candidate,index) in candidates.Select((value,index)=>(value,index)))
        {
            var stages=new List<OldSaveImportStage>();
            var progress=new InlineProgress(value=>stages.Add(value.Stage));
            var name="Confirmed "+(index+1);
            var result=await f.Service.ImportAsync(candidate with{Name=name},createSeparateGame:true,progress:progress);
            Assert.Equal(OldSaveImportService.ProtectedRoutePending,result.Status);
            Assert.Equal(name,(await f.Games.GetAsync(result.GameId))!.Name);
            Assert.Equal(new[]{OldSaveImportStage.Preparing,OldSaveImportStage.Uploading,OldSaveImportStage.Verifying,OldSaveImportStage.Protected},stages);
            var set=await f.Repository.GetSaveSetAsync(result.GameId,f.Paths.CurrentDeviceId);
            Assert.NotNull(set);Assert.True(set.LocalRoutePending);
            var item=new LibraryGameItem((await f.Games.GetAsync(result.GameId))!,null,saveSet:set);
            Assert.Equal("NO INSTALADO EN ESTE EQUIPO",item.InstallationState);
            Assert.Equal(OldSaveImportService.ProtectedRoutePending,item.HumanStatus);
            var health=new SaveHealthResult(result.GameId,SaveHealthState.Unprotected,"Ruta pendiente",null,null,null,false,"");
            var refreshed=new LibraryGameItem(item.Game,null,saveSet:set,saveHealthResult:health);
            Assert.False(refreshed.HasSaveHealthResult);
            Assert.Equal("",refreshed.SaveHealthText);
            Assert.Equal(item.HumanStatus,refreshed.HumanStatus);
            Assert.True(new LibraryGameItem(item.Game,null,saveSet:set,saveHealthResult:health with{State=SaveHealthState.RequiresAttention}).HasSaveHealthResult);
            Assert.True(new LibraryGameItem(item.Game,null,saveSet:set,saveHealthResult:health,hasOpenConflict:true).HasSaveHealthResult);
            Assert.True(new LibraryGameItem(item.Game,null,saveHealthResult:health).HasSaveHealthResult);
        }
        Assert.Equal(2,(await f.NewService().ListAsync()).Count(x=>x.Status==OldSaveImportService.ProtectedRoutePending));
    }

    [Fact] public void Folder_name_uses_confirmed_name_and_stable_identifier()
    {
        var id=Guid.NewGuid();
        var name=GoogleDriveUnifiedLayout.SafeGameFolderName("Confirmed Game",id);
        Assert.StartsWith("Confirmed Game - ",name);
        Assert.DoesNotContain("Juego - ",name);
    }

    private sealed class InlineProgress(Action<OldSaveImportProgress> report):IProgress<OldSaveImportProgress>
    {public void Report(OldSaveImportProgress value)=>report(value);}

    [Fact] public async Task Pending_import_is_locally_visible_without_remote_reads_and_retry_is_per_game()
    {
        using var f=new Fixture();
        var source=Path.Combine(f.Root,"Offline retry");Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"original");
        f.Switch.Offline=true;
        var pending=await f.Service.ImportAsync(Assert.Single(await f.Service.PreviewAsync(source)));
        Assert.Equal(OldSaveImportService.LocalPending,pending.Status);
        var before=f.Switch.ReadCalls;
        var status=Assert.Single(await f.NewService().ListLocalAsync());
        Assert.Equal(before,f.Switch.ReadCalls);
        Assert.Equal(pending.GameId,status.GameId);
        Assert.True(new LibraryGameItem((await f.Games.GetAsync(status.GameId))!,null,
            oldSaveImportStatus:status.Status).CanRetryOldSaveImport);
        f.Switch.Offline=false;
        var completed=await f.NewService().RetryAsync(status.GameId);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,completed.Status);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,Assert.Single(await f.NewService().ListLocalAsync()).Status);
        Assert.False(new LibraryGameItem((await f.Games.GetAsync(status.GameId))!,null,
            oldSaveImportStatus:OldSaveImportService.ProtectedRoutePending).CanRetryOldSaveImport);
        Assert.Equal("original",await File.ReadAllTextAsync(Path.Combine(source,"slot.sav")));
    }

    [Fact] public async Task Conflict_before_save_set_remains_visible_for_game_specific_retry()
    {
        using var f=new Fixture();var game=new Game{Name="Conflict"};await f.Games.UpsertAsync(game);
        await f.Store.WriteStateAsync(new(){GameId=game.Id,SaveSetId=CloudIdentity.SaveSetId(game.Id),
            CurrentCommitId="other",CurrentPackageId="other-package",Sequence=1});
        var source=Path.Combine(f.Root,"Conflict");Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"local");
        var result=await f.Service.ImportAsync(Assert.Single(await f.Service.PreviewAsync(source)),game.Id);
        Assert.Equal(OldSaveImportService.RemoteConflict,result.Status);
        var local=Assert.Single(await f.NewService().ListLocalAsync());
        Assert.Equal(OldSaveImportService.RemoteConflict,local.Status);
        Assert.True(new LibraryGameItem(game,null,oldSaveImportStatus:local.Status).CanRetryOldSaveImport);
        Assert.Equal("other",(await f.Store.ReadStateAsync(game.Id))!.CurrentCommitId);
    }
    [Fact] public async Task Folder_preview_preserves_single_game_and_mass_subfolders()
    {
        using var f=new Fixture();
        var single=Path.Combine(f.Root,"single");Directory.CreateDirectory(single);
        await File.WriteAllTextAsync(Path.Combine(single,"slot.sav"),"A");
        Assert.Single(await f.Service.PreviewAsync(single));
        var batch=Path.Combine(f.Root,"batch");
        foreach(var name in new[]{"Game A","Game B"}){Directory.CreateDirectory(Path.Combine(batch,name));await File.WriteAllTextAsync(Path.Combine(batch,name,"slot.sav"),name);}
        Assert.Equal(new[]{"Game A","Game B"},(await f.Service.PreviewAsync(batch)).Select(x=>x.Name));
        Assert.Equal(new[]{"Game A","Game B"},(await f.Service.PreviewAsync(batch,folderMode:OldSaveFolderMode.GameRoot)).Select(x=>x.Name));
        Assert.Single(await f.Service.PreviewAsync(batch,folderMode:OldSaveFolderMode.SingleGame));
        var oneRoot=Path.Combine(f.Root,"one-root");Directory.CreateDirectory(Path.Combine(oneRoot,"Only Game"));
        await File.WriteAllTextAsync(Path.Combine(oneRoot,"Only Game","slot.sav"),"save");
        Assert.Equal("Only Game",Assert.Single(await f.Service.PreviewAsync(oneRoot,folderMode:OldSaveFolderMode.GameRoot)).Name);
    }

    [Fact] public async Task Zip_preview_and_import_preserve_nested_bytes_and_original()
    {
        using var f=new Fixture();
        var zip=Path.Combine(f.Root,"archive.zip");var bytes=RandomNumberGenerator.GetBytes(1024);
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            var file=archive.CreateEntry("Game A/profiles/slot.sav");
            await using(var stream=file.Open())await stream.WriteAsync(bytes);
            archive.CreateEntry("Game B/empty/");
            var second=archive.CreateEntry("Game B/save.dat");
            await using(var stream=second.Open())await stream.WriteAsync(new byte[]{1,2,3});
        }
        var candidates=await f.Service.PreviewAsync(zip);
        Assert.Equal(2,candidates.Count);
        var result=await f.Service.ImportAsync(candidates.Single(x=>x.Name=="Game A"));
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,result.Status);
        var vault=Path.Combine(f.Paths.CloudGamesDirectory,result.GameId.ToString("N"),"LegacyImport");
        Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(vault,"profiles","slot.sav")));
        Assert.Equal(bytes,await ReadZipEntryAsync(zip,"Game A/profiles/slot.sav"));
        var set=await f.Repository.GetSaveSetAsync(result.GameId,f.Paths.CurrentDeviceId);
        Assert.NotNull(set);Assert.Equal(result.SaveSetId,set.Id);Assert.True(set.LocalRoutePending);
        Assert.False(set.Sources.Single().JunctionRequired);
        Assert.Equal("",set.Sources.Single().OriginalPath);
        Assert.False((await f.Engine.CanLaunchGameAsync(result.GameId)).CanLaunch);
        await f.Engine.BackfillManualRecoveryAsync();
        Assert.Equal(0,f.Switch.ManualRecoveryCalls);
        var state=await f.Store.ReadStateAsync(result.GameId);
        Assert.Equal(set.CurrentCommitId,state!.CurrentCommitId);
        var packagePath=Path.Combine(f.Root,"download.gshpack");
        await using(var input=await f.Store.OpenPackageAsync(result.GameId,state.CurrentPackageId!))
        await using(var output=File.Create(packagePath))await input.CopyToAsync(output);
        var restored=Path.Combine(f.Root,"restored");
        await new SavePackageCodec().ExtractVerifiedAsync(packagePath,restored,result.GameId,result.SaveSetId);
        Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(restored,"profiles","slot.sav")));
        Assert.True((await f.Games.GetAsync(result.GameId))!.IsStorageOnly);
    }

    [Fact] public async Task Existing_game_folder_import_is_idempotent_and_preserves_original()
    {
        using var f=new Fixture();
        var game=new Game{Name="Existing"};await f.Games.UpsertAsync(game);
        var source=Path.Combine(f.Root,"Existing");Directory.CreateDirectory(Path.Combine(source,"nested"));
        var bytes=RandomNumberGenerator.GetBytes(4096);
        await File.WriteAllBytesAsync(Path.Combine(source,"nested","slot.sav"),bytes);
        var candidate=Assert.Single(await f.Service.PreviewAsync(source));
        Assert.Equal(game.Id,Assert.Single(candidate.Matches).Id);
        var first=await f.Service.ImportAsync(candidate,game.Id);
        var second=await f.Service.ImportAsync(candidate,game.Id);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,first.Status);
        Assert.Equal(first.SaveSetId,second.SaveSetId);
        Assert.Single(await f.Store.ListCommitsAsync(game.Id));
        Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(source,"nested","slot.sav")));
        Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(f.Paths.CloudGamesDirectory,game.Id.ToString("N"),"LegacyImport","nested","slot.sav")));
        var different=Path.Combine(f.Root,"different");Directory.CreateDirectory(different);
        await File.WriteAllTextAsync(Path.Combine(different,"slot.sav"),"new version");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Service.ImportAsync(new("Existing",different,null,[game]),game.Id));
        Assert.Single(await f.Store.ListCommitsAsync(game.Id));
    }

    [Fact] public async Task Fresh_import_after_remote_deletion_uses_new_identity_and_ignores_deleted_journal()
    {
        using var f=new Fixture();var source=Path.Combine(f.Root,"MGSDelta");Directory.CreateDirectory(Path.Combine(source,"Saved","SaveGames"));await File.WriteAllTextAsync(Path.Combine(source,"Saved","SaveGames","slot.sav"),"56-files-representative");
        var first=await f.Service.ImportAsync(Assert.Single(await f.Service.PreviewAsync(source)));var deleted=await f.Games.GetAsync(first.GameId)??throw new InvalidOperationException();deleted.IsRemovedFromLibrary=true;deleted.RemoteContentDeletedUtc=DateTimeOffset.UtcNow;await f.Games.UpsertAsync(deleted);
        var freshCandidate=Assert.Single(await f.Service.PreviewAsync(source));Assert.Empty(freshCandidate.Matches);var fresh=await f.Service.ImportAsync(freshCandidate);
        Assert.NotEqual(first.GameId,fresh.GameId);Assert.NotEqual(first.SaveSetId,fresh.SaveSetId);Assert.True(Directory.Exists(Path.Combine(f.Paths.CloudGamesDirectory,first.GameId.ToString("N"),"LegacyImport")));Assert.True(Directory.Exists(Path.Combine(f.Paths.CloudGamesDirectory,fresh.GameId.ToString("N"),"LegacyImport")));
        Assert.Equal(fresh.GameId,Assert.Single(await f.Service.ListLocalAsync()).GameId);Assert.Equal(fresh.GameId,Assert.Single(await f.Service.ListAsync()).GameId);Assert.NotEqual((await f.Store.ReadStateAsync(first.GameId))!.CurrentCommitId,(await f.Store.ReadStateAsync(fresh.GameId))!.CurrentCommitId);
    }

    [Theory]
    [InlineData("../escape.sav")]
    [InlineData("/absolute.sav")]
    [InlineData("Game/../../escape.sav")]
    public async Task Unsafe_zip_path_is_rejected_before_extraction(string entry)
    {
        using var f=new Fixture();var zip=Path.Combine(f.Root,"unsafe.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))archive.CreateEntry(entry);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Service.PreviewAsync(zip));
        Assert.Empty(await f.Repository.GetSaveSetsAsync());
    }

    [Fact] public async Task Zip_with_one_game_subfolder_uses_that_game_as_candidate()
    {
        using var f=new Fixture();var zip=Path.Combine(f.Root,"one.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
        await using(var stream=archive.CreateEntry("Named Game/slot.sav").Open())await stream.WriteAsync(new byte[]{7});
        var candidate=Assert.Single(await f.Service.PreviewAsync(zip));
        Assert.Equal("Named Game",candidate.Name);
        Assert.Equal("Named Game/",candidate.ZipPrefix);
    }

    [Fact] public async Task Ambiguous_game_name_requires_explicit_selection()
    {
        using var f=new Fixture();
        await f.Games.UpsertAsync(new(){Name="Same"});await f.Games.UpsertAsync(new(){Name="Same"});
        var source=Path.Combine(f.Root,"Same");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"X");
        var candidate=Assert.Single(await f.Service.PreviewAsync(source));
        Assert.Equal(2,candidate.Matches.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Service.ImportAsync(candidate));
        Assert.Empty(await f.Repository.GetSaveSetsAsync());
    }

    [Fact] public async Task Existing_remote_current_is_not_overwritten_and_can_use_separate_game()
    {
        using var f=new Fixture();
        var game=new Game{Name="Known"};await f.Games.UpsertAsync(game);
        await f.Store.WriteStateAsync(new(){GameId=game.Id,SaveSetId=CloudIdentity.SaveSetId(game.Id),
            CurrentCommitId="existing",CurrentPackageId="existing-package",Sequence=1});
        var source=Path.Combine(f.Root,"Known");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"import");
        var candidate=Assert.Single(await f.Service.PreviewAsync(source));
        var conflict=await f.Service.ImportAsync(candidate,game.Id);
        Assert.Equal(OldSaveImportService.RemoteConflict,conflict.Status);
        Assert.Equal("existing",(await f.Store.ReadStateAsync(game.Id))!.CurrentCommitId);
        Assert.Null(await f.Repository.GetSaveSetAsync(game.Id,f.Paths.CurrentDeviceId));
        Assert.Contains(await f.Service.ListAsync(),x=>x.GameId==game.Id&&x.Status==OldSaveImportService.RemoteConflict);
        var separate=await f.Service.ImportAsync(candidate,createSeparateGame:true);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,separate.Status);
        Assert.NotEqual(game.Id,separate.GameId);
        Assert.Equal("existing",(await f.Store.ReadStateAsync(game.Id))!.CurrentCommitId);
    }

    [Fact] public async Task Offline_import_retries_without_duplicate_commit()
    {
        using var f=new Fixture();
        var source=Path.Combine(f.Root,"Offline");Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"durable");
        f.Switch.Offline=true;
        var result=await f.Service.ImportAsync(Assert.Single(await f.Service.PreviewAsync(source)));
        Assert.Equal(OldSaveImportService.LocalPending,result.Status);
        f.Switch.Offline=false;
        var retried=await f.Service.RetryAsync(result.GameId);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,retried.Status);
        var commit=(await f.Store.ReadStateAsync(result.GameId))!.CurrentCommitId;
        await f.Service.RetryAsync(result.GameId);
        Assert.Equal(commit,(await f.Store.ReadStateAsync(result.GameId))!.CurrentCommitId);
        Assert.Single(await f.Store.ListCommitsAsync(result.GameId));
    }

    [Fact] public async Task Restart_with_new_engine_resumes_pending_import_and_keeps_original()
    {
        using var f=new Fixture();
        var source=Path.Combine(f.Root,"Restart");Directory.CreateDirectory(source);
        var bytes=RandomNumberGenerator.GetBytes(2048);
        await File.WriteAllBytesAsync(Path.Combine(source,"slot.sav"),bytes);
        f.Switch.Offline=true;
        var first=await f.Service.ImportAsync(Assert.Single(await f.Service.PreviewAsync(source)));
        Assert.Equal(OldSaveImportService.LocalPending,first.Status);
        f.Switch.Offline=false;
        var fresh=f.NewService();
        var resumed=await fresh.RetryAsync(first.GameId);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,resumed.Status);
        Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(source,"slot.sav")));
        Assert.Single(await f.Store.ListCommitsAsync(first.GameId));
        Assert.Equal(first.SaveSetId,resumed.SaveSetId);
    }

    [Fact] public async Task Interrupted_before_local_copy_resumes_from_durable_intent()
    {
        using var f=new Fixture();
        var game=new Game{Name="BeforeCopy",IsStorageOnly=true};await f.Games.UpsertAsync(game);
        var source=Path.Combine(f.Root,"BeforeCopy");Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"untouched");
        var setId=CloudIdentity.SaveSetId(game.Id);
        var folder=Path.Combine(f.Paths.CloudGamesDirectory,game.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        var vault=Path.Combine(folder,"LegacyImport");
        await File.WriteAllTextAsync(Path.Combine(folder,"LegacyImport.intent.json"),
            JsonSerializer.Serialize(new{GameId=game.Id,SaveSetId=setId,Name=game.Name,Vault=vault,
                Status=OldSaveImportService.PreparingCopy,SourcePath=source,ZipPrefix=(string?)null}));
        Assert.False(Directory.Exists(vault));
        Assert.Contains(await f.Service.ListAsync(),x=>x.GameId==game.Id&&x.Status==OldSaveImportService.PreparingCopy);
        var result=await f.NewService().RetryAsync(game.Id);
        Assert.Equal(OldSaveImportService.ProtectedRoutePending,result.Status);
        Assert.Equal("untouched",await File.ReadAllTextAsync(Path.Combine(source,"slot.sav")));
        Assert.Equal("untouched",await File.ReadAllTextAsync(Path.Combine(vault,"slot.sav")));
        Assert.Single(await f.Store.ListCommitsAsync(game.Id));
    }

    private static async Task<byte[]> ReadZipEntryAsync(string path,string name)
    {using var zip=ZipFile.OpenRead(path);await using var input=zip.GetEntry(name)!.Open();using var output=new MemoryStream();await input.CopyToAsync(output);return output.ToArray();}

    private sealed class Fixture:IDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetTempPath(),"SynCore-old-import-"+Guid.NewGuid().ToString("N"));
        public AppPaths Paths{get;}
        public IGameRepository Games{get;}
        public ICloudStateRepository Repository{get;}
        public FileImmutableCloudStore Store{get;}
        public SwitchableStore Switch{get;}
        public OldSaveImportService Service{get;}
        public ResilientCloudEngine Engine{get;}
        public Fixture()
        {
            Paths=new AppPaths(false,Path.Combine(Root,"app"));Paths.EnsureDirectories();
            var db=new SqliteDatabase(Paths);db.InitializeAsync().GetAwaiter().GetResult();
            Games=new GameRepository(db);Repository=new CloudStateRepository(db);
            Store=new FileImmutableCloudStore(Path.Combine(Root,"fake-drive"),new SavePackageCodec());
            Switch=new SwitchableStore(Store);
            Engine=new ResilientCloudEngine(Repository,new DurableCloudJournalStore(Paths),
                new StableSnapshotService(),new SavePackageCodec(),Switch,Paths,new AuditTrailService(Paths,db),games:Games);
            Service=new OldSaveImportService(Games,Repository,Switch,Engine,Paths);
        }
        public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(Root))Directory.Delete(Root,true);}
        public OldSaveImportService NewService()
        {
            var db=new SqliteDatabase(Paths);
            var repository=new CloudStateRepository(db);
            var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(Paths),
                new StableSnapshotService(),new SavePackageCodec(),Switch,Paths,new AuditTrailService(Paths,db),games:Games);
            return new OldSaveImportService(Games,repository,Switch,engine,Paths);
        }
    }
    private sealed class SwitchableStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        public bool Offline{get;set;}
        public int ReadCalls{get;private set;}
        public int ManualRecoveryCalls{get;private set;}
        private void Check(){if(Offline)throw new HttpRequestException("Offline synthetic");}
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default){ReadCalls++;Check();return inner.ReadStateAsync(gameId,ct);}
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){Check();return inner.ListCommitsAsync(gameId,ct);}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){Check();return inner.PutPackageAsync(package,ct);}
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){Check();return inner.OpenPackageAsync(gameId,packageId,ct);}
        public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default){Check();return inner.PutCommitAsync(commit,ct);}
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default){Check();return inner.WriteStateAsync(state,ct);}
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default){Check();return inner.ReadLeaseAsync(gameId,ct);}
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default){Check();return inner.WriteLeaseAsync(lease,ct);}
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default){Check();return inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);}
        public Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default){ManualRecoveryCalls++;return Task.CompletedTask;}
    }
}
