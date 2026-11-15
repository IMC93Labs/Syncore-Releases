using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialRetentionTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-adversarial-retention-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("audit-target")]
    [InlineData("missing-current")]
    [InlineData("missing-commit")]
    [InlineData("foreign-save-set")]
    [InlineData("current-package")]
    public async Task ConditionalDeleteRequiresACoherentCurrentAndCommitInventory(string fault)
    {
        var f=await CreateAsync(retired:true);var candidate=Assert.Single(await f.Store.ListArchivedPackagesAsync(f.Game));
        var state=(await f.Store.ReadStateAsync(f.Game))!;
        if(fault=="audit-target")state.HistoryAuditTarget="different-audit-target";
        else if(fault=="missing-current"){state.CurrentCommitId=null;state.CurrentPackageId=null;state.HistoryAuditedThrough=null;state.HistoryAuditTarget=null;}
        else if(fault=="current-package")state.CurrentPackageId="unrelated-package";
        else
        {
            var item=Assert.Single(f.Api.Inner.Items,x=>x.AppProperties.GetValueOrDefault("gshType")=="commit");
            if(fault=="missing-commit")await f.Api.Inner.DeleteAsync(item.Id);
            else
            {
                var commit=JsonSerializer.Deserialize<RemoteCommit>(await f.Api.Inner.DownloadAsync(item.Id))!;commit.SaveSetId=Guid.NewGuid();
                await f.Api.Inner.UpdateContentAsync(item.Id,JsonSerializer.SerializeToUtf8Bytes(commit),item.MimeType,null);
                await f.Api.Inner.UpdateMetadataAsync(item.Id,new Dictionary<string,string>(item.AppProperties){["gshSaveSet"]=commit.SaveSetId.ToString("N")});
            }
        }
        await f.Store.WriteStateAsync(state);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.DeleteArchivedPackageAsync(f.Game,candidate));
        Assert.Equal(0,f.Api.DeleteCalls);Assert.NotNull(await f.Api.Inner.GetAsync(candidate.FileId));
    }

    [Theory]
    [InlineData("application/vnd.google-apps.folder")]
    [InlineData("application/vnd.google-apps.shortcut")]
    [InlineData("text/plain")]
    public async Task ConditionalDeleteNeverTreatsANonPackageResourceAsAnArchivedSave(string mime)
    {
        var f=await CreateAsync(retired:true);var candidate=Assert.Single(await f.Store.ListArchivedPackagesAsync(f.Game));var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;
        f.Api.Inner.RestorePayload((item with{MimeType=mime,ETag=item.ETag+"-mime"},await f.Api.Inner.DownloadAsync(item.Id)));
        candidate=candidate with{ETag=(await f.Api.Inner.GetAsync(item.Id))!.ETag!};
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.DeleteArchivedPackageAsync(f.Game,candidate));
        Assert.Equal(0,f.Api.DeleteCalls);Assert.NotNull(await f.Api.Inner.GetAsync(item.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("W/\"weak-archive\"")]
    public async Task FirstGcInventoryCannotRetireAnArchiveWithoutAStrongRevision(string revision)
    {
        var f=await CreateAsync();f.Api.ForcedArchiveRevision=revision;
        var result=await f.Gc().RunAsync(f.Game);
        Assert.Equal(0,result.Deleted);Assert.True(result.Blocked>0);Assert.Equal(0,f.Api.DeleteCalls);
        Assert.DoesNotContain("orphan",(await f.Store.ReadStateAsync(f.Game))!.GcRetiredPackageIds);
        Assert.NotNull(await f.Api.Inner.GetAsync(f.OrphanId));
    }

    [Theory]
    [InlineData("game")]
    [InlineData("save-set")]
    [InlineData("package")]
    [InlineData("parent")]
    [InlineData("type")]
    [InlineData("mime")]
    [InlineData("uploaded")]
    public async Task ArchiveMoveCannotOverwriteAResourceChangedAfterListing(string change)
    {
        var f=await CreateAsync();var archived=(await f.Api.Inner.GetAsync(f.OrphanId))!;
        await f.Api.Inner.MoveAsync(archived.Id,"data",archived.Name,new Dictionary<string,string>(archived.AppProperties){["gshType"]="package",["gshUploadedUtc"]=f.Now.AddDays(-60).ToString("O")});
        GoogleDriveItem? changed=null;
        f.Api.AfterDataList=async()=>
        {
            var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;var metadata=new Dictionary<string,string>(item.AppProperties);
            if(change=="parent")await f.Api.Inner.MoveAsync(item.Id,"user-folder",item.Name,metadata);
            else if(change=="mime")f.Api.Inner.RestorePayload((item with{MimeType="application/vnd.google-apps.folder",ETag=item.ETag+"-mime"},await f.Api.Inner.DownloadAsync(item.Id)));
            else
            {
                metadata[change switch{"game"=>"gshGame","save-set"=>"gshSaveSet","package"=>"gshPackage","uploaded"=>"gshUploadedUtc",_=>"gshType"}]=change switch{"uploaded"=>f.Now.ToString("O"),"type"=>"user-file",_=>Guid.NewGuid().ToString("N")};
                await f.Api.Inner.UpdateMetadataAsync(item.Id,metadata);
            }
            changed=await f.Api.Inner.GetAsync(item.Id);
        };
        var result=await f.Store.CollectGarbageAsync(f.Game,new HashSet<string>{f.Current.PackageId},f.Now.AddDays(-30));
        Assert.Empty(result);Assert.Equal(0,f.Api.MoveCalls);Assert.NotNull(changed);Assert.Equal(changed,await f.Api.Inner.GetAsync(f.OrphanId));
    }

    [Fact]
    public async Task ArchiveEnumerationMustNotPersistMixedMetadataAndRevisionAcrossRestart()
    {
        var f=await CreateAsync();f.Api.AfterRecoveryList=async()=>
        {
            var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;
            await f.Api.Inner.UpdateMetadataAsync(item.Id,new Dictionary<string,string>(item.AppProperties){["gshArchivedUtc"]=f.Now.AddDays(-39).ToString("O")});
        };
        var first=await f.Gc().RunAsync(f.Game);
        var second=await f.Gc().RunAsync(f.Game);
        Assert.Equal(1,first.Deleted+second.Deleted);Assert.Equal(0,second.Blocked);Assert.Equal(1,f.Api.DeleteCalls);
        Assert.Null(await f.Api.Inner.GetAsync(f.OrphanId));Assert.Equal(f.Current.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("content")]
    [InlineData("parent")]
    public async Task MutationInsideArchiveMoveIsRejectedByItsOriginalStrongRevision(string change)
    {
        var f=await CreateAsync();var archived=(await f.Api.Inner.GetAsync(f.OrphanId))!;
        await f.Api.Inner.MoveAsync(archived.Id,"data",archived.Name,new Dictionary<string,string>(archived.AppProperties){["gshType"]="package",["gshUploadedUtc"]=f.Now.AddDays(-60).ToString("O")});
        GoogleDriveItem? changed=null;f.Api.BeforeMove=async()=>
        {
            var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;
            if(change=="content")await f.Api.Inner.UpdateContentAsync(item.Id,"new-save-progress"u8.ToArray(),item.MimeType,null);
            else if(change=="parent")await f.Api.Inner.MoveAsync(item.Id,"user-folder",item.Name,item.AppProperties);
            else await f.Api.Inner.UpdateMetadataAsync(item.Id,new Dictionary<string,string>(item.AppProperties){["gshPackage"]="newly-published-save"});
            changed=await f.Api.Inner.GetAsync(item.Id);
        };
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Store.CollectGarbageAsync(f.Game,new HashSet<string>{f.Current.PackageId},f.Now.AddDays(-30)));
        Assert.Equal(HttpStatusCode.PreconditionFailed,error.StatusCode);Assert.Equal(0,f.Api.MoveCalls);
        Assert.NotNull(changed);Assert.Equal(changed,await f.Api.Inner.GetAsync(f.OrphanId));
    }

    [Fact]
    public async Task HttpArchiveMoveBindsParentTitleAndPrivatePropertiesToOneIfMatchPatch()
    {
        var server=new MoveHttpServer("success");using var fixture=new MoveHttpFixture(root,server);
        var item=await fixture.Api.MoveConditionalAsync("archive","data","recovery","save.recuperación",server.Properties,"\"original\"",default);
        Assert.Equal("archive",item.Id);Assert.Equal(1,server.Patches);Assert.Equal(1,server.Applied);Assert.Equal(1,server.Readbacks);
        Assert.Equal("recovery",Assert.Single(item.Parents));Assert.Equal("orphan-package",item.AppProperties["gshType"]);
    }

    [Fact]
    public async Task HttpArchiveMoveCannotTurnAStale412IntoAnUnconditionalMove()
    {
        var server=new MoveHttpServer("stale");using var fixture=new MoveHttpFixture(root,server);
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.MoveConditionalAsync("archive","data","recovery","save.recuperación",server.Properties,"\"original\"",default));
        Assert.Equal(HttpStatusCode.PreconditionFailed,error.StatusCode);Assert.Equal(1,server.Patches);Assert.Equal(0,server.Applied);Assert.Equal(1,server.Readbacks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("W/\"weak\"")]
    public async Task HttpArchiveMoveRejectsMissingOrWeakIfMatchBeforeAnyRequest(string revision)
    {
        var server=new MoveHttpServer("success");using var fixture=new MoveHttpFixture(root,server);
        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Api.MoveConditionalAsync("archive","data","recovery","save.recuperación",server.Properties,revision,default));
        Assert.Equal(0,server.Patches);Assert.Equal(0,server.Readbacks);
    }

    [Theory]
    [InlineData("503",false)]
    [InlineData("disconnect",false)]
    [InlineData("503",true)]
    [InlineData("disconnect",true)]
    public async Task HttpArchiveMoveReconcilesLostReplyOnlyWhenReadbackMatchesTheExactIntent(string failure,bool changedAfterMove)
    {
        var server=new MoveHttpServer(failure){ChangedAfterMove=changedAfterMove};using var fixture=new MoveHttpFixture(root,server);
        var moving=fixture.Api.MoveConditionalAsync("archive","data","recovery","save.recuperación",server.Properties,"\"original\"",default);
        if(changedAfterMove)Assert.Equal(HttpStatusCode.PreconditionFailed,(await Assert.ThrowsAsync<GoogleDriveApiException>(()=>moving)).StatusCode);
        else Assert.Equal("recovery",Assert.Single((await moving).Parents));
        Assert.Equal(2,server.Patches);Assert.Equal(1,server.Applied);Assert.Equal(1,server.Readbacks);
    }

    [Fact]
    public async Task HttpArchiveMoveDoesNotAcceptASuccessResponseWithoutTheIntendedReadback()
    {
        var server=new MoveHttpServer("not-applied");using var fixture=new MoveHttpFixture(root,server);
        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Api.MoveConditionalAsync("archive","data","recovery","save.recuperación",server.Properties,"\"original\"",default));
        Assert.Equal(1,server.Patches);Assert.Equal(0,server.Applied);Assert.Equal(1,server.Readbacks);
    }

    [Fact]
    public async Task StableOldUnreferencedPackageIsArchivedAndDeletedOnlyAfterAnotherThirtyDays()
    {
        var f=await CreateAsync();var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;
        await f.Api.Inner.MoveAsync(item.Id,"data",item.Name,new Dictionary<string,string>(item.AppProperties){["gshType"]="package",["gshUploadedUtc"]=f.Now.AddDays(-60).ToString("O")});
        Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Api.MoveCalls);Assert.Equal(0,f.Api.DeleteCalls);
        Assert.Equal(f.Now,Assert.Single(await f.Store.ListArchivedPackagesAsync(f.Game)).ArchivedUtc);
        f.Now=f.Now.AddDays(31);Assert.Equal(1,(await f.Gc().RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Api.DeleteCalls);
        Assert.NotNull(await f.Store.ReadPackageRevisionAsync(f.Game,f.Current.PackageId));Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);
    }

    [Theory]
    [InlineData("application/x-zip")]
    [InlineData("application/zip")]
    public async Task DriveZipAliasesKeepTheFullArchiveAndRetentionSafetyPeriod(string mime)
    {
        var f=await CreateAsync();var item=(await f.Api.Inner.GetAsync(f.OrphanId))!;
        f.Api.Inner.RestorePayload((item with{MimeType=mime},await f.Api.Inner.DownloadAsync(item.Id)));
        await f.Api.Inner.MoveAsync(item.Id,"data",item.Name,new Dictionary<string,string>(item.AppProperties){["gshType"]="package",["gshUploadedUtc"]=f.Now.AddDays(-60).ToString("O")});
        Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Api.MoveCalls);Assert.Equal(0,f.Api.DeleteCalls);
        Assert.Equal(f.Now,Assert.Single(await f.Store.ListArchivedPackagesAsync(f.Game)).ArchivedUtc);
        f.Now=f.Now.AddDays(31);Assert.Equal(1,(await f.Gc().RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Api.DeleteCalls);
        Assert.NotNull(await f.Store.ReadPackageRevisionAsync(f.Game,f.Current.PackageId));Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppliedDeleteWithLostResponseAndUnavailableReadbackConvergesAfterRestart(bool cancellation)
    {
        var f=await CreateAsync();f.Api.FailAfterDelete=cancellation?"cancellation":"disconnect";
        if(cancellation)await Assert.ThrowsAsync<OperationCanceledException>(()=>f.Gc().RunAsync(f.Game));
        else Assert.Equal(1,(await f.Gc().RunAsync(f.Game)).Blocked);
        Assert.Equal(1,f.Api.DeleteCalls);f.Api.Inner.Offline=false;
        var recovered=await f.Gc().RunAsync(f.Game);
        Assert.Equal(1,recovered.Deleted);Assert.Equal(0,recovered.Blocked);Assert.Equal(1,f.Api.DeleteCalls);
        Assert.Equal(f.Current.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.NotNull(await f.Store.ReadPackageRevisionAsync(f.Game,f.Current.PackageId));
    }

    private async Task<Fixture> CreateAsync(bool retired=false)
    {
        var directory=Path.Combine(root,Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,directory,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var api=new RetentionDrive(directory);
        var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),paths,retentionClock:()=>api.Now);
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],"data","state","commits","recovery","saves")!;
        var active=Directory.CreateDirectory(Path.Combine(directory,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"reachable-current-save");
        var current=await new SavePackageCodec().CreateAsync(active,Path.Combine(directory,"current.gshpack"),game,CloudIdentity.SaveSetId(game),paths.CurrentDeviceId,null,Guid.NewGuid());
        await store.PutPackageAsync(current);await store.PutCommitAsync(new(){CommitId=current.CommitId,GameId=game,SaveSetId=current.SaveSetId,PackageId=current.PackageId,PackageHash=current.PackageHash,ManifestHash=current.ManifestHash,OperationId=current.OperationId,DeviceId=current.DeviceId,CreatedUtc=current.CreatedUtc});
        await store.WriteStateAsync(new(){GameId=game,SaveSetId=current.SaveSetId,CurrentCommitId=current.CommitId,CurrentPackageId=current.PackageId,OperationId=current.OperationId,HistoryAuditState=HistoryAuditStage.Completed,HistoryAuditedThrough=current.CommitId,HistoryAuditTarget=current.CommitId,GcRetiredPackageIds=retired?["orphan"]:[]});
        var orphanPath=Path.Combine(directory,"orphan.bin");await File.WriteAllTextAsync(orphanPath,"unreferenced-save");
        var orphan=await api.Inner.UploadAsync(new(Guid.NewGuid(),"recovery","orphan.gshpack",orphanPath,"application/octet-stream",new Dictionary<string,string>{{"gshType","orphan-package"},{"gshGame",game.ToString("N")},{"gshSaveSet",current.SaveSetId.ToString("N")},{"gshSchema","12"},{"gshPackage","orphan"},{"gshArchivedUtc",api.Now.AddDays(-40).ToString("O")}}));
        api.ArchiveId=orphan.Id;
        return new(game,store,api,repository,paths,current,orphan.Id);
    }

    private sealed record Fixture(Guid Game,GoogleDriveImmutableCloudStore Store,RetentionDrive Api,CloudStateRepository Repository,AppPaths Paths,SavePackageRecord Current,string OrphanId)
    {
        public DateTimeOffset Now{get=>Api.Now;set=>Api.Now=value;}
        public RetentionGcService Gc()=>new(Store,new DeferredHistoryAuditService(Store,Repository,Path.Combine(Paths.CloudJournalDirectory,"history")),Path.Combine(Paths.CloudJournalDirectory,"retention"),()=>Now);
    }

    private sealed class RetentionDrive(string directory):IGoogleDriveApi,IGoogleDriveCasApi,IGoogleDriveConditionalDeleteApi,IGoogleDriveConditionalMoveApi
    {
        public FakeGoogleDriveApi Inner{get;}=new();
        public DateTimeOffset Now=new(2026,11,8,12,0,0,TimeSpan.Zero);
        public string? ArchiveId,ForcedArchiveRevision,FailAfterDelete;
        public int DeleteCalls,MoveCalls;
        public Func<Task>? AfterDataList,AfterRecoveryList,BeforeMove;
        public async Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)
        {
            var result=await Inner.ListAsync(parent,properties,ct);
            var hook=parent=="data"?AfterDataList:parent=="recovery"?AfterRecoveryList:null;
            if(parent=="data")AfterDataList=null;if(parent=="recovery")AfterRecoveryList=null;
            if(hook is not null)await hook();return result;
        }
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>id==ArchiveId&&ForcedArchiveRevision is not null?ForcedArchiveRevision:(await Inner.GetAsync(id,ct))?.ETag??throw new FileNotFoundException(id);
        public async Task WriteConditionalAsync(string id,byte[] content,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
        {await Inner.UpdateContentAsync(id,content,"application/json",etag,ct);await Inner.UpdateMetadataAsync(id,properties,ct);}
        public async Task<GoogleDriveItem> EnsureStateSlotAsync(string parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct)
        {
            var items=await Inner.ListAsync(parent,properties,ct);if(items.Count>0)return Assert.Single(items);
            var file=Path.Combine(directory,"state-slot.json");await File.WriteAllTextAsync(file,"null",ct);
            return await Inner.UploadAsync(new(Guid.NewGuid(),parent,"state.json",file,"application/json",properties),ct);
        }
        public async Task DeleteConditionalAsync(string id,string etag,CancellationToken ct)
        {
            DeleteCalls++;var item=await Inner.GetAsync(id,ct);
            if(item is not null&&item.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"Concurrent archived package",HttpStatusCode.PreconditionFailed);
            await Inner.DeleteAsync(id,ct);var fault=FailAfterDelete;FailAfterDelete=null;
            if(fault=="cancellation")throw new OperationCanceledException("Delete applied before process interruption");
            if(fault=="disconnect"){Inner.Offline=true;throw new HttpRequestException("Delete applied; response and readback unavailable");}
        }
        public async Task<GoogleDriveItem> MoveConditionalAsync(string id,string expectedParent,string parent,string name,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
        {
            var hook=BeforeMove;BeforeMove=null;if(hook is not null)await hook();var item=await Inner.GetAsync(id,ct);
            if(item?.ETag!=etag||item.Parents.Count!=1||item.Parents[0]!=expectedParent)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"Concurrent archive move",HttpStatusCode.PreconditionFailed);
            return await MoveAsync(id,parent,name,properties,ct);
        }
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Inner.GetAsync(id,ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>Inner.CreateFolderAsync(parent,name,properties,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>Inner.UploadAsync(request,ct);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Inner.DownloadAsync(id,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,bytes,mime,etag,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,properties,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default){MoveCalls++;return Inner.MoveAsync(id,parent,name,properties,ct);}
    }

    private sealed class MoveHttpFixture:IDisposable
    {
        private readonly HttpClient http;public GoogleDriveApiClient Api{get;}
        public MoveHttpFixture(string root,MoveHttpServer server)
        {
            var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"http-"+Guid.NewGuid().ToString("N")));paths.EnsureDirectories();http=new(new MoveHttpHandler(server));
            var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
            var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));
            tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));Api=new(http,tokens,endpoints,new GoogleUploadSessionStore(paths));
        }
        public void Dispose()=>http.Dispose();
    }

    private sealed class MoveHttpServer(string failure)
    {
        public readonly Dictionary<string,string> Properties=new(){{"gshType","orphan-package"},{"gshGame","synthetic-game"},{"gshPackage","orphan"}};
        public int Patches,Applied,Readbacks;public bool ChangedAfterMove;
        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.True(request.RequestUri!.IsLoopback);
            if(request.Method==HttpMethod.Patch)
            {
                Patches++;Assert.Equal("/drive/v2/files/archive",request.RequestUri.AbsolutePath);
                Assert.Equal("?addParents=recovery&removeParents=data",request.RequestUri.Query);
                Assert.Equal("\"original\"",Assert.Single(request.Headers.GetValues("If-Match")));
                using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));Assert.Equal("save.recuperación",body.RootElement.GetProperty("title").GetString());
                var properties=body.RootElement.GetProperty("properties").EnumerateArray().ToDictionary(p=>p.GetProperty("key").GetString()!,p=>{Assert.Equal("PRIVATE",p.GetProperty("visibility").GetString());return p.GetProperty("value").GetString()!;});
                Assert.Equal(Properties.OrderBy(p=>p.Key),properties.OrderBy(p=>p.Key));
                if(failure=="stale"||Applied>0)return new(HttpStatusCode.PreconditionFailed){Content=new StringContent("{\"error\":{\"message\":\"stale revision\"}}")};
                if(failure!="not-applied")Applied++;
                if(failure=="disconnect")throw new HttpRequestException("Conditional move applied; response lost");
                var response=new HttpResponseMessage(failure=="503"?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){Content=new StringContent("{}")};
                response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.Zero);return response;
            }
            Assert.Equal(HttpMethod.Get,request.Method);Assert.Equal("/drive/v3/files/archive",request.RequestUri.AbsolutePath);Readbacks++;
            var metadata=new Dictionary<string,string>(Properties);if(ChangedAfterMove)metadata["gshPackage"]="concurrent-package";
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{id="archive",name=Applied>0?"save.recuperación":"save.gshpack",mimeType="application/octet-stream",parents=new[]{Applied>0?"recovery":"data"},appProperties=metadata,size=17,version=Applied+1}),Encoding.UTF8,"application/json")};
        }
    }

    private sealed class MoveHttpHandler(MoveHttpServer server):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>server.RespondAsync(request,ct);
    }
}
