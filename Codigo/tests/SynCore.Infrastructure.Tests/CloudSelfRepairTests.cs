using System.Net;
using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudSelfRepairTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-self-repair-"+Guid.NewGuid());
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task MissingHashAndRelativeAreReconstructedWithoutChangingContentOrIds()
    {
        var f=await Create();var file=f.History;var original=await f.Api.DownloadAsync(file.Id);
        var props=new Dictionary<string,string>(file.AppProperties);props.Remove("gshSha256");props.Remove("gshRelative");await f.Api.UpdateMetadataAsync(file.Id,props);
        var folder=f.Api.Inner.Items.First(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-folder"&&i.Name=="Anterior");
        var folderProps=new Dictionary<string,string>(folder.AppProperties);folderProps["gshRelative"]="obsolete";await f.Api.UpdateMetadataAsync(folder.Id,folderProps);
        await f.Store.PublishManualRecoveryAsync(f.Snapshot);
        Assert.Equal(original,await f.Api.DownloadAsync(file.Id));Assert.Equal(file.AppProperties.GetValueOrDefault("gshSha256"),(await f.Api.GetAsync(file.Id))!.AppProperties.GetValueOrDefault("gshSha256"));
        Assert.Equal("Anterior",(await f.Api.GetAsync(folder.Id))!.AppProperties["gshRelative"]);Assert.Equal(2,f.Api.Patches);
        Assert.True(await f.Store.IsManualRecoveryCurrentAsync(f.Snapshot.GameId,"current","previous"));Assert.Empty(Journals(f.Paths));
    }

    [Fact] public async Task AmbiguousContentIsPreservedAndWholePlanIsValidatedBeforeWriting()
    {
        var f=await Create();var item=f.History;var props=new Dictionary<string,string>(item.AppProperties);props.Remove("gshSha256");
        await f.Api.UpdateMetadataAsync(item.Id,props);await f.Api.UpdateContentAsync(item.Id,"different save"u8.ToArray(),item.MimeType,null);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareManualRecoveryAsync(f.Snapshot));
        Assert.Equal("different save"u8.ToArray(),await f.Api.DownloadAsync(item.Id));Assert.Equal(0,f.Api.Patches);
        Assert.False((await f.Api.GetAsync(item.Id))!.AppProperties.ContainsKey("gshSha256"));
    }

    [Fact] public async Task ForeignItemsAreNotAdoptedOrDeleted()
    {
        var f=await Create();var item=await f.Api.CreateFolderAsync(f.Manual.Id,"User backup",new Dictionary<string,string>());
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareManualRecoveryAsync(f.Snapshot));
        Assert.NotNull(await f.Api.GetAsync(item.Id));Assert.Equal(0,f.Api.Patches);
    }

    [Fact] public async Task FailedSecondPatchRollsBackOnlyOwnMetadata()
    {
        var f=await Create();var items=f.Api.Inner.Items.Where(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file"&&i.Name=="slot.sav").ToArray();
        foreach(var item in items){var props=new Dictionary<string,string>(item.AppProperties);props.Remove("gshSha256");await f.Api.UpdateMetadataAsync(item.Id,props);}
        f.Api.FailAt=2;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PrepareManualRecoveryAsync(f.Snapshot));
        foreach(var item in items){Assert.False((await f.Api.GetAsync(item.Id))!.AppProperties.ContainsKey("gshSha256"));Assert.Equal("save"u8.ToArray(),await f.Api.DownloadAsync(item.Id));}
        Assert.Empty(Journals(f.Paths));f.Api.FailAt=0;await f.Store.PublishManualRecoveryAsync(f.Snapshot);
    }

    [Fact] public async Task RestartAfterLostConnectionReconcilesJournalAndRepairsIdempotently()
    {
        var f=await Create();var item=f.History;var props=new Dictionary<string,string>(item.AppProperties);props.Remove("gshSha256");await f.Api.UpdateMetadataAsync(item.Id,props);
        f.Api.GoOfflineAfterPatch=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PrepareManualRecoveryAsync(f.Snapshot));Assert.Single(Journals(f.Paths));
        f.Api.Inner.Offline=false;f.Api.GoOfflineAfterPatch=false;
        var restarted=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths);
        await restarted.PublishManualRecoveryAsync(f.Snapshot);Assert.Empty(Journals(f.Paths));
        Assert.Equal("save"u8.ToArray(),await f.Api.DownloadAsync(item.Id));Assert.Equal(item.Id,(await f.Api.GetAsync(item.Id))!.Id);
    }

    [Fact] public async Task LostWriteResponseIsConfirmedWithoutDuplicatePatch()
    {
        var f=await Create();var props=new Dictionary<string,string>(f.History.AppProperties);props.Remove("gshSha256");await f.Api.UpdateMetadataAsync(f.History.Id,props);f.Api.LoseResponse=true;
        await f.Store.PublishManualRecoveryAsync(f.Snapshot);Assert.Equal(1,f.Api.Patches);Assert.Empty(Journals(f.Paths));
    }

    [Fact] public async Task ConcurrentRemoteEditIsNeverOverwrittenByRepairOrRollback()
    {
        var f=await Create();var props=new Dictionary<string,string>(f.History.AppProperties);props.Remove("gshSha256");await f.Api.UpdateMetadataAsync(f.History.Id,props);f.Api.ConcurrentEdit=true;
        await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Store.PrepareManualRecoveryAsync(f.Snapshot));
        Assert.Equal("user",(await f.Api.GetAsync(f.History.Id))!.AppProperties["owner-change"]);Assert.Equal("save"u8.ToArray(),await f.Api.DownloadAsync(f.History.Id));
    }

    [Fact] public async Task MissingAuxiliaryTreeIsRegeneratedFromVerifiedSources()
    {
        var f=await Create();async Task DeleteTree(string id){foreach(var i in await f.Api.ListAsync(id,new Dictionary<string,string>()))await DeleteTree(i.Id);await f.Api.DeleteAsync(id);}
        await DeleteTree(f.Manual.Id);await f.Store.PublishManualRecoveryAsync(f.Snapshot);
        Assert.True(await f.Store.IsManualRecoveryCurrentAsync(f.Snapshot.GameId,"current","previous"));Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Snapshot.CurrentSource,"slot.sav")));
    }

    [Fact] public async Task BackoffSurvivesRestartHasLimitsAndNewRevisionCanRecover()
    {
        var clock=new RepairTestClock();var directory=Path.Combine(root,"retry");var retry=new CloudRepairRetryJournal(directory,clock);
        for(var n=1;n<=6;n++)
        {
            var entry=await retry.FailedAsync("work","revision",new HttpRequestException("offline"));Assert.Equal(n,entry.Attempts);
            retry=new(directory,clock);Assert.False(await retry.CanAttemptAsync("work","revision"));clock.Advance(TimeSpan.FromMinutes(121));
            Assert.True(await retry.CanAttemptAsync("work","revision"));Assert.False(entry.RequiresAttention);Assert.True(entry.Retryable);
        }
        Assert.True(await retry.CanAttemptAsync("work","new revision"));await retry.ResetAsync("work");Assert.True(await retry.CanAttemptAsync("work","revision"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)] [InlineData(HttpStatusCode.Forbidden)] [InlineData(HttpStatusCode.NotFound)]
    public async Task AuthorizationAndMissingReferencesNeverLoopOrBecomeSuccess(HttpStatusCode status)
    {
        var clock=new RepairTestClock();var retry=new CloudRepairRetryJournal(Path.Combine(root,"retry"),clock);
        var entry=await retry.FailedAsync("work","authorization-a",new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired,"blocked",status));
        Assert.True(entry.RequiresAttention);clock.Advance(TimeSpan.FromDays(30));Assert.False(await retry.CanAttemptAsync("work","authorization-a"));
        Assert.True(await retry.CanAttemptAsync("work","authorization-b"));
    }

    [Fact] public async Task ExtendedTransientRetriesRemainBoundedAndKnownPermanentErrorsCannotUseLegacyRevalidation()
    {
        var clock=new RepairTestClock();var retry=new CloudRepairRetryJournal(Path.Combine(root,"extended-retry"),clock);
        for(var i=0;i<12;i++)
        {
            var entry=await retry.FailedAsync("queue:work","revision",new HttpRequestException("offline"));Assert.False(entry.RequiresAttention);Assert.InRange(entry.RetryAfter-clock.GetUtcNow(),TimeSpan.FromMinutes(2),TimeSpan.FromMinutes(120));
            Assert.False(await retry.CanAttemptAsync("queue:work","revision"));clock.Advance(TimeSpan.FromMinutes(121));Assert.True(await retry.CanAttemptAsync("queue:work","revision"));
        }
        for(var i=0;i<6;i++)await retry.FailedAsync("queue:denied","revision",new UnauthorizedAccessException("denied"));
        clock.Advance(TimeSpan.FromDays(30));Assert.False(await retry.CanAttemptAsync("queue:denied","revision"));Assert.False(await retry.CanRevalidateLegacyAsync("queue:denied","revision"));
    }

    [Fact] public async Task LegacyJournalWithoutRetryClassificationRequiresReadOnlyRevalidationAndKeepsItsCooldown()
    {
        var clock=new RepairTestClock();var directory=Path.Combine(root,"legacy-retry");var retry=new CloudRepairRetryJournal(directory,clock);
        var entry=await retry.FailedAsync("queue:legacy","revision",new HttpRequestException("offline"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new{entry.Revision,Attempts=6,entry.RetryAfter,RequiresAttention=true,entry.Error}));
        Assert.Null((await retry.ReadAsync("queue:legacy"))!.Retryable);Assert.False(await retry.CanRevalidateLegacyAsync("queue:legacy","revision"));
        clock.Advance(TimeSpan.FromMinutes(121));Assert.False(await retry.CanAttemptAsync("queue:legacy","revision"));Assert.True(await retry.CanRevalidateLegacyAsync("queue:legacy","revision"));
    }

    [Fact] public async Task RateLimitedForbiddenUsesBoundedBackoffInsteadOfPermissionFailure()
    {
        var retry=new CloudRepairRetryJournal(Path.Combine(root,"retry"));var entry=await retry.FailedAsync("work","revision",new GoogleDriveApiException(SaveSyncErrorCode.RateLimited,"rate limited",HttpStatusCode.Forbidden));Assert.False(entry.RequiresAttention);
    }

    [Fact] public async Task BackgroundRecoveryIsSilentButDoesNotHideForegroundWorkOrImportantErrors()
    {
        var service=new TransferCenterService();var background=Guid.NewGuid();var foreground=Guid.NewGuid();
        using(service.EnterBackgroundWork())service.StartOrUpdate(background,Guid.NewGuid(),"Repair","Auxiliary",TransferStage.Preparing);
        await Task.Delay(1100);Assert.False(service.Current.IsVisible);Assert.True(service.Current.HasBlockingWork);Assert.NotEqual("Todo sincronizado",service.Current.GlobalStatus);
        service.StartOrUpdate(foreground,Guid.NewGuid(),"Game","Sync",TransferStage.Uploading);await Task.Delay(1100);Assert.True(service.Current.IsVisible);
        service.Cancel(foreground);Assert.False(service.Current.IsVisible);
        service.Fail(background,"Ambiguous save");Assert.True(service.Current.IsVisible);Assert.True(service.Current.HasError);
    }

    [Fact] public async Task SilentCompletionPublishesIdleStateWithoutACompletionPopup()
    {
        var service=new TransferCenterService();var snapshots=new System.Collections.Concurrent.ConcurrentQueue<TransferCenterSnapshot>();service.Changed+=(_,value)=>snapshots.Enqueue(value);var operation=Guid.NewGuid();
        using(service.EnterBackgroundWork())service.StartOrUpdate(operation,Guid.NewGuid(),"Fixture","Metadata",TransferStage.Uploading);
        await Task.Delay(1100);service.Complete(operation);await Task.Delay(1500);
        Assert.NotEmpty(snapshots);Assert.All(snapshots,value=>Assert.False(value.IsVisible));Assert.False(snapshots.Last().HasBlockingWork);Assert.Equal("Todo sincronizado",snapshots.Last().GlobalStatus);
    }

    private IEnumerable<string> Journals(AppPaths paths)=>Directory.Exists(Path.Combine(paths.CloudJournalDirectory,"manual-metadata"))?Directory.EnumerateFiles(Path.Combine(paths.CloudJournalDirectory,"manual-metadata"),"*.json"):[];
    private async Task<Fixture> Create()
    {
        var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")));var api=new RepairDrive();var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","Fixture",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var source=Directory.CreateDirectory(Path.Combine(paths.Root,"source")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"save");
        var snapshot=new ManualRecoverySnapshot(Guid.NewGuid(),Guid.NewGuid(),"Fixture",source,source,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Recovery","current","previous");
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await store.PublishManualRecoveryAsync(snapshot);
        var manual=api.Inner.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var history=api.Inner.Items.Single(i=>i.Name=="slot.sav"&&i.AppProperties.GetValueOrDefault("gshRelative")!.StartsWith("Anterior/"));
        return new(paths,api,credentials,store,snapshot,manual,history);
    }
    private sealed record Fixture(AppPaths Paths,RepairDrive Api,MemoryCredentialStore Credentials,GoogleDriveImmutableCloudStore Store,ManualRecoverySnapshot Snapshot,GoogleDriveItem Manual,GoogleDriveItem History);

    private sealed class RepairDrive:IGoogleDriveApi,IGoogleDriveConditionalMetadataApi
    {
        public FakeGoogleDriveApi Inner{get;}=new();public int Patches,FailAt;public bool LoseResponse,GoOfflineAfterPatch,ConcurrentEdit;
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))?.ETag??throw new IOException("missing");
        public async Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)
        {
            Patches++;var item=(await Inner.GetAsync(id,ct))!;
            if(ConcurrentEdit){ConcurrentEdit=false;await Inner.UpdateMetadataAsync(id,new Dictionary<string,string>(item.AppProperties){{"owner-change","user"}},ct);}
            if((await Inner.GetAsync(id,ct))!.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"concurrent",HttpStatusCode.PreconditionFailed);
            if(Patches==FailAt)throw new HttpRequestException("patch interrupted");
            var props=new Dictionary<string,string>(item.AppProperties);foreach(var p in changes)if(p.Value is null)props.Remove(p.Key);else props[p.Key]=p.Value;await Inner.UpdateMetadataAsync(id,props,ct);
            if(GoOfflineAfterPatch){Inner.Offline=true;throw new HttpRequestException("offline");}
            if(LoseResponse){LoseResponse=false;throw new HttpRequestException("response lost");}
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

internal sealed class RepairTestClock:TimeProvider
{
    private DateTimeOffset now=new(2026,10,11,0,0,0,TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow()=>now;
    public void Advance(TimeSpan elapsed)=>now+=elapsed;
}
