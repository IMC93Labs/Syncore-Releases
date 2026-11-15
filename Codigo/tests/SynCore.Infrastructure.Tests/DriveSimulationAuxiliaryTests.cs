using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveSimulationAuxiliaryTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-drive-auxiliary-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("confirmed")]
    [InlineData("lost-response")]
    [InlineData("disconnected")]
    public async Task RebuildResumesAfterRestoringRootEvenWhenRollbackResponseIsLost(string failure)
    {
        var f=await CreateAsync();var originalItems=f.Api.Inner.Items.ToDictionary(i=>i.Id);var originalBytes=new Dictionary<string,byte[]>();
        foreach(var item in originalItems.Values.Where(i=>i.MimeType!="application/vnd.google-apps.folder"))originalBytes[item.Id]=await f.Api.DownloadAsync(item.Id);
        f.Api.Failure=failure;f.Api.FailPromotion=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        f.Api.Inner.Offline=false;
        Assert.Equal("manual-recovery",(await f.Api.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        Assert.True(f.Api.RollbackApplied);Assert.Equal(failure!="confirmed",f.Api.RollbackResponseLost);
        var stage=Assert.Single(f.Api.Inner.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
        var count=f.Api.Inner.Items.Count;var head=await f.Cloud.ReadStateAsync(f.Snapshot.GameId);

        var restarted=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths);
        await restarted.PublishManualRecoveryAsync(f.Snapshot);
        await new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths).PublishManualRecoveryAsync(f.Snapshot);

        Assert.Equal(count,f.Api.Inner.Items.Count);Assert.Equal("manual-recovery",(await f.Api.GetAsync(stage.Id))!.AppProperties["gshType"]);
        Assert.Equal("manual-recovery-archive",(await f.Api.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        Assert.True(await restarted.IsManualRecoveryCurrentAsync(f.Snapshot.GameId,f.Snapshot.CurrentPackageId!,f.Snapshot.PreviousPackageId,f.Snapshot.PortablePath));
        var finalHead=await restarted.ReadStateAsync(f.Snapshot.GameId);Assert.Equal(head!.CurrentCommitId,finalHead!.CurrentCommitId);Assert.Equal(head.CurrentPackageId,finalHead.CurrentPackageId);
        foreach(var item in originalItems.Values.Where(i=>i.Id!=f.OldRoot.Id))Assert.Equal(item,await f.Api.GetAsync(item.Id));
        foreach(var (id,bytes) in originalBytes)Assert.Equal(bytes,await f.Api.DownloadAsync(id));
        using var journal=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(f.Paths.CloudJournalDirectory,"manual-rebuild",f.Snapshot.GameId.ToString("N")+".json")));
        Assert.Equal("Completed",journal.RootElement.GetProperty("Stage").GetString());
    }

    [Theory]
    [InlineData("root")]
    [InlineData("child")]
    [InlineData("content")]
    public async Task LostRollbackResponseDoesNotAuthorizeConcurrentHistoricalChanges(string target)
    {
        var f=await CreateAsync();f.Api.Failure="lost-response";f.Api.FailPromotion=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        var item=target=="root"?f.OldRoot:f.Api.Inner.Items.First(i=>i.Name=="slot.sav");
        if(target=="content")await f.Api.UpdateContentAsync(item.Id,"external-progress"u8.ToArray(),item.MimeType,null);
        else await f.Api.UpdateMetadataAsync(item.Id,new Dictionary<string,string>((await f.Api.GetAsync(item.Id))!.AppProperties){["external"]="changed"});
        var changed=await f.Api.GetAsync(item.Id);var count=f.Api.Inner.Items.Count;
        var restarted=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths);
        await Assert.ThrowsAsync<InvalidDataException>(()=>restarted.PublishManualRecoveryAsync(f.Snapshot));
        Assert.Equal(changed,await f.Api.GetAsync(item.Id));Assert.Equal(count,f.Api.Inner.Items.Count);
        Assert.Equal("manual-recovery",(await f.Api.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        Assert.Single(f.Api.Inner.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    private async Task<Fixture> CreateAsync()
    {
        var paths=new AppPaths(false,root);var api=new AuxiliaryDrive();var credentials=new MemoryCredentialStore();var game=Guid.NewGuid();var set=Guid.NewGuid();
        var driveRoot=await api.CreateFolderAsync("root","Synthetic auxiliary recovery",new Dictionary<string,string>());
        await credentials.SaveCredentialAsync(new(){RootFolderId=driveRoot.Id,AccountId="fixture",RefreshToken="fixture"});
        var previous=Directory.CreateDirectory(Path.Combine(root,"previous")).FullName;var current=Directory.CreateDirectory(Path.Combine(root,"current")).FullName;
        await File.WriteAllTextAsync(Path.Combine(previous,"slot.sav"),"previous-progress");await File.WriteAllTextAsync(Path.Combine(current,"slot.sav"),"current-progress");
        var cloud=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var old=new ManualRecoverySnapshot(game,set,"Synthetic auxiliary recovery",previous,previous,"Save","%APPDATA%",root,"Recovery","old-current","old-previous",PortablePath:@"%APPDATA%\Save");
        await cloud.PublishManualRecoveryAsync(old);var oldRoot=api.Inner.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var history=api.Inner.Items.Single(i=>i.Name=="slot.sav"&&i.AppProperties.GetValueOrDefault("gshRelative")!.StartsWith("Anterior/"));
        var other=Path.Combine(root,"variant.bin");await File.WriteAllTextAsync(other,"historical-alternative");
        await api.UploadAsync(new(Guid.NewGuid(),history.Parents[0],"Slot.sav",other,"application/octet-stream",new Dictionary<string,string>(history.AppProperties){["gshRelative"]=history.AppProperties["gshRelative"].Replace("slot.sav","Slot.sav"),["gshSha256"]=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("historical-alternative")))}));
        var codec=new SavePackageCodec();var before=await codec.CreateAsync(previous,Path.Combine(root,"previous.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid());
        var now=await codec.CreateAsync(current,Path.Combine(root,"current.gshpack"),game,set,paths.CurrentDeviceId,before.CommitId,Guid.NewGuid());
        await cloud.PutPackageAsync(before);await cloud.PutPackageAsync(now);
        await cloud.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentPackageId=now.PackageId,CurrentCommitId=now.CommitId,PreviousPackageId=before.PackageId,PreviousCommitId=before.CommitId,OperationId=Guid.NewGuid()});
        return new(paths,api,credentials,cloud,old with{CurrentSource=current,PreviousSource=previous,CurrentPackageId=now.PackageId,PreviousPackageId=before.PackageId},oldRoot);
    }
    private sealed record Fixture(AppPaths Paths,AuxiliaryDrive Api,MemoryCredentialStore Credentials,GoogleDriveImmutableCloudStore Cloud,ManualRecoverySnapshot Snapshot,GoogleDriveItem OldRoot);
    private sealed class AuxiliaryDrive : IGoogleDriveApi,IGoogleDriveConditionalMetadataApi
    {
        public FakeGoogleDriveApi Inner{get;}=new();
        public string Failure="confirmed";public bool FailPromotion,RollbackApplied,RollbackResponseLost;
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))!.ETag!;
        public async Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)
        {
            var item=(await Inner.GetAsync(id,ct))!;
            if(item.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"Concurrent auxiliary metadata",HttpStatusCode.PreconditionFailed);
            var props=new Dictionary<string,string>(item.AppProperties);foreach(var p in changes)if(p.Value is null)props.Remove(p.Key);else props[p.Key]=p.Value;
            await Inner.UpdateMetadataAsync(id,props,ct);
            if(changes.GetValueOrDefault("gshType")=="manual-recovery-archive"&&FailPromotion){FailPromotion=false;Inner.FailNextMove();}
            if(changes.GetValueOrDefault("gshType")=="manual-recovery"&&item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-archive")
            {
                RollbackApplied=true;
                if(Failure!="confirmed"){RollbackResponseLost=true;Inner.Offline=Failure=="disconnected";Failure="confirmed";throw new HttpRequestException("Root restoration applied; response lost");}
            }
        }
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Inner.GetAsync(id,ct);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.ListAsync(parent,props,ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.CreateFolderAsync(parent,name,props,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>Inner.UploadAsync(request,ct);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Inner.DownloadAsync(id,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,bytes,mime,etag,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,props,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.MoveAsync(id,parent,name,props,ct);
    }
}
