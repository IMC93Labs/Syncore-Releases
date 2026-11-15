using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveSimulationPublicationTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-publication-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("parent")]
    [InlineData("game")]
    [InlineData("type")]
    [InlineData("save-set")]
    [InlineData("mime")]
    [InlineData("trashed")]
    public async Task StaleListingNeverAuthorizesReadingAReassignedState(string change)
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var id=f.Api.StateId!;
        f.Api.AfterStateList=()=>f.Api.Reassign(id,change);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.ReadStateAsync(f.Game));
        Assert.Equal(1,f.Api.Writes);
        Assert.Equal("N",JsonSerializer.Deserialize<RemoteCloudState>(await f.Api.Inner.DownloadAsync(id))!.CurrentCommitId);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("game")]
    [InlineData("type")]
    [InlineData("save-set")]
    [InlineData("mime")]
    [InlineData("trashed")]
    public async Task ReassignedNullSlotIsNeverPublishedOutsideItsIdentity(string change)
    {
        var f=Create();f.Api.AfterReserve=id=>f.Api.Reassign(id,change);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(f.State("must-not-publish")));
        Assert.Equal(0,f.Api.Writes);
        Assert.Equal("null"u8.ToArray(),await f.Api.Inner.DownloadAsync(f.Api.StateId!));
    }

    [Theory]
    [InlineData("W/\"weak\"",false)]
    [InlineData("W/\"weak\"",true)]
    [InlineData("",false)]
    [InlineData("",true)]
    public async Task MissingOrWeakStateRevisionCannotAuthorizeReadOrInitialPublication(string revision,bool publish)
    {
        var f=Create();if(!publish)await f.Store.WriteStateAsync(f.State("N"));
        var before=f.Api.Writes;f.Api.ForcedRevision=revision;
        if(publish)await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(f.State("blocked")));
        else await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.ReadStateAsync(f.Game));
        Assert.Equal(before,f.Api.Writes);
    }

    [Fact]
    public async Task MetadataChangeDuringStrongReadRetriesAndRejectsTheNewIdentity()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var id=f.Api.StateId!;
        f.Api.AfterStateGet=item=>f.Api.Reassign(item.Id,"save-set");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.ReadStateAsync(f.Game));
        Assert.Equal(1,f.Api.Writes);Assert.Equal(id,f.Api.StateId);
    }

    [Fact]
    public async Task RepeatedStateMetadataChangesStopAfterThreeAttemptsWithoutPublication()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));f.Api.StateGets=0;
        f.Api.RepeatAfterGet=true;f.Api.AfterStateGet=item=>f.Api.Inner.UpdateMetadataAsync(item.Id,item.AppProperties);
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Store.ReadStateAsync(f.Game));
        Assert.Equal(HttpStatusCode.PreconditionFailed,error.StatusCode);
        Assert.Equal(3,f.Api.StateGets);Assert.Equal(1,f.Api.Writes);
    }

    [Fact]
    public async Task StrongReadAcceptsNullSlotAndCoherentLegacySaveSet()
    {
        var f=Create();var state=f.State("legacy");state.SaveSetId=Guid.NewGuid();
        await f.Api.EnsureStateSlotAsync("state",Properties(f.Game,state.SaveSetId),default);
        Assert.Null(await f.Store.ReadStateAsync(f.Game));
        await f.Store.WriteStateAsync(state);var read=(await f.Store.ReadStateAsync(f.Game))!;
        Assert.Equal(state.SaveSetId,read.SaveSetId);Assert.Equal("legacy",read.CurrentCommitId);Assert.NotNull(read.Revision);
        Assert.Equal(1,f.Api.Writes);Assert.Single(f.Api.Inner.Items);
    }

    [Fact]
    public async Task LocalSaveSetCannotReplaceAStateWhoseOwnMetadataAndBodyAgree()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var prior=(await f.Store.ReadStateAsync(f.Game))!;
        var next=f.State("other-set");next.SaveSetId=Guid.NewGuid();next.Revision=prior.Revision;
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(next));
        Assert.Equal(1,f.Api.Writes);Assert.Equal("N",(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task TwoPcRacePreservesTheWinnerAndDoesNotRefreshTheLosersToken()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var prior=(await f.Store.ReadStateAsync(f.Game))!;
        var winner=f.Next("B",prior);var loser=f.Next("A",prior);var other=Store(f.Api,f.Game,"other-pc");
        f.Api.BeforeWrite=()=>other.WriteStateAsync(winner);
        await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Store.WriteStateAsync(loser));
        Assert.Equal(2,f.Api.Writes);Assert.Equal("B",(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostCasResponseConvergesOnlyForTheExactPublishedState(bool differentWinner)
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var prior=(await f.Store.ReadStateAsync(f.Game))!;
        var next=f.Next("A",prior);f.Api.LoseResponse=true;
        if(differentWinner)f.Api.AfterWrite=async id=>
        {
            var winner=f.Next("B",prior);var item=(await f.Api.Inner.GetAsync(id))!;
            await f.Api.Inner.UpdateContentAsync(id,JsonSerializer.SerializeToUtf8Bytes(winner),item.MimeType,null);
        };
        if(differentWinner)await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.WriteStateAsync(next));
        else
        {
            await f.Store.WriteStateAsync(next);await Store(f.Api,f.Game,"restart").WriteStateAsync(next);
        }
        Assert.Equal(2,f.Api.Writes);
        Assert.Equal(differentWinner?"B":"A",(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task DelayedListingReusesTheReservedStateAndRejectsANewInitialWriter()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));f.Api.HideNextStateList=true;
        await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Store.WriteStateAsync(f.State("unread-initial")));
        Assert.Single(f.Api.Inner.Items);Assert.Equal(1,f.Api.Writes);
        Assert.Equal("N",(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task DuplicateStateIdentitiesArePreservedForReviewWithoutChoosingOne()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var item=(await f.Api.Inner.GetAsync(f.Api.StateId!))!;
        var copy=Path.Combine(root,"duplicate.json");await File.WriteAllBytesAsync(copy,await f.Api.Inner.DownloadAsync(item.Id));
        await f.Api.Inner.UploadAsync(new(Guid.NewGuid(),"state",item.Name,copy,item.MimeType,item.AppProperties));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.ReadStateAsync(f.Game));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(f.State("blocked")));
        Assert.Equal(2,f.Api.Inner.Items.Count);Assert.Equal(1,f.Api.Writes);
    }

    [Theory]
    [InlineData(false,"parent")]
    [InlineData(false,"game")]
    [InlineData(false,"type")]
    [InlineData(false,"save-set")]
    [InlineData(false,"package")]
    [InlineData(false,"parent-commit")]
    [InlineData(false,"commit")]
    [InlineData(true,"parent")]
    [InlineData(true,"game")]
    [InlineData(true,"type")]
    [InlineData(true,"save-set")]
    [InlineData(true,"package")]
    [InlineData(true,"hash")]
    [InlineData(true,"operation")]
    public async Task RetriedImmutablePublicationRejectsIdentityReassignedAfterListing(bool package,string change)
    {
        var f=Create();var local=await Package(f);var commit=Commit(local);
        if(package)await f.Store.PutPackageAsync(local);else await f.Store.PutCommitAsync(commit);
        var item=f.Api.Inner.Items.Single(x=>x.AppProperties.GetValueOrDefault("gshType")== (package?"package":"commit"));
        var bytes=await f.Api.Inner.DownloadAsync(item.Id);var uploads=f.Api.Inner.UploadRequests.Count;
        f.Api.TargetId=item.Id;f.Api.AfterTargetList=()=>f.Api.Reassign(item.Id,change);
        if(package)await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutPackageAsync(local));
        else await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutCommitAsync(commit));
        Assert.Equal(uploads,f.Api.Inner.UploadRequests.Count);Assert.Equal(bytes,await f.Api.Inner.DownloadAsync(item.Id));
    }

    [Fact]
    public async Task NewlyUploadedCommitCannotBeConfirmedByIdentityAloneWhenBytesAreCorrupt()
    {
        var f=Create();var commit=Commit(await Package(f));
        f.Api.AfterUpload=async item=>await f.Api.Inner.UpdateContentAsync(item.Id,"corrupt commit"u8.ToArray(),item.MimeType,null);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutCommitAsync(commit));
        Assert.Single(f.Api.Inner.Items);Assert.Equal(0,f.Api.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostImmutableUploadResponseRetriesTheSameIdentityWithoutAnotherUpload(bool package)
    {
        var f=Create();var local=await Package(f);var commit=Commit(local);f.Api.Inner.LoseNextUploadResponse=true;
        if(package)
        {
            await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PutPackageAsync(local));await f.Store.PutPackageAsync(local);
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PutCommitAsync(commit));await f.Store.PutCommitAsync(commit);
        }
        Assert.Single(f.Api.Inner.Items);Assert.Single(f.Api.Inner.UploadRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateImmutableIdentitiesAreNeverSelectedForPublication(bool package)
    {
        var f=Create();var local=await Package(f);var commit=Commit(local);
        if(package)await f.Store.PutPackageAsync(local);else await f.Store.PutCommitAsync(commit);
        var item=Assert.Single(f.Api.Inner.Items);var path=Path.Combine(root,"duplicate-resource");await File.WriteAllBytesAsync(path,await f.Api.Inner.DownloadAsync(item.Id));
        await f.Api.Inner.UploadAsync(new(Guid.NewGuid(),item.Parents[0],item.Name,path,item.MimeType,item.AppProperties));
        if(package)await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutPackageAsync(local));
        else await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutCommitAsync(commit));
        Assert.Equal(2,f.Api.Inner.Items.Count);Assert.Equal(2,f.Api.Inner.UploadRequests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImmutableMetadataChangeDuringVerificationRequiresANewConsistentObservation(bool package)
    {
        var f=Create();var local=await Package(f);var commit=Commit(local);
        if(package)await f.Store.PutPackageAsync(local);else await f.Store.PutCommitAsync(commit);
        var item=Assert.Single(f.Api.Inner.Items);f.Api.TargetId=item.Id;
        f.Api.AfterTargetGet=snapshot=>f.Api.Reassign(snapshot.Id,"save-set");
        if(package)await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutPackageAsync(local));
        else await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PutCommitAsync(commit));
        Assert.Single(f.Api.Inner.Items);Assert.Single(f.Api.Inner.UploadRequests);
    }

    [Fact]
    public async Task LostPublicationResponseCannotConfirmAStateMovedAfterTheCas()
    {
        var f=Create();await f.Store.WriteStateAsync(f.State("N"));var prior=(await f.Store.ReadStateAsync(f.Game))!;
        var next=f.Next("A",prior);f.Api.LoseResponse=true;f.Api.AfterWrite=id=>f.Api.Reassign(id,"parent");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(next));
        Assert.Equal(2,f.Api.Writes);Assert.Equal("user-folder",Assert.Single((await f.Api.Inner.GetAsync(f.Api.StateId!))!.Parents));
    }

    private async Task<SavePackageRecord> Package(Fixture f)
    {
        var source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"synthetic progress");
        return await new SavePackageCodec().CreateAsync(source,Path.Combine(root,"package.gshpack"),f.Game,CloudIdentity.SaveSetId(f.Game),Guid.NewGuid(),null,Guid.NewGuid());
    }
    private static RemoteCommit Commit(SavePackageRecord package)=>new(){GameId=package.GameId,SaveSetId=package.SaveSetId,DeviceId=package.DeviceId,OperationId=package.OperationId,CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,CreatedUtc=package.CreatedUtc};

    private Fixture Create()
    {
        Directory.CreateDirectory(root);var game=Guid.NewGuid();var api=new PublicationApi(root);return new(game,api,Store(api,game,"pc"));
    }

    private GoogleDriveImmutableCloudStore Store(PublicationApi api,Guid game,string device)
    {
        var paths=new AppPaths(false,Path.Combine(root,device));paths.EnsureDirectories();
        var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),paths);
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.Instance|BindingFlags.NonPublic)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],"data","state","commits","recovery","saves")!;
        return store;
    }

    private static Dictionary<string,string> Properties(Guid game,Guid set)=>new(){{"gshType","cloud-state"},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSchema","12"}};
    private sealed record Fixture(Guid Game,PublicationApi Api,GoogleDriveImmutableCloudStore Store)
    {
        public RemoteCloudState State(string commit)=>new(){GameId=Game,SaveSetId=CloudIdentity.SaveSetId(Game),CurrentCommitId=commit,CurrentPackageId=commit+"-package",OperationId=Guid.NewGuid(),Sequence=1};
        public RemoteCloudState Next(string commit,RemoteCloudState prior){var state=State(commit);state.PreviousCommitId=prior.CurrentCommitId;state.PreviousPackageId=prior.CurrentPackageId;state.Sequence=prior.Sequence+1;state.Revision=prior.Revision;return state;}
    }

    private sealed class PublicationApi(string root):IGoogleDriveApi,IGoogleDriveCasApi
    {
        public FakeGoogleDriveApi Inner{get;}=new();
        public string? StateId,ForcedRevision,TargetId;
        public int Writes,StateGets;
        public bool HideNextStateList,LoseResponse,RepeatAfterGet;
        public Func<Task>? AfterStateList,BeforeWrite,AfterTargetList;
        public Func<string,Task>? AfterReserve,AfterWrite;
        public Func<GoogleDriveItem,Task>? AfterStateGet,AfterTargetGet,AfterUpload;
        public async Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)
        {
            var item=await Inner.GetAsync(id,ct);if(id==StateId&&item is not null)
            {
                StateGets++;var hook=AfterStateGet;if(!RepeatAfterGet)AfterStateGet=null;if(hook is not null)await hook(item);
            }
            if(id==TargetId&&item is not null){var hook=AfterTargetGet;AfterTargetGet=null;if(hook is not null)await hook(item);}
            return item;
        }
        public async Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> metadata,CancellationToken ct=default)
        {
            var items=await Inner.ListAsync(parent,metadata,ct);
            if(items.Any(item=>item.Id==TargetId)){var targetHook=AfterTargetList;AfterTargetList=null;if(targetHook is not null)await targetHook();}
            if(parent=="state"&&metadata.GetValueOrDefault("gshType")=="cloud-state")
            {
                var hook=AfterStateList;AfterStateList=null;if(hook is not null)await hook();
                if(HideNextStateList){HideNextStateList=false;return [];}
            }
            return items;
        }
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>ForcedRevision??(await Inner.GetAsync(id,ct))!.ETag!;
        public async Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> metadata,string etag,CancellationToken ct)
        {
            var before=BeforeWrite;BeforeWrite=null;if(before is not null)await before();
            await Inner.UpdateContentAsync(id,bytes,"application/json",etag,ct);await Inner.UpdateMetadataAsync(id,metadata,ct);Writes++;
            var after=AfterWrite;AfterWrite=null;if(after is not null)await after(id);
            if(LoseResponse){LoseResponse=false;throw new HttpRequestException("Synthetic lost publication response.");}
        }
        public async Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> metadata,CancellationToken ct)
        {
            GoogleDriveItem item;
            if(StateId is not null)item=(await Inner.GetAsync(StateId,ct))!;
            else
            {
                var file=Path.Combine(root,"slot.json");await File.WriteAllTextAsync(file,"null",ct);
                item=await Inner.UploadAsync(new(Guid.NewGuid(),folder,"state.json",file,"application/json",metadata),ct);StateId=item.Id;
            }
            var hook=AfterReserve;AfterReserve=null;if(hook is not null)await hook(item.Id);return item;
        }
        public async Task Reassign(string id,string change)
        {
            var item=(await Inner.GetAsync(id))!;var metadata=new Dictionary<string,string>(item.AppProperties);
            if(change=="parent")await Inner.MoveAsync(id,"user-folder",item.Name,metadata);
            else if(change is "mime" or "trashed")Inner.RestorePayload((item with{MimeType=change=="mime"?"text/plain":item.MimeType,Trashed=change=="trashed",ETag=item.ETag+"-changed"},await Inner.DownloadAsync(id)));
            else{metadata[change switch{"game"=>"gshGame","type"=>"gshType","package"=>"gshPackage","parent-commit"=>"gshParent","commit"=>"gshCommit","hash"=>"gshSha256","operation"=>"gshOperation",_=>"gshSaveSet"}]=change=="type"?"user-data":Guid.NewGuid().ToString("N");await Inner.UpdateMetadataAsync(id,metadata);}
        }
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> metadata,CancellationToken ct=default)=>Inner.CreateFolderAsync(parent,name,metadata,ct);
        public async Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default){var item=await Inner.UploadAsync(request,ct);var hook=AfterUpload;AfterUpload=null;if(hook is not null)await hook(item);return item;}
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Inner.DownloadAsync(id,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,content,mime,etag,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> metadata,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,metadata,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> metadata,CancellationToken ct=default)=>Inner.MoveAsync(id,parent,name,metadata,ct);
    }
}
